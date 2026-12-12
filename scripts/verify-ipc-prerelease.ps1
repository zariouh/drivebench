param([switch] $ReferenceOnly, [switch] $Phase11Comparison, [switch] $RecordingOff)

$ErrorActionPreference = 'Stop'
$root = $PWD.Path
$lab = Join-Path $root 'replay-source/investigation'
$work = Join-Path $env:RUNNER_TEMP 'integrated-replay'
$null = New-Item -Type Directory -Force $work
$baselineSource = Join-Path $work 'reference-source'
$baselineRevision = if ($ReferenceOnly -or $Phase11Comparison) { "4e3187b6c798f2289f3bd28235405afab5b9ff6d" } else { "9bfdd248fa0cf941979ea9a9a76506450184defa" }
git worktree add --detach "$baselineSource" $baselineRevision
if ($LASTEXITCODE) { throw 'Could not stage the baseline replay harness' }
$sources = if ($ReferenceOnly) { @{ baseline=$baselineSource } } else { @{ baseline=$baselineSource; candidate=$root } }
foreach ($variant in $sources.Keys) {
    $fixture = Join-Path $sources[$variant] 'verification/replay-harness'
    $null = New-Item -ItemType Directory -Force $fixture
    Copy-Item "$lab/cross-phase/Program.cs","$lab/cross-phase/ReceiverHarness.csproj" $fixture
    dotnet publish "$fixture/ReceiverHarness.csproj" -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -o "$work/harness-$variant"
    if ($LASTEXITCODE) { throw "Replay harness build failed for $variant" }
}
dotnet build "$lab/ipc-boundaries/KernelEvents.cs" -c Release -o "$work/collector"
if ($LASTEXITCODE) { throw 'Replay collector build failed' }
$collector = "$work/collector/KernelEvents.dll"
. "$lab/ipc-readiness/etw.ps1"
$base = Join-Path $work 'phase9.zip'
$url = 'https://github.com/zariouh/drivebench/releases/download/windows-phase9-receiver-v0.3.53/DriveBench-Windows-Receiver-0.3.53-Host-0.3.34-Receiver-ReadyToRun-x64.zip'
$digest = 'acd2621dd637e1e550d35d7f092c754a52d2ae1a7ff5403d602e43138b7a8291'
if ($ReferenceOnly -or $Phase11Comparison) {
    $url = 'https://github.com/zariouh/drivebench/releases/download/windows-ipc-readiness-v0.3.54/DriveBench-Windows-Receiver-0.3.54-Host-0.3.35-Receiver-ReadyToRun-x64.zip'
    $digest = '0ac36ca9b88a40af6211fd75e42d75670837a79f5a155945f86ee1706c51b9a0'
}
curl.exe -fsSL --retry 2 -o "$base" $url
if ($LASTEXITCODE -or (Get-FileHash $base).Hash -ne $digest) { throw 'Reference ZIP identity failed' }
$peerPath = Join-Path $root 'compiled-peers'
$jna = Join-Path $peerPath 'jna-5.17.0.jar'
if ((Get-FileHash $jna).Hash -ne 'b3a9408e7c51e08ef0e3bfcc08f443f6ec0f6191ba8cd7c18d53d2b22e5bdbc0') { throw 'JVM timer dependency verification failed' }
$archives = [ordered]@{ baseline=$base }
if (!$ReferenceOnly) { $archives.candidate = (Get-Item artifacts/portable/*.zip).FullName }
if ($Phase11Comparison) { $archives['baseline-repeat'] = $base }
$seconds = if ($RecordingOff) { '55' } else { '125' }
if ($RecordingOff) { $env:DRIVEBENCH_REPLAY_COMPACT = 'off' }
$env:DRIVEBENCH_TRACE_CAPTURE_SECONDS = '160'
$env:DRIVEBENCH_HOST_POLICY_CAPTURE = '1'
foreach ($variant in $archives.Keys) {
    $harnessRole = if ($variant -eq 'baseline-repeat') { 'baseline' } else { $variant }
    $harness = Join-Path $work "harness-$harnessRole"
    $package = Join-Path $work $variant
    $out = Join-Path $root "artifacts/ipc-evidence/$variant"
    $markers = Join-Path $work "$variant-markers"
    $null = New-Item -Type Directory -Force $out,$markers
    Expand-Archive -LiteralPath $archives[$variant] -DestinationPath $package
    foreach ($name in 'Core','Transport') {
        $dll = "DriveBench.$name.dll"
        Copy-Item "$package/app/$dll" "$harness/$dll" -Force
        if ((Get-FileHash "$package/app/$dll").Hash -ne (Get-FileHash "$harness/$dll").Hash) { throw "$name does not match the package" }
    }
    Copy-Item "$package/app/DriveBench.Host.runtimeconfig.json" "$out/host.runtimeconfig.json"
    & "$harness/DriveBench.NetworkTests.exe" --slot-probe | Set-Content "$out/slot-probe.txt"
    if ($LASTEXITCODE) { throw 'OutputSlot probe failed' }
    $trace = Start-ReadinessTrace $collector $out
    $receiver = $null
    $peer = $null
    try {
        $receiver = Start-Process -PassThru "$harness/DriveBench.NetworkTests.exe" -ArgumentList @("`"$package/app/DriveBench.Host.exe`"","`"$out`"","`"$markers`"") -RedirectStandardOutput "$out/receiver.stdout" -RedirectStandardError "$out/receiver.stderr"
        $wait = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path "$markers/invite")) {
            if ($receiver.HasExited -or $wait.Elapsed.TotalSeconds -gt 25) { throw 'Replay receiver did not start' }
            Start-Sleep -Milliseconds 100
        }
        $peer = Start-Process -PassThru java.exe -ArgumentList @('-XX:ActiveProcessorCount=2','-Xms96m','-Xmx96m','-classpath',"`"$peerPath/peer-B.jar;$peerPath/kotlin-stdlib.jar;$jna`"",'com.drivebench.controller.PeerKt',"`"$markers`"","`"$out`"",$seconds,'10') -RedirectStandardError "$out/peer.stderr"
        if (!$peer.WaitForExit(150000) -or $peer.ExitCode -ne 0) { throw "$variant peer failed" }
        if (!$receiver.WaitForExit(12000) -or $receiver.ExitCode -ne 0) { throw "$variant receiver failed" }
    }
    finally {
        if ($peer -and !$peer.HasExited) { $peer.Kill($true) }
        if ($receiver -and !$receiver.HasExited) { $receiver.Kill($true) }
        Stop-ReadinessTrace $trace $collector $out
    }
}
if ($RecordingOff) {
    foreach ($variant in $archives.Keys) {
        $data = (Get-Content "$root/artifacts/ipc-evidence/$variant/server.txt") -join ' '
        $peerSummary = (Get-Content "$root/artifacts/ipc-evidence/$variant/peer.txt") -join ' '
        if ($data -notmatch 'connected=True armed=True' -or $peerSummary -notmatch 'recoveries=0') { throw "Recording-off run failed: $variant" }
        Write-Host "::notice title=$variant recording-off native replay::$data $peerSummary"
    }
    exit 0
}
$options = @()
if ($Phase11Comparison) { $options += '--phase11-comparison' }
if ($ReferenceOnly) { $options += '--integrated-reference' }
python "$root/scripts/verify-ipc-replay.py" "$lab/cross-phase" "$root/artifacts/ipc-evidence" @options
if ($LASTEXITCODE) { throw 'Integrated replay evidence did not satisfy the required checks' }
