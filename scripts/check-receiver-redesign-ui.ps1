param(
    [Parameter(Mandatory)][string] $Candidate,
    [switch] $FunctionalOnly,
    [switch] $StartupChecks,
    [Parameter(Mandatory)][string] $Evidence
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.IO.Compression.FileSystem
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ReceiverCapture {
    private delegate bool EnumWindow(IntPtr window, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr context, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
    public static IntPtr FindDialog(uint process, IntPtr main, string title) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((window, data) => {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != process || window == main) return true;
            var text = new StringBuilder(200);
            if (GetWindowText(window, text, text.Capacity) > 0 && text.ToString() == title) { found = window; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@

if (!$FunctionalOnly) {
$referenceZip = Join-Path $env:RUNNER_TEMP 'receiver-0.3.45-reference.zip'
$referenceUrl = 'https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.45/DriveBench-Windows-Receiver-0.3.45-Host-0.3.33-x64.zip'
Invoke-WebRequest -UseBasicParsing $referenceUrl -OutFile $referenceZip
if ((Get-FileHash -LiteralPath $referenceZip).Hash -ne '99365a107929442c3a702c6bd4c03e1630bc39b7682c67ef68f866c944559402') {
    throw 'The published 0.3.45 baseline failed checksum verification.'
}
}
$root = Join-Path $env:RUNNER_TEMP ('Receiver UI ' + [char]0x6E2C + ' ' + [guid]::NewGuid().ToString('N'))
$reference = Join-Path $root 'Reference release'
$redesign = Join-Path $root 'Redesign candidate'
$null = New-Item -ItemType Directory -Force -Path $root, $Evidence
if (!$FunctionalOnly) { [IO.Compression.ZipFile]::ExtractToDirectory($referenceZip, $reference) }
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Candidate).Path, $redesign)
if (!$FunctionalOnly -and (Get-Content -Raw "$reference/docs/SOURCE_COMMIT.txt").Trim() -ne 'babfb4baf0a1090148765f4ce07ed7f8c626e9a3') {
    throw 'The baseline package source changed.'
}
$candidateSource = (Get-Content -Raw "$redesign/docs/SOURCE_COMMIT.txt").Trim()
if ($candidateSource -ne $env:GITHUB_SHA) { throw 'The candidate package source changed.' }
@(
    "source=$candidateSource",
    "receiver=$([Diagnostics.FileVersionInfo]::GetVersionInfo("$redesign/app/DriveBench.Receiver.dll").ProductVersion)",
    "host=$([Diagnostics.FileVersionInfo]::GetVersionInfo("$redesign/app/DriveBench.Host.dll").ProductVersion)",
    "sha256=$((Get-FileHash -LiteralPath $Candidate).Hash.ToLowerInvariant())"
) | Set-Content -LiteralPath (Join-Path $Evidence 'package-identity.txt')

function Wait-Condition([scriptblock] $Condition, [string] $Description) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 100
    } while ($clock.Elapsed.TotalSeconds -lt 25)
    throw "Timed out waiting for $Description."
}

function Find-Receiver([string] $Folder, [int] $Previous = 0) {
    Wait-Condition {
        Get-Process -Name DriveBench.Receiver -ErrorAction SilentlyContinue | Where-Object {
            $_.Id -ne $Previous -and $_.MainWindowHandle -ne 0 -and $_.Path -eq (Join-Path $Folder 'app\DriveBench.Receiver.exe')
        } | Select-Object -First 1
    } 'Receiver window from the extracted package'
}

function Find-Element([Diagnostics.Process] $Receiver, [string] $Id, [string] $Name) {
    Wait-Condition {
        $top = [System.Windows.Automation.AutomationElement]::FromHandle($Receiver.MainWindowHandle)
        $property = if ($Id) { [System.Windows.Automation.AutomationElement]::AutomationIdProperty } else { [System.Windows.Automation.AutomationElement]::NameProperty }
        $match = New-Object System.Windows.Automation.PropertyCondition($property, $(if ($Id) { $Id } else { $Name }))
        $control = $top.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $match)
        if ($control -and $control.Current.IsOffscreen) {
            $workspaceId = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'Workspace')
            $workspace = $top.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $workspaceId)
            if ($workspace -and $workspace.GetSupportedPatterns() -contains [System.Windows.Automation.ScrollPattern]::Pattern) {
                $scroll = $workspace.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
                if ($scroll.Current.VerticallyScrollable -and $scroll.Current.VerticalScrollPercent -lt 100) {
                    $scroll.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount, [System.Windows.Automation.ScrollAmount]::SmallIncrement)
                }
            }
        }
        if ($control -and $control.Current.IsEnabled -and !$control.Current.IsOffscreen) { $control }
    } "visible, enabled control $Id$Name"
}

