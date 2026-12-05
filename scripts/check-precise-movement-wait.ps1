param(
    [Parameter(Mandatory)][string] $Candidate,
    [Parameter(Mandatory)][ValidateSet('normal', 'spacing')][string] $Group,
    [Parameter(Mandatory)][string] $Results
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP "drivebench-movement-$Group"
New-Item -ItemType Directory -Path $root, $Results | Out-Null
$baselineCommit = 'c656f47cc749c4c10afa046c578ea18c75e2c132'
$baselineZip = Join-Path $root 'managed.zip'
$baselineUrl = 'https://github.com/zariouh/drivebench/releases/download/windows-integrated-v0.3.41/DriveBench-Windows-Receiver-0.3.41-Host-0.3.32-x64.zip'
Invoke-WebRequest $baselineUrl -OutFile $baselineZip
if ((Get-FileHash $baselineZip).Hash -ne '7a3320903743c4df1cd5bff3695fa739067f7c227d7b622a6d96084a87d7c05c') {
    throw 'The managed-wait reference ZIP did not match the published checksum.'
}
Expand-Archive $baselineZip "$root/Managed wait"
Expand-Archive $Candidate "$root/Precise wait"
if ((Get-Content "$root/Managed wait/docs/SOURCE_COMMIT.txt" -Raw).Trim() -ne $baselineCommit -or
    (Get-Content "$root/Precise wait/docs/SOURCE_COMMIT.txt" -Raw).Trim() -ne $env:GITHUB_SHA) {
    throw 'Unexpected reference or candidate source.'
}

# One Receiver workload and one peer executable for both released Host binaries.
dotnet publish tests/DriveBench.NetworkTests -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -p:DriveBenchReceiverWorkload=true -o "$root/workload"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($assembly in 'DriveBench.Core.dll', 'DriveBench.Transport.dll') {
    Copy-Item -LiteralPath "$root/Precise wait/app/$assembly" -Destination "$root/workload/$assembly" -Force
}
$experimental = @('DRIVEBENCH_IPC_MODE', 'DRIVEBENCH_FEEDBACK_MODE', 'DRIVEBENCH_HOST_TIERING',
    'DRIVEBENCH_RECEIVER_TIERING', 'DRIVEBENCH_TIERING_PROFILE', 'DRIVEBENCH_PRECISE_OUTPUT_WAIT',
    'DOTNET_TieredCompilation', 'COMPlus_TieredCompilation')
foreach ($name in $experimental) { [Environment]::SetEnvironmentVariable($name, $null) }

function Write-Evidence([string] $Name, [string[]] $Lines) {
    $summary = ($Lines -join [Environment]::NewLine).Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
    Write-Output "::notice title=Windows ${Name}::$summary"
}

function Run-Trial([string] $Name, [bool] $Baseline, [int] $Seconds, [bool] $Record = $true) {
    $out = Join-Path $Results $Name
    New-Item -ItemType Directory $out | Out-Null
    $env:DRIVEBENCH_TEST_MOVEMENT_SPACING = if ($Group -eq 'spacing') { '1' } else { $null }
    $env:DRIVEBENCH_SOAK_NO_COMPACT = if ($Record) { $null } else { '1' }
    $hostExe = if ($Baseline) { "$root/Managed wait/app/DriveBench.Host.exe" } else { "$root/Precise wait/app/DriveBench.Host.exe" }
    $log = Join-Path $out 'workload.log'
    & "$root/workload/DriveBench.NetworkTests.exe" --integrated-trial $hostExe $out $Seconds '-' 2>&1 | Tee-Object $log
    if ($LASTEXITCODE -ne 0) {
        $failure = ((Get-Content $log | Select-Object -Last 12) -join ' ')
        throw "Workload $Name failed: $failure"
    }
    $recordings = @(Get-ChildItem $out -Filter 'drivebench-latency-*.csv')
    if (!$Record) {
        if ($recordings.Count -ne 0) { throw 'A recording was created with recording disabled.' }
        $pidText = (Get-Content (Join-Path $out 'host-pid') -Raw).Trim()
        $profile = Get-Content -LiteralPath "$env:LOCALAPPDATA/DriveBench/host.log" | Where-Object { $_ -like "* output-pid=$pidText *" -and $_ -like '* Started dry-run *' } | Select-Object -Last 1
        if (!$profile -or (!$Baseline -and $profile -notlike '*movement-wait=precise; high-resolution timer created;*')) {
            throw "Missing expected startup timer evidence for $Name."
        }
        Write-Evidence $Name @($profile; Get-Content "$out/process-metrics.txt"; Get-Content "$out/workload.txt")
        return
    }
    if ($recordings.Count -ne 2) { throw "Expected Receiver and Host compact recordings for $Name." }
    $hostRows = Get-Content (Get-ChildItem $out -Filter 'drivebench-latency-host-*.csv').FullName
    if (!$Baseline -and !($hostRows -match '^host_movement_wait,precise; high-resolution timer created$')) {
        throw "Native timer was unavailable or fell back in $Name."
    }
    if (!$Baseline -and $Group -eq 'spacing' -and !($hostRows -match '^category,HostMovementWait,6,[1-9][0-9]*$')) {
        throw 'The forced-spacing workload did not observe a single packaged native timer wake.'
    }
    $report = @(python tools/latency/phase4_report.py $out)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $report | Set-Content "$out/report.txt"
    $summary = @($report -match '^(profile|start_us|coverage (HostCompleted|HostMovementWait)|receiver_ingress_total|armed_admission_category|host_verification_category|movement_wait_category|host_movement_wait|queue:|fresh-gap:|completion-gap:|frame-to-read:|eligible-to-selection:|.*wait-overshoot:|native-timer-overshoot:|native-wait-timeout-overshoot:|backend-submit:|verification:)')
    Write-Evidence $Name $summary
}

if ($Group -eq 'normal') {
    Run-Trial managed-60-first $true 60
    Run-Trial precise-60-first $false 60
    Run-Trial precise-60-second $false 60
    Run-Trial managed-60-second $true 60
    Run-Trial managed-60-off $true 30 $false
    Run-Trial precise-60-off $false 30 $false
} else {
    Run-Trial managed-spacing $true 30
    Run-Trial precise-spacing $false 30
    Run-Trial precise-spacing-off $false 15 $false
    Run-Trial managed-spacing-off $true 15 $false
    $bench = @(dotnet run --project tests/DriveBench.Integration -c Release -- --movement-wait-benchmark)
    if ($LASTEXITCODE -ne 0) { throw "Controlled movement wait benchmark failed: $($bench -join ' ')" }
    $bench | Set-Content "$Results/movement-benchmark.txt"
    Write-Evidence 'controlled spacing' @($bench -match '^(managed|precise) recording=')
}
