param([Parameter(Mandatory)][string] $Candidate)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, PresentationCore, WindowsBase, System.IO.Compression.FileSystem
$root = Join-Path $env:RUNNER_TEMP 'Receiver interactions'
$null = New-Item -ItemType Directory -Force $root
$zipHash = (Get-FileHash -LiteralPath $Candidate).Hash
if ($zipHash -ne '4dd4c14baaef71a3a75eba28d5dd8dda128ab8f8d80d79d762f48fab9fccfffb') { throw 'Unexpected package checksum.' }
$bundle = Join-Path $root 'candidate'
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Candidate).Path, $bundle)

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
    $fileName = Wait-Condition {
        $id = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, '1001')
        $target = $save.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $id)
        if (!$target) {
            $edit = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
            $target = $save.FindAll([System.Windows.Automation.TreeScope]::Descendants, $edit) |
                Where-Object { $_.Current.Name -like '*File name*' -and $_.Current.IsEnabled -and !$_.Current.IsOffscreen } | Select-Object -First 1
        }
        if ($target -and $target.GetSupportedPatterns() -contains [System.Windows.Automation.ValuePattern]::Pattern) { $target }
    } 'the editable file-name field in the native Save dialog'
    $path = Join-Path $root 'diagnostics.zip'
    $fileName.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($path)
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, '1')
    $button = $save.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (!$button) { throw 'Missing native Save button.' }
    Invoke-Control $button
    $null = Wait-Condition { Test-Path -LiteralPath $path } 'atomic diagnostic ZIP export'
    $save = $null
    $export = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        if (!$export.GetEntry('windows-summary.txt')) { throw 'The Windows diagnostic export is incomplete.' }
    } finally { $export.Dispose() }
    Write-Output '::notice::PASS real minimal Windows diagnostic export with no phone connected.'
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
        $null = $receiver.CloseMainWindow()
        if (!$receiver.WaitForExit(12000)) {
            $receiver.Kill()
            if (!$primaryFailure) { throw 'Receiver failed to close after interaction checks.' }
        }
    }
    $receiver.Dispose()
}
