param(
    [Parameter(Mandatory)][string] $Zip,
    [Parameter(Mandatory)][string] $Collector,
    [Parameter(Mandatory)][string] $Evidence,
    [ValidateRange(10, 60)][int] $Seconds = 20
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, PresentationCore, PresentationFramework, System.IO.Compression.FileSystem
$null = New-Item -ItemType Directory -Force $Evidence
$Evidence = (Resolve-Path $Evidence).Path
$root = Join-Path $env:RUNNER_TEMP ('Phase11 WPF ' + [guid]::NewGuid().ToString('N'))
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $Zip).Path, $root)
$receiver = $null
$private = Join-Path $root 'configuration'
$null = New-Item -ItemType Directory -Force $private
$collector = (Resolve-Path $Collector).Path
$preferences = Join-Path $env:LOCALAPPDATA 'DriveBench/receiver-preferences.json'
$old = if (Test-Path $preferences) { [IO.File]::ReadAllBytes($preferences) } else { $null }
$trace = Start-Process dotnet.exe -ArgumentList @("`"$collector`"",'capture',"`"$Evidence`"") -PassThru -RedirectStandardError (Join-Path $Evidence 'trace.stderr')
$null = $trace.Handle
$rows = Join-Path $Evidence 'windows.csv'
$resources = Join-Path $Evidence 'resources.csv'
'phase,start_qpc,end_qpc,receiver,host' | Set-Content -Encoding ascii $rows
'phase,edge,qpc,pid,cpu_ms,working_bytes,private_bytes,handles,threads' | Set-Content -Encoding ascii $resources

function Wait-For([scriptblock] $Read, [string] $Description) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt 30) {
        $result = & $Read
        if ($result) { return $result }
        Start-Sleep -Milliseconds 120
    }
    throw "Timed out waiting for $Description"
}
function Start-Receiver {
    $script:launch = [Diagnostics.Stopwatch]::GetTimestamp()
    $null = Start-Process "$root/DriveBench.exe" -PassThru
    Wait-For {
        Get-Process -Name DriveBench.Receiver -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq "$root\app\DriveBench.Receiver.exe" -and $_.MainWindowHandle -ne 0 } |
            Select-Object -First 1
    } 'packaged WPF Receiver'
}
function Get-Window {
    $receiver.Refresh()
    [System.Windows.Automation.AutomationElement]::FromHandle($receiver.MainWindowHandle)
}
function Use-Control([string] $Id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $button = Wait-For {
        $control = (Get-Window).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($control -and $control.Current.IsEnabled) { $control }
    } $Id
    if ($button.GetSupportedPatterns() -contains [System.Windows.Automation.SelectionItemPattern]::Pattern) {
        $button.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } elseif ($button.GetSupportedPatterns() -contains [System.Windows.Automation.TogglePattern]::Pattern) {
        $button.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    } else {
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
}
function Snapshot([string] $Phase, [string] $Edge, $Process) {
    $Process.Refresh()
    if ($Process.HasExited -or $null -eq $Process.TotalProcessorTime) {
        if ($Process.Id -eq $receiver.Id) { throw "Receiver exited during $Phase" }
        Write-Host "::notice title=Host resource sample unavailable::Host exited at $Phase $Edge. Packaged ViGEm is unavailable on this runner."
        return
    }
    $cpu = $Process.TotalProcessorTime.TotalMilliseconds.ToString([Globalization.CultureInfo]::InvariantCulture)
    "$Phase,$Edge,$([Diagnostics.Stopwatch]::GetTimestamp()),$($Process.Id),$cpu,$($Process.WorkingSet64),$($Process.PrivateMemorySize64),$($Process.HandleCount),$($Process.Threads.Count)" |
        Add-Content -Encoding ascii $resources
}
function Measure-Phase([string] $Phase) {
    Start-Sleep -Seconds 2
    $hostProcess = Get-Process -Name DriveBench.Host -ErrorAction SilentlyContinue |
        Where-Object { !$_.HasExited -and $_.Path -eq "$root\app\DriveBench.Host.exe" } | Select-Object -First 1
    $hostId = if ($hostProcess) { $hostProcess.Id } else { 0 }
    Snapshot $Phase start $receiver
    if ($hostProcess) { Snapshot $Phase start $hostProcess }
    $from = [Diagnostics.Stopwatch]::GetTimestamp()
    Start-Sleep -Seconds $Seconds
    $to = [Diagnostics.Stopwatch]::GetTimestamp()
    Snapshot $Phase end $receiver
    if ($hostProcess) { Snapshot $Phase end $hostProcess; $hostProcess.Dispose() }
    "$Phase,$from,$to,$($receiver.Id),$hostId" | Add-Content -Encoding ascii $rows
}
function Stop-Receiver([string] $Phase) {
    $from = [Diagnostics.Stopwatch]::GetTimestamp()
    $null = $receiver.Handle
    if (!$receiver.CloseMainWindow() -or !$receiver.WaitForExit(15000) -or $receiver.ExitCode -ne 0) {
        throw 'Packaged Receiver did not close normally.'
    }
    "$Phase,$from,$([Diagnostics.Stopwatch]::GetTimestamp()),$($receiver.Id),0" | Add-Content -Encoding ascii $rows
    $receiver.Dispose()
}
try {
    $null = Wait-For {
        if ($trace.HasExited) { throw 'ETW trace failed to initialize.' }
        Test-Path "$Evidence/trace-ready"
    } 'ETW readiness'
    if (Test-Path $preferences) { Remove-Item -LiteralPath $preferences }
    $receiver = Start-Receiver
    "startup-fresh,$launch,$([Diagnostics.Stopwatch]::GetTimestamp()),$($receiver.Id),0" | Add-Content -Encoding ascii $rows
    Measure-Phase 'idle-before-pairing'
    Stop-Receiver 'shutdown-fresh'
    $receiver = $null

    $probe = Join-Path $private 'network.json'
    dotnet run --project tests/DriveBench.ReceiverVisuals -c Release -- --find-network $probe
    if ($LASTEXITCODE -ne 0) { throw 'No unambiguous Windows adapter for this test.' }
    $network = Get-Content -Raw $probe | ConvertFrom-Json
    $null = New-Item -ItemType Directory -Force (Split-Path $preferences)
    $sample = @{ Theme = 0; Connection = @{ Usb = $false; AdapterId = $network.AdapterId; NetworkId = $network.NetworkId; IPv6 = $false } }
    [IO.File]::WriteAllText($preferences, ($sample | ConvertTo-Json -Compress))
    $receiver = Start-Receiver
    $null = Wait-For {
        Get-NetTCPConnection -OwningProcess $receiver.Id -State Listen -LocalPort 49174 -ErrorAction SilentlyContinue |
            Where-Object LocalAddress -eq $network.Address
    } 'remembered LAN listener'
    "startup-remembered,$launch,$([Diagnostics.Stopwatch]::GetTimestamp()),$($receiver.Id),0" | Add-Content -Encoding ascii $rows
    Measure-Phase 'listening-unpaired'
    Use-Control 'HelpButton'
    Measure-Phase 'listening-diagnostics-visible'
    Use-Control 'ConnectionButton'
    Measure-Phase 'listening-diagnostics-hidden'
    $window = (Get-Window).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $window.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Minimized)
    Measure-Phase 'listening-minimized'
    $window.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    $null = Wait-For {
        Get-NetTCPConnection -OwningProcess $receiver.Id -State Listen -LocalPort 49174 -ErrorAction SilentlyContinue
    } 'listener retained while minimized'
    Stop-Receiver 'shutdown-remembered'
    $receiver = $null
} catch {
    Write-Host "::error title=WPF profile failed::$($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"
    throw
} finally {
    if ($receiver -and !$receiver.HasExited) {
        $null = $receiver.CloseMainWindow()
        if (!$receiver.WaitForExit(5000)) { $receiver.Kill() }
    }
    if ($null -eq $old) { Remove-Item -LiteralPath $preferences -ErrorAction SilentlyContinue }
    else { [IO.File]::WriteAllBytes($preferences, $old) }
    $null = New-Item -ItemType File -Force "$Evidence/trace-stop"
    if (!$trace.WaitForExit(15000)) { $trace.Kill(); throw 'ETW failed to retire.' }
}
if ($null -ne $trace.ExitCode -and $trace.ExitCode -ne 0) {
    $errorLines = (Get-Content "$Evidence/trace.stderr" -Tail 4) -join ' | '
    Write-Host "::error title=ETW capture exit::$($trace.ExitCode) $errorLines"
    throw 'ETW capture failed.'
}
$dotnet = (Get-Command dotnet.exe).Source
$extractor = Start-Process $dotnet -ArgumentList @("`"$collector`"",'summarize',"`"$Evidence`"") -PassThru -RedirectStandardError "$Evidence/extractor.stderr"
$null = $extractor.Handle
if (!$extractor.WaitForExit(45000)) { $extractor.Kill(); throw 'ETW reduction timed out.' }
if ($extractor.ExitCode -ne 0 -or !(Test-Path "$Evidence/coverage.txt")) {
    $errorLines = (Get-Content "$Evidence/extractor.stderr" -Tail 4) -join ' | '
    Write-Host "::error title=ETW reduction exit::$($extractor.ExitCode) $errorLines"
    throw 'ETW found event loss or the profile could not be summarized.'
}
