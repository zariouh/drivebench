param(
    [ValidateSet('android','outputslot','boundaries','first-eviction','ready-cold','ready-steady','ready-overhead','ready-reader')][string]$Scenario = 'android',
    [ValidateRange(10,320)][int]$Seconds = 305,
    [switch]$UsePublishedHost,
    [ValidatePattern('^[ABC]{0,4}$')][string]$HostOrder = '',
    [ValidateSet('compact','off','detailed')][string]$HostRecording = 'compact',
    [ValidateRange(0,95)][int]$HostLoad = 0,
    [ValidateRange(0,4)][int]$HostWarmupLeg = 0,
    [ValidateSet('compact','timer')][string]$HostWarmupKind = 'compact'
)
$ErrorActionPreference = 'Stop'
$lab = $PSScriptRoot
$hostLab = $HostOrder.Length -gt 0
$warmupLab = $HostWarmupLeg -gt 0
if ($warmupLab -and (!$hostLab -or $HostWarmupLeg -gt $HostOrder.Length -or $HostRecording -ne 'compact' -or $HostOrder -notmatch '^B+$')) {
    throw 'Host warmup requires fresh B-only legs and compact recording'
}
if ($hostLab) {
    . "$lab/../host-policy/configure.ps1"
    Clear-ReplayRuntimeOverrides
    $UsePublishedHost = !$warmupLab -and $HostRecording -ne 'detailed'
    $env:DRIVEBENCH_HOST_POLICY_CAPTURE = '1'
}
$work = Join-Path $env:RUNNER_TEMP 'cross-phase'
$evidence = Join-Path $env:GITHUB_WORKSPACE 'cross-phase-evidence'
$peers = Join-Path $env:GITHUB_WORKSPACE 'compiled-peers'
$null = New-Item -Type Directory -Force $work,$evidence
$asset = 'DriveBench-Windows-Receiver-0.3.53-Host-0.3.34-Receiver-ReadyToRun-x64.zip'
$zip = Join-Path $work $asset
curl.exe -fsSL --retry 2 -o "$zip" "https://github.com/zariouh/drivebench/releases/download/windows-phase9-receiver-v0.3.53/$asset"
if ($LASTEXITCODE) { throw 'Published package could not be downloaded' }
if ((Get-FileHash $zip).Hash -ne 'acd2621dd637e1e550d35d7f092c754a52d2ae1a7ff5403d602e43138b7a8291') { throw 'Published ZIP hash mismatch' }
$jna = Join-Path $peers 'jna-5.17.0.jar'
if ((Get-FileHash $jna).Hash -ne 'b3a9408e7c51e08ef0e3bfcc08f443f6ec0f6191ba8cd7c18d53d2b22e5bdbc0') { throw 'JVM timer dependency verification failed' }
$package = Join-Path $work 'package'
Expand-Archive $zip $package
$files = (Get-ChildItem $package -Recurse -Filter DriveBench.Host.exe | Select-Object -First 1).DirectoryName
$hostExe = Join-Path $files 'DriveBench.Host.exe'
$harness = Join-Path $work 'harness'
if (!$hostLab) {
    dotnet publish "$lab/ReceiverHarness.csproj" -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -o "$harness"
    if ($LASTEXITCODE) { throw 'Harness build failed' }
}
$publishedHost = $hostExe
$readinessLab = $Scenario.StartsWith('ready-')
$boundaryLab = $hostLab -or $readinessLab -or $Scenario -in 'boundaries','first-eviction'
$collector = $null
if ($boundaryLab) {
    if (!$UsePublishedHost) {
        $boundaryHost = Join-Path $work 'boundary-host'
        $hostOptions = if ($warmupLab) { '-p:DriveBenchHostWarmupExperiment=true' } else { '-p:DriveBenchIpcBoundaries=true' }
        dotnet publish src/DriveBench.Host/DriveBench.Host.csproj -c Release -r win-x64 --self-contained true $hostOptions -p:RuntimeFrameworkVersion=10.0.14 -o "$boundaryHost"
        if ($LASTEXITCODE) { throw 'Boundary Host build failed' }
        $publishedHost = Join-Path $boundaryHost 'DriveBench.Host.exe'
    }
    dotnet publish "$lab/ReceiverHarness.csproj" -c Release -r win-x64 --self-contained true -p:DriveBenchIpcBoundaries=true -p:RuntimeFrameworkVersion=10.0.14 -o "$harness"
    if ($LASTEXITCODE) { throw 'Boundary Receiver build failed' }
    dotnet build investigation/ipc-boundaries/KernelEvents.cs -c Release -o "$work/collector"
    if ($LASTEXITCODE) { throw 'Scheduler collector build failed' }
    $collector = "$work/collector/KernelEvents.dll"
    if ($hostLab) {
        dotnet build "$lab/../host-policy/Contention.cs" -c Release -o "$work/contention"
        if ($LASTEXITCODE) { throw 'Contention driver build failed' }
    }
}
$fixedTransport = Join-Path $work 'corrected-transport.dll'
if ($Scenario -eq 'outputslot') {
    $fixRevision = '6e25e4c479e3e5b89959d402c1d98cbfff3c36fc'
    $changed = git diff --name-only 9bfdd248fa0cf941979ea9a9a76506450184defa $fixRevision -- src
    if ($LASTEXITCODE -or "$changed" -ne 'src/DriveBench.Transport/OutputSlot.cs') { throw 'Expected the isolated OutputSlot source correction' }
    $fixTree = Join-Path $work 'fix-source'
    git worktree add --detach "$fixTree" $fixRevision
    if ($LASTEXITCODE) { throw 'Could not check out the isolated correction' }
    $revision = $env:GITHUB_SHA
    try {
        $env:GITHUB_SHA = $fixRevision
        dotnet build "$fixTree/src/DriveBench.Transport/DriveBench.Transport.csproj" -c Release -p:RuntimeFrameworkVersion=10.0.14 -o "$work/fix-build"
        if ($LASTEXITCODE) { throw 'OutputSlot correction build failed' }
    }
    finally { $env:GITHUB_SHA = $revision }
    Copy-Item "$work/fix-build/DriveBench.Transport.dll" $fixedTransport
}
foreach ($binary in $(if (!$boundaryLab) { 'DriveBench.Core.dll','DriveBench.Transport.dll' })) {
    Copy-Item (Join-Path $files $binary) "$harness/$binary" -Force
    if ((Get-FileHash "$harness/$binary").Hash -ne (Get-FileHash "$files/$binary").Hash) { throw "Binary copy failed: $binary" }
}
$hostDll = [IO.Path]::ChangeExtension($publishedHost, '.dll')
Get-FileHash $zip,$publishedHost,$hostDll,"$harness/DriveBench.Core.dll","$harness/DriveBench.Transport.dll" |
    Format-Table -HideTableHeaders -AutoSize | Out-String -Width 240 | Set-Content "$evidence/binaries.txt"
Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber | ConvertTo-Json | Set-Content "$evidence/runner-os.json"
Get-CimInstance Win32_Processor | Select-Object Name,NumberOfLogicalProcessors | ConvertTo-Json | Set-Content "$evidence/runner-cpu.json"
powercfg /getactivescheme | Set-Content "$evidence/power.txt"

