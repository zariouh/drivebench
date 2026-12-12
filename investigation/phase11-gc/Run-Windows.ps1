param([Parameter(Mandatory)][string]$Zip, [Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Digest)
$ErrorActionPreference = 'Stop'
$root = $PWD.Path
$lab = Join-Path $root 'replay-source/investigation/cross-phase'
$work = Join-Path $env:RUNNER_TEMP 'phase11-gc'
$out = Join-Path $root 'gc-evidence'
$markers = Join-Path $work 'private'
$null = New-Item -ItemType Directory -Force $work,$out,$markers
if ((Get-FileHash $Zip).Hash -ne $Digest) { throw 'Published ZIP changed' }
Expand-Archive $Zip -DestinationPath "$work/package"
$package = "$work/package/app"
if ((Get-Content "$work/package/docs/SOURCE_COMMIT.txt" -Raw).Trim() -ne $Source) { throw 'Published source identity disagrees with run matrix' }
git worktree add --detach "$work/source" $Source
if ($LASTEXITCODE) { throw 'Could not stage matching harness dependencies' }
$fixture = "$work/source/verification/replay-harness"
$null = New-Item -ItemType Directory -Force $fixture
Copy-Item "$lab/ReceiverHarness.csproj" $fixture
$program = Get-Content "$lab/Program.cs" -Raw
$memoryLoop = @'
var resourceSampler = Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
    var records = new List<string>(36)
    {
        "qpc_us,allocated,live_estimate,heap_at_last_gc,committed_at_last_gc,fragmented_at_last_gc,gen0,gen1,gen2,receiver_private,receiver_working,receiver_handles,host_private,host_working,host_handles"
    };
    using var local = Process.GetCurrentProcess();
    using var remote = Process.GetProcessById(hostProcess.Id);
    do
    {
        local.Refresh(); remote.Refresh();
        var lastGc = GC.GetGCMemoryInfo();
        records.Add(FormattableString.Invariant(
            $"{MonoClock.Us},{GC.GetTotalAllocatedBytes(false)},{GC.GetTotalMemory(false)},{lastGc.HeapSizeBytes},{lastGc.TotalCommittedBytes},{lastGc.FragmentedBytes},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{local.PrivateMemorySize64},{local.WorkingSet64},{local.HandleCount},{remote.PrivateMemorySize64},{remote.WorkingSet64},{remote.HandleCount}"));
    } while (await timer.WaitForNextTickAsync() && !File.Exists(Path.Combine(markers, "stop")));
    File.WriteAllLines(Path.Combine(output, "resources.csv"), records);
});
File.WriteAllText(Path.Combine(output, "gc-policy.txt"),
    $"receiver_server_gc={System.Runtime.GCSettings.IsServerGC} receiver_latency_mode={System.Runtime.GCSettings.LatencyMode}");
await Marker("start");
'@
if (!$program.Contains('await Marker("start");') -or !$program.Contains('FromMinutes(7)')) { throw 'Pinned harness shape changed' }
$program.Replace('FromMinutes(7)', 'FromMinutes(17)').Replace('await Marker("start");', $memoryLoop).
    Replace('receiver.SaveCompactTiming();', 'receiver.SaveCompactTiming(); await resourceSampler;') |
    Set-Content -Encoding utf8 "$fixture/Program.cs"
dotnet publish "$fixture/ReceiverHarness.csproj" -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -o "$work/harness"
if ($LASTEXITCODE) { throw 'Replay harness build failed' }
foreach ($name in 'Core','Transport') {
    Copy-Item "$package/DriveBench.$name.dll" "$work/harness" -Force
    if ((Get-FileHash "$package/DriveBench.$name.dll").Hash -ne (Get-FileHash "$work/harness/DriveBench.$name.dll").Hash) { throw 'Replay assembly differs from the package' }
}
dotnet build investigation/phase11-gc/GcEvents.cs -c Release -o "$work/collector"
if ($LASTEXITCODE) { throw 'Collector build failed' }
foreach ($name in 'Receiver','Host') {
    Copy-Item "$package/DriveBench.$name.runtimeconfig.json" $out
}
Get-ChildItem Env: | Where-Object Name -match '^(DOTNET_|COMPlus_)(gc|GC)' |
    Select-Object -ExpandProperty Name | Set-Content "$out/gc-environment-overrides.txt"
$env:DRIVEBENCH_HOST_POLICY_CAPTURE = '1'
$trace = Start-Process dotnet.exe -ArgumentList @("$work/collector/GcEvents.dll", 'capture', $out) -PassThru -RedirectStandardError "$out/trace.stderr"
$null = $trace.Handle
$receiver = $null
$peer = $null
try {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path "$out/trace-ready")) {
        if ($trace.HasExited -or $wait.Elapsed.TotalSeconds -gt 15) { throw 'ETW did not initialize' }
        Start-Sleep -Milliseconds 100
    }
    $receiver = Start-Process "$work/harness/DriveBench.NetworkTests.exe" -ArgumentList @("$package/DriveBench.Host.exe", $out, $markers) -PassThru -RedirectStandardError "$out/receiver.stderr"
    $null = $receiver.Handle
    $wait.Restart()
    while (!(Test-Path "$markers/invite")) {
        if ($receiver.HasExited -or $wait.Elapsed.TotalSeconds -gt 30) { throw 'Replay Receiver could not start' }
        Start-Sleep -Milliseconds 100
    }
    $classpath = "$root/peer/sustained.jar;$root/peer/peer-B.jar;$root/peer/kotlin-stdlib.jar;$root/peer/jna-5.17.0.jar"
    $peer = Start-Process java.exe -ArgumentList @('-XX:ActiveProcessorCount=2','-Xms96m','-Xmx96m','-classpath',$classpath,'com.drivebench.controller.PeerKt',$markers,$out,'900','10') -PassThru -RedirectStandardError "$out/peer.stderr"
    $null = $peer.Handle
    if (!$peer.WaitForExit(940000) -or $peer.ExitCode -ne 0) { throw 'Phone replay did not complete its 15-minute run' }
    if (!$receiver.WaitForExit(38000) -or $receiver.ExitCode -ne 0) { throw 'Receiver did not retire' }
}
catch {
    Write-Host "::error title=GC replay::$($_.Exception.Message)"
    foreach ($name in 'receiver','peer','trace') {
        if (Test-Path "$out/$name.stderr") { Get-Content "$out/$name.stderr" -Tail 3 | ForEach-Object { Write-Host "::notice::$_" } }
    }
    throw
}
finally {
    if ($peer -and !$peer.HasExited) { $peer.Kill($true) }
    if ($receiver -and !$receiver.HasExited) { $receiver.Kill($true) }
    $null = New-Item -ItemType File -Force "$out/trace-stop"
    if (!$trace.WaitForExit(20000)) { $trace.Kill(); throw 'ETW did not retire' }
}
if ($trace.ExitCode) { throw 'ETW capture failed' }
dotnet "$work/collector/GcEvents.dll" extract $out
if ($LASTEXITCODE) { throw 'ETW reduction found event loss or failed' }
python investigation/phase11-gc/summarize.py $out "$lab/summarize.py"
if ($LASTEXITCODE) { throw 'Evidence summary failed' }
