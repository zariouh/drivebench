param(
    [Parameter(Mandatory)][string] $Candidate,
    [Parameter(Mandatory)][ValidateSet('paired', 'soak', 'runtime')][string] $Group,
    [Parameter(Mandatory)][string] $Results
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP "drivebench-$Group"
New-Item -ItemType Directory -Path $root, $Results | Out-Null
$baselineCommit = 'eb7ca001c88193ea8c1a30ab0848fcd062ea318e'
$baselineZip = Join-Path $root 'phase5.zip'
$baselineUrl = 'https://github.com/zariouh/drivebench/releases/download/stability-phase5-v0.3.40-minimal/DriveBench-Windows-Receiver-0.3.40-Host-0.3.31-x64-phase5-minimal.zip'
Invoke-WebRequest $baselineUrl -OutFile $baselineZip
if ((Get-FileHash $baselineZip).Hash -ne '6edbf4e005b87c0221a64c3d5ec7cc8d3689aa37550d00378af6afad7ca756be') {
    throw 'The Phase 5 reference ZIP did not match the published checksum.'
}
Expand-Archive $baselineZip "$root/Phase 5"
Expand-Archive $Candidate "$root/Integrated Windows"
if ((Get-Content "$root/Phase 5/docs/SOURCE_COMMIT.txt" -Raw).Trim() -ne $baselineCommit) {
    throw 'Unexpected reference source.'
}
if ((Get-Content "$root/Integrated Windows/docs/SOURCE_COMMIT.txt" -Raw).Trim() -ne $env:GITHUB_SHA) {
    throw 'Unexpected candidate source.'
}

git worktree add --detach "$root/reference-source" $baselineCommit
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$candidateCommit = $env:GITHUB_SHA
$env:GITHUB_SHA = $baselineCommit
Push-Location "$root/reference-source"
try {
    dotnet publish tests/DriveBench.NetworkTests -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -o "$root/reference-workload"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
    Pop-Location
    $env:GITHUB_SHA = $candidateCommit
}
dotnet publish tests/DriveBench.NetworkTests -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -p:DriveBenchReceiverWorkload=true -o "$root/integrated-workload"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# Use the exact shipped traffic-processing assemblies in both workload processes.
foreach ($assembly in 'DriveBench.Core.dll', 'DriveBench.Transport.dll') {
    Copy-Item -LiteralPath "$root/Phase 5/app/$assembly" -Destination "$root/reference-workload/$assembly" -Force
    Copy-Item -LiteralPath "$root/Integrated Windows/app/$assembly" -Destination "$root/integrated-workload/$assembly" -Force
}

$collector = '-'
if ($Group -eq 'runtime') {
    dotnet build tools/latency/HostRuntimeEvents.cs -c Release -o "$root/collector"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $collector = "$root/collector/HostRuntimeEvents.dll"
}

$experimental = @('DRIVEBENCH_IPC_MODE', 'DRIVEBENCH_FEEDBACK_MODE', 'DRIVEBENCH_HOST_TIERING',
    'DRIVEBENCH_RECEIVER_TIERING', 'DRIVEBENCH_TIERING_PROFILE', 'DOTNET_TieredCompilation', 'COMPlus_TieredCompilation')
foreach ($name in $experimental) { [Environment]::SetEnvironmentVariable($name, $null) }

function Run-Trial([string] $Name, [bool] $Baseline, [int] $Seconds, [bool] $Pressure = $false, [bool] $Record = $true) {
    $out = Join-Path $Results $Name
    New-Item -ItemType Directory $out | Out-Null
    $env:DRIVEBENCH_BENCHMARK_PRESSURE = if ($Pressure) { 'cpu' } else { $null }
    $env:DRIVEBENCH_SOAK_NO_COMPACT = if ($Record) { $null } else { '1' }
    $log = Join-Path $out 'workload.log'
    if ($Baseline) {
        & "$root/reference-workload/DriveBench.NetworkTests.exe" --phase5-trial "$root/Phase 5/app/DriveBench.Host.exe" $out $Seconds active $collector 2>&1 | Tee-Object $log
    } else {
        & "$root/integrated-workload/DriveBench.NetworkTests.exe" --integrated-trial "$root/Integrated Windows/app/DriveBench.Host.exe" $out $Seconds $collector 2>&1 | Tee-Object $log
    }
    if ($LASTEXITCODE -ne 0) {
        $failure = ((Get-Content $log | Select-Object -Last 12) -join ' ').Replace('%','%25')
        throw "Workload $Name failed: $failure"
    }
    $recordings = @(Get-ChildItem $out -Filter 'drivebench-latency-*.csv')
    if (!$Record) {
        if ($recordings.Count -ne 0) { throw 'A recording was created with recording disabled.' }
        return
    }
    if ($recordings.Count -ne 2) { throw "Expected Receiver and Host compact recordings for $Name." }
    foreach ($role in 'receiver', 'host') {
        $rows = Get-Content (Get-ChildItem $out -Filter "drivebench-latency-$role-*.csv").FullName
        $workers = if ($role -eq 'receiver') { 'ipc-writer', 'udp-ingress', 'udp-admission', 'udp-feedback' } else { 'ipc-reader', 'controller-output' }
        $threads = foreach ($worker in $workers) {
            $row = $rows | Where-Object { $_ -match "^worker,$worker,[1-9][0-9]*$" }
            if (!$row) { throw "Worker $worker missing from $Name." }
            ($row -split ',')[-1]
        }
        if (@($threads | Sort-Object -Unique).Count -ne $workers.Count) { throw "Worker threads overlap in $Name." }
        if ($role -eq 'host' -and !($rows -match '^host_runtime,\.NET 10\.0\.14,optimized-loop,tiering-env=default,')) {
            throw "Unexpected Host runtime profile in $Name."
        }
    }
    $report = @(python tools/latency/phase4_report.py $out)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $report | Set-Content "$out/report.txt"
    $summary = ($report -match '^(profile|start_us|execution_profile|coverage|receiver_ingress_total|armed_admission_category|queue:|fresh-gap:|completion-gap:|accept-to-write:|pipe-write:|frame-to-read:|generation-to-worker:|generation-to-send:|send-deadline-late:|post-wake:|backend-submit:|verification:)') -join [Environment]::NewLine
    $summary = $summary.Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
    Write-Output "::notice title=Windows ${Name}::$summary"
}

switch ($Group) {
    paired {
        Run-Trial phase5-first $true 120
        Run-Trial integrated-first $false 120
        Run-Trial integrated-second $false 120
        Run-Trial phase5-second $true 120
        Run-Trial integrated-cpu $false 60 $true
        Run-Trial phase5-cpu $true 60 $true
        Run-Trial integrated-recording-off $false 20 $false $false
    }
    soak {
        Run-Trial phase5-soak $true 600
        Run-Trial integrated-soak $false 600
    }
    runtime {
        Run-Trial integrated-runtime $false 195
        $capture = Join-Path $Results 'integrated-runtime'
        foreach ($role in 'receiver', 'host') {
            if ((Get-Content "$capture/$role/runtime-coverage.txt" -Raw).Trim() -ne 'events_lost=0') {
                throw "Incomplete $role runtime trace."
            }
        }
        $hostRows = Import-Csv "$capture/host/runtime-events.csv"
        $receiverRows = Import-Csv "$capture/receiver/runtime-events.csv"
        $outputLoop = @($hostRows | Where-Object { $_.event -eq 'jit-load' -and $_.method -eq 'DriveBench.Host.OutputLoop.Run' })
        if ($outputLoop.Count -ne 1 -or $outputLoop[0].tier -ne 'Optimized') {
            throw "Unexpected packaged Host Run method loads: $($outputLoop.tier -join ', ')"
        }
        # Some EventPipe sessions omit the settings event. Use positive method-load evidence for both tiers.
        $hostLoads = @($hostRows | Where-Object { $_.event -eq 'jit-load' -and $_.method -like 'DriveBench.Host.*' })
        $quickLoads = @($hostLoads | Where-Object tier -Match '^QuickJit')
        $tierOneLoads = @($hostLoads | Where-Object tier -Match '^OptimizedTier1')
        if ($quickLoads.Count -eq 0 -or $tierOneLoads.Count -eq 0) {
            throw "Packaged Host method tier evidence is incomplete: quick=$($quickLoads.Count), tier1=$($tierOneLoads.Count)."
        }
        if (!($receiverRows | Where-Object { $_.event -eq 'jit-load' -and $_.method -like 'DriveBench.Transport.*' -and $_.tier -eq 'Optimized' }) -or
            ($receiverRows | Where-Object { $_.event -eq 'jit-load' -and $_.method -like 'DriveBench.Transport.*' -and $_.tier -match 'QuickJit|Tier0|Tier1' })) {
            throw 'The Receiver transport workload did not demonstrate upfront compilation.'
        }
        if (!($hostRows | Where-Object method -like 'DriveBench.Host.HostFrameReader.ReadDedicated') -or
            !($receiverRows | Where-Object method -like 'DriveBench.Core.NativeFeedbackSend.*')) {
            throw 'Dedicated pipe reader or native feedback code was absent from the CLR trace.'
        }
        Write-Output "::notice::Host compiled OutputLoop.Run once with upfront optimization. Other Host methods recorded $($quickLoads.Count) quick and $($tierOneLoads.Count) tier-1 loads. Receiver transport compiled upfront."
    }
}