function Invoke-Control($Control) {
    if ($Control.GetSupportedPatterns() -contains [System.Windows.Automation.SelectionItemPattern]::Pattern) {
        $Control.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } else {
        $Control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
}

function Save-Window([Diagnostics.Process] $Receiver, [string] $File) {
    $hwnd = $Receiver.MainWindowHandle
    $rect = New-Object 'ReceiverCapture+Rect'
    if (![ReceiverCapture]::GetWindowRect($hwnd, [ref]$rect)) { throw 'Cannot determine window dimensions.' }
    $bitmap = New-Object Drawing.Bitmap(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $context = $graphics.GetHdc()
            try { $captured = [ReceiverCapture]::PrintWindow($hwnd, $context, 2) }
            finally { $graphics.ReleaseHdc($context) }
        } finally { $graphics.Dispose() }
        if (!$captured) { throw 'Windows could not capture the real Receiver window.' }
        $distinct = @{}
        for ($x = 0; $x -lt $bitmap.Width; $x += 10) {
            for ($y = 0; $y -lt $bitmap.Height; $y += 10) { $distinct[$bitmap.GetPixel($x, $y).ToArgb()] = 1 }
        }
        if ($distinct.Count -lt 8) { throw 'Windows returned a blank Receiver image.' }
        $bitmap.Save((Join-Path $Evidence $File), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $bitmap.Dispose() }
}

function Measure-Idle([Diagnostics.Process] $Receiver, [string] $Name) {
    Start-Sleep -Seconds 12
    $Receiver.Refresh()
    $cpu = $Receiver.TotalProcessorTime.TotalMilliseconds
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Seconds 25
    $Receiver.Refresh()
    "$Name duration_ms=$($timer.ElapsedMilliseconds) cpu_ms=$($Receiver.TotalProcessorTime.TotalMilliseconds - $cpu) rss_bytes=$($Receiver.WorkingSet64) handles=$($Receiver.HandleCount) threads=$($Receiver.Threads.Count)" |
        Add-Content -LiteralPath (Join-Path $Evidence 'packaged-idle.txt')
}

function Confirm-Restart([Diagnostics.Process] $Receiver, [string] $Action) {
    # Get-Process returns an observer. Keep its process handle open across the exit.
    $null = $Receiver.Handle
    $old = $Receiver.MainWindowHandle
    Invoke-Control (Find-Element $Receiver 'RecordingButton' '')
    $title = if ($Action -eq 'Restart and record') { 'Restart to record timing?' } else { 'Stop and save timing?' }
    $dialogHandle = Wait-Condition {
        $handle = [ReceiverCapture]::FindDialog($Receiver.Id, $old, $title)
        if ($handle -ne [IntPtr]::Zero) { $handle }
    } $title
    $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHandle)
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Action)
    $button = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (!$button) { throw "Confirmation action $Action not found." }
    Invoke-Control $button
    $exited = $Receiver.WaitForExit(20000)
    if (!$exited) {
        $Receiver.Refresh()
        throw "Receiver PID $($Receiver.Id) is still running after '$Action'. Window: '$($Receiver.MainWindowTitle)'."
    }
    if ($Receiver.ExitCode -ne 0) { throw "Receiver PID $($Receiver.Id) exited with code $($Receiver.ExitCode) after '$Action'." }
}

