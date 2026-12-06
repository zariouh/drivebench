param(
    [Parameter(Mandatory)][string] $Candidate,
    [Parameter(Mandatory)][string] $Evidence
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP 'drivebench-redesign-comparison'
$null = New-Item -ItemType Directory -Force -Path $root, $Evidence
$baseline = Join-Path $root 'reference.zip'
$url = 'https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.45/DriveBench-Windows-Receiver-0.3.45-Host-0.3.33-x64.zip'
Invoke-WebRequest $url -OutFile $baseline
if ((Get-FileHash -LiteralPath $baseline).Hash -ne '99365a107929442c3a702c6bd4c03e1630bc39b7682c67ef68f866c944559402') {
    throw 'The published 0.3.45 reference ZIP failed checksum verification.'
}
Expand-Archive -LiteralPath $baseline -DestinationPath "$root/reference"
Expand-Archive -LiteralPath $Candidate -DestinationPath "$root/candidate"
if ((Get-Content -Raw "$root/reference/docs/SOURCE_COMMIT.txt").Trim() -ne 'babfb4baf0a1090148765f4ce07ed7f8c626e9a3' -or
    (Get-Content -Raw "$root/candidate/docs/SOURCE_COMMIT.txt").Trim() -ne $env:GITHUB_SHA) {
    throw 'Unexpected reference or candidate source revision.'
}

# Use the same authenticated peer and workload host for both released Windows pipelines.
# Each run loads its package's Core and Transport and starts its actual Host in dry-run mode.
dotnet publish tests/DriveBench.NetworkTests -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -p:DriveBenchReceiverWorkload=true -o "$root/workload"
if ($LASTEXITCODE -ne 0) { throw 'Workload harness build failed.' }

function Invoke-Trial([string] $Package, [string] $Name, [int] $Seconds, [bool] $Recording) {
    $output = Join-Path $Evidence $Name
    $null = New-Item -ItemType Directory -Force -Path $output
    foreach ($assembly in 'DriveBench.Core.dll', 'DriveBench.Transport.dll') {
        Copy-Item -LiteralPath "$root/$Package/app/$assembly" -Destination "$root/workload/$assembly" -Force
    }
    $env:DRIVEBENCH_SOAK_NO_COMPACT = if ($Recording) { $null } else { '1' }
    $env:DRIVEBENCH_TEST_MOVEMENT_SPACING = $null
    & "$root/workload/DriveBench.NetworkTests.exe" --integrated-trial "$root/$Package/app/DriveBench.Host.exe" $output $Seconds '-' 2>&1 |
        Tee-Object -FilePath "$output/workload.log"
    if ($LASTEXITCODE -ne 0) { throw "Authenticated trial $Name failed." }
    $files = @(Get-ChildItem -LiteralPath $output -Filter 'drivebench-latency-*.csv')
    if (!$Recording -and $files.Count -ne 0) { throw 'A non-recording run created recording files.' }
    if ($Recording) {
        if ($files.Count -ne 2) { throw "Expected a complete Receiver and Host recording from $Name." }
        python tools/latency/phase4_report.py $output | Set-Content -LiteralPath "$output/report.txt"
        if ($LASTEXITCODE -ne 0) { throw "Compact recording parser failed for $Name." }
    }
    $fields = @((Get-Content "$output/workload.txt"); (Get-Content "$output/process-metrics.txt"))
    if ($Recording) {
        $fields += Get-Content "$output/report.txt" | Where-Object { $_ -match '^(coverage (HostCompleted|Receiver)|receiver_ingress_total|armed_admission_category|host_verification_category|queue:|fresh-gap:|completion-gap:|frame-to-read:|eligible-to-selection:|backend-submit:|verification:|feedback-processing|feedback-generation)' }
    }
    $annotation = ($fields -join "`n").Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
    Write-Output "::notice title=Authenticated dry-run trial $Name::$annotation"
}

Invoke-Trial reference baseline-first 60 $true
Invoke-Trial candidate redesign-first 60 $true
Invoke-Trial candidate redesign-second 60 $true
Invoke-Trial reference baseline-second 60 $true
Invoke-Trial reference baseline-off 30 $false
Invoke-Trial candidate redesign-off 30 $false
Invoke-Trial candidate redesign-five-minutes 300 $true
Invoke-Trial reference baseline-five-minutes 300 $true
