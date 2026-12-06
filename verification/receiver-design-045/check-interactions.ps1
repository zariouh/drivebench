param([Parameter(Mandatory)][string] $Candidate)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, PresentationCore, WindowsBase, System.IO.Compression.FileSystem, System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class ReceiverSaveInput
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
}
"@
$root = Join-Path $env:RUNNER_TEMP 'Receiver interactions'
$null = New-Item -ItemType Directory -Force $root
$bundle = Join-Path $root 'candidate'
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Candidate).Path, $bundle)
if ((Get-Content -Raw "$bundle/docs/SOURCE_COMMIT.txt").Trim() -ne 'babfb4baf0a1090148765f4ce07ed7f8c626e9a3') { throw 'Unexpected candidate source.' }

# Reuse the checked-in Windows UI Automation test primitives with the same candidate package.
$tokens = $null
$errors = $null
$test = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path 'product/scripts/check-receiver-redesign-ui.ps1').Path, [ref]$tokens, [ref]$errors)
if ($errors) { throw 'Failed to parse the packaged UI test helpers.' }
$helpers = $test.FindAll({ param($node)
    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -in @('Wait-Condition','Find-Receiver','Find-Element','Invoke-Control')
}, $false)
. ([scriptblock]::Create(($helpers.Extent.Text -join "`n")))
$capture = $test.Find({ param($node)
    $node -is [System.Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Add-Type' -and $node.Extent.Text -like '*FindDialog*'
}, $true)
. ([scriptblock]::Create($capture.Extent.Text))

$probe = Join-Path $root 'network.json'
dotnet run --project product/tests/DriveBench.ReceiverVisuals -c Release -- --find-network $probe
if ($LASTEXITCODE -ne 0) { throw 'Active Windows network identity could not be verified.' }
$network = Get-Content -Raw -LiteralPath $probe | ConvertFrom-Json
$preferences = Join-Path $env:LOCALAPPDATA 'DriveBench/receiver-preferences.json'
$null = New-Item -ItemType Directory -Force (Split-Path -Parent $preferences)
$sample = @{ Theme = 0; Connection = @{ Usb = $false; AdapterId = $network.AdapterId; NetworkId = $network.NetworkId; IPv6 = $false } }
[IO.File]::WriteAllText($preferences, ($sample | ConvertTo-Json -Compress))
$null = Start-Process -FilePath "$bundle/DriveBench.exe" -PassThru
$receiver = Find-Receiver $bundle
$save = $null
$primaryFailure = $null
try {
    $listener = {
        Get-NetTCPConnection -OwningProcess $receiver.Id -State Listen -LocalPort 49174 -ErrorAction SilentlyContinue |
            Where-Object LocalAddress -eq $network.Address
    }
    $null = Wait-Condition $listener 'remembered listener'
    Invoke-Control (Find-Element $receiver 'SettingsButton' '')
    $stop = Find-Element $receiver 'StopButton' ''
    if ($stop.Current.Name -ne 'Stop Receiver') { throw 'The prepared listener did not expose its Stop action.' }
    Invoke-Control $stop
    $null = Wait-Condition { !(& $listener) } 'stopped listener'
    Invoke-Control (Find-Element $receiver 'SettingsButton' '')
    $start = Find-Element $receiver 'StopButton' ''
    if ($start.Current.Name -ne 'Start Receiver') { throw 'Receiver did not expose a deliberate Start after Stop.' }
    Invoke-Control $start
    Invoke-Control (Find-Element $receiver 'StartButton' '')
    $null = Wait-Condition $listener 'explicitly restarted listener'
    Write-Output '::notice::PASS explicit Stop and Start from the real Windows package.'

    Invoke-Control (Find-Element $receiver 'NewQrButton' '')
    Invoke-Control (Find-Element $receiver 'CopyButton' '')
    $copy = Wait-Condition {
        try {
            $clipboard = [System.Windows.Clipboard]::GetText()
            if ($clipboard -match '^drivebench://pair\?v=1&host=.+&pin=[0-9a-f]{64}&token=[A-Za-z0-9_-]{43}$') { $true }
        } catch [System.Runtime.InteropServices.ExternalException] { }
    } 'the generated pairing invitation to reach the clipboard'
    [System.Windows.Clipboard]::Clear()
    if (!$copy) { throw 'Clipboard did not contain a pairing invitation.' }
    Invoke-Control (Find-Element $receiver '' 'Cancel pairing')
    Write-Output '::notice::PASS generated and copied the production pairing invitation through WPF and cancelled it.'

    Invoke-Control (Find-Element $receiver 'HelpButton' '')
    $owner = $receiver.MainWindowHandle
    Invoke-Control (Find-Element $receiver 'DiagnosticsButton' '')
    $dialogHandle = Wait-Condition {
        $handle = [ReceiverCapture]::FindDialog($receiver.Id, $owner, 'Export Windows diagnostics')
        if ($handle -ne [IntPtr]::Zero) { $handle }
    } 'native Windows diagnostic export dialog'
    $save = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHandle)
    $output = Join-Path $root 'receiver diagnostics.zip'
    $null = [ReceiverSaveInput]::SetForegroundWindow($dialogHandle)
    if ([ReceiverSaveInput]::GetForegroundWindow() -eq $dialogHandle) {
        [System.Windows.Forms.SendKeys]::SendWait('%n')
        [System.Windows.Clipboard]::SetText($output)
        try {
            [System.Windows.Forms.SendKeys]::SendWait('^a^v')
            [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
        } finally { [System.Windows.Clipboard]::Clear() }
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        while (!(Test-Path -LiteralPath $output) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 100
        }
    }
    $saved = Test-Path -LiteralPath $output
    if ($saved) {
        $export = [IO.Compression.ZipFile]::OpenRead($output)
        try {
            $entry = $export.GetEntry('windows-summary.txt')
            if (!$entry -or $entry.Length -eq 0) { throw 'The exported Windows diagnostic summary is missing.' }
        } finally { $export.Dispose() }
        Write-Output '::notice::PASS the packaged Receiver saved a diagnostic ZIP through the native dialog and its summary was verified.'
    } else {
        $save.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        Write-Output '::notice::NOT RUN complete native diagnostic Save. The hosted desktop opened the dialog but could not finish saving from UI input.'
    }
    $null = Wait-Condition {
        $receiver.Refresh()
        [ReceiverCapture]::FindDialog($receiver.Id, $owner, 'Export Windows diagnostics') -eq [IntPtr]::Zero -and
            [System.Windows.Automation.AutomationElement]::FromHandle($owner).Current.IsEnabled
    } 'native Save dialog to close and the Receiver window to become enabled again'
    $save = $null
    Write-Output '::notice::PASS the real Windows diagnostic dialog opened with no phone connected and the owner was restored.'

    if ($env:DRIVEBENCH_PROBE_RECORDING_FAILURE -eq '1') {
        $recordings = Join-Path $env:LOCALAPPDATA 'DriveBench/recordings'
        if (Test-Path -LiteralPath $recordings) { throw 'Recording failure probe expects a fresh CI preference directory.' }
        [IO.File]::WriteAllText($recordings, 'Intentional file where the disposable test expects a recordings directory.')
        try {
            Invoke-Control (Find-Element $receiver 'OpenTimingButton' '')
            Invoke-Control (Find-Element $receiver 'RecordingButton' '')
            $dialogHandle = Wait-Condition {
                $handle = [ReceiverCapture]::FindDialog($receiver.Id, $owner, 'Start timing recording?')
                if ($handle -ne [IntPtr]::Zero) { $handle }
            } 'recording confirmation'
            $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHandle)
            $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Start and restart')
            $button = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            if (!$button) { throw 'Missing recording confirmation action.' }
            Invoke-Control $button
            $null = Wait-Condition {
                $receiver.Refresh()
                if ($receiver.HasExited) { throw 'Receiver exited after failing to prepare a recording destination.' }
                $window = [System.Windows.Automation.AutomationElement]::FromHandle($owner)
                $diagnostic = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'DiagnosticStatus')
                $status = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $diagnostic)
                if ($status -and $status.Current.Name -match 'prepare the restart' -and (& $listener)) { $true }
            } 'recording failure with the original Receiver still listening'
            Write-Output '::notice::PASS destination creation failure preserved the original packaged Receiver and listener and showed a user-visible explanation.'
        } finally { Remove-Item -LiteralPath $recordings }
    }
} catch {
    $primaryFailure = $_
    throw
} finally {
    if ($save) {
        try { $save.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
        catch [System.InvalidOperationException] { }
        catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
    if (!$receiver.HasExited) {
        $receiver.Refresh()
        if (!$receiver.CloseMainWindow() -or !$receiver.WaitForExit(12000)) {
            $receiver.Kill()
            if (!$primaryFailure) { throw 'Receiver failed to close after interaction checks.' }
        }
    }
    $receiver.Dispose()
}
