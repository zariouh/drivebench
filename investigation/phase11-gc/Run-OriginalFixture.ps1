$ErrorActionPreference = 'Stop'
$zip = "$PWD/phase11-original.zip"
$package = "$PWD/original-package"
$evidence = "$PWD/original-evidence"
$null = New-Item -ItemType Directory -Force $evidence
$url = 'https://github.com/zariouh/drivebench/releases/download/windows-phase11-receiver-v0.3.55/DriveBench-Windows-Receiver-0.3.55-Host-0.3.35-Receiver-ReadyToRun-x64.zip'
curl.exe -fsSL --retry 2 -o $zip $url
if ($LASTEXITCODE -or (Get-FileHash $zip).Hash -ne '763e6386e31c1811afdeafd8639939b5730ef96d0ec65d6cff83f943ebcf6a88') { throw 'Candidate ZIP digest differs' }
Expand-Archive $zip $package
$fixtureSource = "$env:RUNNER_TEMP/original-fixture"
git worktree add --detach $fixtureSource 9367746326c643ed23e2814fd31a56c6df2b8272
if ($LASTEXITCODE) { throw 'Original fixture source staging failed' }
dotnet publish "$fixtureSource/tests/DriveBench.NetworkTests" -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -p:TieredCompilation=false -o "$PWD/original-fixture"
if ($LASTEXITCODE) { throw 'Original workload build failed' }
foreach ($name in 'Core', 'Transport') {
    Copy-Item "$package/app/DriveBench.$name.dll" "$PWD/original-fixture" -Force
}
dotnet build investigation/phase11-gc/GcEvents.cs -c Release -o "$PWD/original-collector"
if ($LASTEXITCODE) { throw 'Collector build failed' }
$env:DRIVEBENCH_PHASE11_SOAK = '1'
$env:DRIVEBENCH_SOAK_HANDLE_TYPES = '1'
$collector = "$PWD/original-collector/GcEvents.dll"
$trace = Start-Process dotnet.exe -ArgumentList @($collector,'capture',$evidence) -PassThru -RedirectStandardError "$evidence/trace.stderr"
$null = $trace.Handle
try {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path "$evidence/trace-ready")) {
        if ($trace.HasExited -or $wait.Elapsed.TotalSeconds -gt 15) { throw 'ETW could not start' }
        Start-Sleep -Milliseconds 100
    }
    ./original-fixture/DriveBench.NetworkTests.exe --integrated-trial "$package/app/DriveBench.Host.exe" $evidence 900 -
    if ($LASTEXITCODE) { throw 'Original workload failed' }
} finally {
    $null = New-Item -ItemType File -Force "$evidence/trace-stop"
    if (!$trace.WaitForExit(20000)) { $trace.Kill(); throw 'ETW did not retire' }
}
if ($trace.ExitCode) { throw 'Original-fixture ETW capture failed' }
$ids = foreach ($file in (Get-ChildItem "$evidence/drivebench-latency-*.csv")) {
    $lines = Get-Content $file.FullName -TotalCount 28
    $kind = ($lines[0] -split ',')[1]
    $pidLine = $lines | Where-Object { $_.StartsWith('process,') } | Select-Object -First 1
    if (!$pidLine) { throw "No process ID in $($file.Name)" }
    "$kind,$(($pidLine -split ',')[1])"
}
@('role,pid') + $ids | Set-Content -Encoding ascii "$evidence/processes.csv"
dotnet $collector extract $evidence
if ($LASTEXITCODE) { throw 'Original-fixture ETW reduction failed' }
python investigation/phase11-gc/summarize-original.py $evidence
if ($LASTEXITCODE) { throw 'Original-fixture evidence summary failed' }