$processes = New-Object 'System.Collections.Generic.List[Diagnostics.Process]'
try {
    if (!$FunctionalOnly) {
    $null = Start-Process -FilePath "$reference/DriveBench.exe" -PassThru
    $previous = Find-Receiver $reference
    $processes.Add($previous)
    Measure-Idle $previous 'baseline'
    Save-Window $previous '00-published-0.3.45.png'
    if (!$previous.CloseMainWindow() -or !$previous.WaitForExit(12000)) { throw 'Baseline did not close normally.' }
    }
    $null = Start-Process -FilePath "$redesign/DriveBench.exe" -PassThru
    $candidateReceiver = Find-Receiver $redesign
    $processes.Add($candidateReceiver)
    if (!$FunctionalOnly) { Measure-Idle $candidateReceiver 'redesign' }
    Save-Window $candidateReceiver '01-packaged-redesign.png'
    if ($StartupChecks) {
        $duplicate = Start-Process -FilePath "$redesign/app/DriveBench.Receiver.exe" -PassThru
        $processes.Add($duplicate)
        $null = Wait-Condition {
            $duplicate.Refresh()
            if ($duplicate.MainWindowTitle -eq 'DriveBench') { $duplicate }
        } 'duplicate Receiver message'
        $null = $duplicate.Handle
        if (!$duplicate.CloseMainWindow() -or !$duplicate.WaitForExit(12000) -or $duplicate.ExitCode -ne 1 -or $candidateReceiver.HasExited) {
            throw 'Duplicate launch did not reject the second process and preserve the original.'
        }
        'PASS: single-instance acquisition rejects the duplicate without closing the running Receiver.' |
            Set-Content -LiteralPath (Join-Path $Evidence 'startup-duplicate.txt')
    }
    Invoke-Control (Find-Element $candidateReceiver 'HelpButton' '')
    Confirm-Restart $candidateReceiver 'Restart and record'
    $recording = Find-Receiver $redesign $candidateReceiver.Id
    $processes.Add($recording)
    $recordingRoot = Join-Path $env:LOCALAPPDATA 'DriveBench/recordings'
    $startup = Get-ChildItem -LiteralPath $recordingRoot -Filter receiver-startup.txt -Recurse | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (!$startup -or (Get-Content -Raw -LiteralPath $startup.FullName) -notmatch 'tiering-config=false.*feedback=dedicated,ipc=both,diagnostics=minimal,recording=on') {
        throw 'The restarted process did not start the intended recording profile.'
    }
    Invoke-Control (Find-Element $recording 'HelpButton' '')
    Save-Window $recording '02-packaged-recording.png'
    Confirm-Restart $recording 'Stop, save and restart'
    $normal = Find-Receiver $redesign $recording.Id
    $processes.Add($normal)
    $startButton = Find-Element $normal 'RecordingButton' ''
    if ($startButton.Current.Name -ne 'Start recording') { throw 'Recording stayed enabled after stopping.' }
    if (!$normal.CloseMainWindow() -or !$normal.WaitForExit(12000)) { throw 'Candidate did not close normally.' }
    'PASS: candidate launched from the actual ZIP, captured native windows, completed both recording restarts, and exited normally.' |
        Set-Content -LiteralPath (Join-Path $Evidence 'packaged-ui.txt')

    $probe = Join-Path $root 'verified-network.json'
    dotnet run --project tests/DriveBench.ReceiverVisuals -c Release -- --find-network $probe
    if ($LASTEXITCODE -ne 0) { throw 'Windows did not expose an unambiguous local adapter for the remembered connection check.' }
    $network = Get-Content -Raw -LiteralPath $probe | ConvertFrom-Json
    $preferences = Join-Path $env:LOCALAPPDATA 'DriveBench/receiver-preferences.json'
    $oldPreferences = if (Test-Path -LiteralPath $preferences) { [IO.File]::ReadAllBytes($preferences) } else { $null }
    try {
        $sample = @{ Theme = 0; Connection = @{ Usb = $false; AdapterId = $network.AdapterId; NetworkId = $network.NetworkId; IPv6 = $false } }
        [IO.File]::WriteAllText($preferences, ($sample | ConvertTo-Json -Compress))
        $null = Start-Process -FilePath "$redesign/DriveBench.exe" -PassThru
        $remembered = Find-Receiver $redesign
        $processes.Add($remembered)
        $null = Wait-Condition {
            Get-NetTCPConnection -OwningProcess $remembered.Id -State Listen -LocalPort 49174 -ErrorAction SilentlyContinue |
                Where-Object LocalAddress -eq $network.Address
        } 'the saved local address to listen without a UI action'
        Invoke-Control (Find-Element $remembered 'SettingsButton' '')
        Invoke-Control (Find-Element $remembered 'StopButton' '')
        $null = Wait-Condition {
            !(Get-NetTCPConnection -OwningProcess $remembered.Id -State Listen -LocalPort 49174 -ErrorAction SilentlyContinue)
        } 'the explicitly stopped listener to retire'
        if (!$remembered.CloseMainWindow() -or !$remembered.WaitForExit(12000)) { throw 'Remembered Receiver did not shut down.' }
        'PASS: the saved adapter and network prepared automatically and explicit Stop retired the listener.' |
            Add-Content -LiteralPath (Join-Path $Evidence 'packaged-ui.txt')
    } finally {
        if ($null -eq $oldPreferences) { Remove-Item -LiteralPath $preferences -ErrorAction SilentlyContinue }
        else { [IO.File]::WriteAllBytes($preferences, $oldPreferences) }
    }
} finally {
    foreach ($process in $processes) {
        if (!$process.HasExited) {
            $null = $process.CloseMainWindow()
            if (!$process.WaitForExit(3000)) { $process.Kill() }
        }
        $process.Dispose()
    }
}