$errors = @()
$legs = if ($hostLab) {
    for ($i = 0; $i -lt $HostOrder.Length; $i++) { "leg-$($i+1)-$($HostOrder[$i])" }
} elseif ($Scenario -eq 'ready-reader') { 'B' } elseif ($Scenario -eq 'first-eviction') { 'first-eviction' } elseif ($Scenario -eq 'boundaries') { 'off-1','trace','off-2','legacy','fallback','etw' } else { 'A1','B','A2' }
foreach ($leg in $legs) {
    $variant = if (!$hostLab -and $Scenario -eq 'android') { $leg.Substring(0,1) } else { 'B' }
    $out = Join-Path $evidence $leg
    $markers = Join-Path $work "$leg-markers"
    $null = New-Item -Type Directory -Force $out,$markers
    $isFixed = $Scenario -eq 'outputslot' -and $leg -eq 'B'
    $hostExe = $publishedHost
    if ($hostLab) {
        $policy = $leg.Substring($leg.Length - 1)
        $hostDirectory = Join-Path $work $leg
        $null = New-Item -Type Directory -Force $hostDirectory
        Copy-Item (Join-Path (Split-Path $publishedHost) '*') "$hostDirectory" -Recurse
        $hostExe = Join-Path $hostDirectory 'DriveBench.Host.exe'
        $runtime = Join-Path $hostDirectory 'DriveBench.Host.runtimeconfig.json'
        Set-ReplayHostPolicy $runtime $policy
        Copy-Item $runtime "$out/host.runtimeconfig.json"
        Get-FileHash "$hostExe","$hostDirectory/DriveBench.Host.dll","$hostDirectory/coreclr.dll","$hostDirectory/clrjit.dll" |
            ConvertTo-Json | Set-Content "$out/host-binaries.json"
        $warm = $warmupLab -and [int]$leg.Split('-')[1] -eq $HostWarmupLeg
        $env:DRIVEBENCH_TEST_HOST_WARMUP = if ($warm) { $HostWarmupKind } else { $null }
        if ($warmupLab) { "$warm" | Set-Content "$out/host-warmup-enabled.txt" }
        $env:DRIVEBENCH_REPLAY_COMPACT = if ($HostRecording -eq 'off') { 'off' } else { $null }
    }
    $chosenTransport = if ($isFixed) { $fixedTransport } else { "$files/DriveBench.Transport.dll" }
    if (!$boundaryLab) { Copy-Item $chosenTransport "$harness/DriveBench.Transport.dll" -Force }
    Get-FileHash "$harness/DriveBench.Transport.dll" | ConvertTo-Json | Set-Content "$out/transport.json"
    # The probe runs in its own process outside the measured capture.
    $env:DRIVEBENCH_IPC_BOUNDARIES_DIR = $null
    $env:DRIVEBENCH_TRACE_ORIGINAL_SLOT = $null
    & "$harness/DriveBench.NetworkTests.exe" --slot-probe | Set-Content "$out/slot-probe.txt"
    if ($LASTEXITCODE) { throw "Slot probe failed in $leg" }
    Write-Host "Starting $Scenario $leg (peer $variant, fixed $isFixed, 10s warmup, ${Seconds}s measured)"
    $peer = $null
    $traceProcess = $null
    $recordBoundaries = $boundaryLab -and $leg -notlike 'off-*' -and ($Scenario -ne 'ready-overhead' -or $leg -eq 'B')
    $env:DRIVEBENCH_IPC_BOUNDARIES_DIR = if ($recordBoundaries) { $out } else { $null }
    $env:DRIVEBENCH_TRACE_SKIP_IPC_WARMUP = if ($readinessLab -and $Scenario -ne 'ready-overhead' -and $leg -ne 'B') { '1' } else { $null }
    $env:DRIVEBENCH_TRACE_ORIGINAL_SLOT = if ($leg -eq 'legacy') { '1' } else { $null }
    $env:DRIVEBENCH_TRACE_FEEDBACK_FALLBACK = if ($leg -eq 'fallback') { '1' } else { $null }
    $env:DRIVEBENCH_TRACE_JIT = if ($hostLab -or $leg -eq 'first-eviction' -or $Scenario -in 'ready-cold','ready-reader') { '1' } else { $null }
    $env:DRIVEBENCH_TRACE_CAPTURE_SECONDS = if ($hostLab) { [string]($Seconds+45) } elseif ($Scenario -eq 'ready-reader') { '125' } else { $null }
    $env:DRIVEBENCH_TRACE_LONG = if ($hostLab -and $Seconds -gt 250) { '1' } else { $null }
    if ($hostLab -or $leg -in 'etw','first-eviction' -or $Scenario -in 'ready-cold','ready-reader') {
        $traceProcess = Start-Process -PassThru dotnet.exe -ArgumentList @("`"$collector`"",'capture',"`"$out`"") -RedirectStandardOutput "$out/etw.stdout" -RedirectStandardError "$out/etw.stderr"
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path "$out/etw-ready") -and !$traceProcess.HasExited -and $timer.Elapsed.TotalSeconds -lt 12) {
            Start-Sleep -Milliseconds 100
        }
        if (!(Test-Path "$out/etw-ready")) { 'Kernel trace was unavailable at capture start.' | Set-Content "$out/etw-status.txt" }
    }
    $load = $null
    if ($hostLab) {
        $load = Start-Process -PassThru dotnet.exe -ArgumentList @("`"$work/contention/Contention.dll`"","`"$markers`"","`"$out`"","$HostLoad") -RedirectStandardError "$out/load.stderr"
        $loadBudget = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path "$markers/load-ready")) {
            if ($load.HasExited -or $loadBudget.Elapsed.TotalSeconds -gt 10) { throw 'Replay contention driver did not initialize' }
            Start-Sleep -Milliseconds 50
        }
    }
    [Diagnostics.Stopwatch]::GetTimestamp() | Set-Content "$out/launch-tick.txt"
    $receiver = Start-Process -PassThru "$harness/DriveBench.NetworkTests.exe" -ArgumentList @("`"$hostExe`"","`"$out`"","`"$markers`"") -RedirectStandardOutput "$out/receiver.stdout" -RedirectStandardError "$out/receiver.stderr"
    try {
        $wait = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path "$markers/invite")) {
            if ($receiver.HasExited -or $wait.Elapsed.TotalSeconds -gt 25) { throw 'Windows replay receiver did not prepare' }
            Start-Sleep -Milliseconds 100
        }
        $peer = Start-Process -PassThru java.exe -ArgumentList @('-XX:ActiveProcessorCount=2','-Xms96m','-Xmx96m','-classpath',"`"$peers/peer-$variant.jar;$peers/kotlin-stdlib.jar;$jna`"",'com.drivebench.controller.PeerKt',"`"$markers`"","`"$out`"","$Seconds",'10') -RedirectStandardOutput "$out/jvm.stdout" -RedirectStandardError "$out/jvm.stderr"
        if (!$peer.WaitForExit(($Seconds+26)*1000) -or $peer.ExitCode -ne 0) { throw "Peer failed in $leg" }
        if ($load -and (!$load.WaitForExit(5000) -or $load.ExitCode -ne 0)) { throw "Contention driver failed in $leg" }
        if (!$receiver.WaitForExit(12000) -or $receiver.ExitCode -ne 0) { throw "Receiver failed in $leg" }
        Write-Host (Get-Content "$out/server.txt")
        Write-Host (Get-Content "$out/peer.txt")
    }
    catch {
        $errors += "$leg $($_.Exception.Message)"
        $_.Exception.Message | Set-Content "$out/status.txt"
    }
    finally {
        if ($load -and !$load.HasExited) { Stop-Process -Id $load.Id -Force }
        if ($peer -and !$peer.HasExited) { Stop-Process -Id $peer.Id -Force }
        if (!$receiver.HasExited) {
            Get-CimInstance Win32_Process -Filter "ParentProcessId = $($receiver.Id)" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
            Stop-Process -Id $receiver.Id -Force
        }
        if ($traceProcess) {
            if (!$traceProcess.HasExited) {
                New-Item -Type File -Force "$out/etw-stop" | Out-Null
                if (!$traceProcess.WaitForExit(10000)) { Stop-Process -Id $traceProcess.Id -Force }
            }
            if ($traceProcess.ExitCode -eq 0 -and (Test-Path "$out/scheduler.etl")) {
                & dotnet.exe "$collector" extract "$out" > "$out/etl-extract.stdout" 2> "$out/etl-extract.stderr"
                if ($LASTEXITCODE) { 'Kernel trace extraction failed.' | Set-Content "$out/etw-status.txt" }
            }
            else { 'Kernel trace session failed or could not retire.' | Set-Content "$out/etw-status.txt" }
        }
        Remove-Item -Recurse -Force $markers
    }
}
if ($errors.Count) { throw ($errors -join ', ') }
