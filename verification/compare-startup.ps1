param([string] $BaselineZip, [string] $CandidateZip)

$ErrorActionPreference = 'Stop'
$baseline = 'd43dfeb3b31ffed667c3c4879102368da583613f'
$work = Join-Path $env:RUNNER_TEMP 'receiver-samples'
$fixture = Join-Path $work 'source'
git worktree add --detach $fixture $baseline
if ($LASTEXITCODE) { throw 'Cannot prepare baseline fixture' }
# Compile one test executable against the older assembly versions. Each leg
# then runs the exact corresponding packaged DLLs and native controller Host.
Copy-Item tests/DriveBench.ReceiverVisuals/LifecycleSample.cs "$fixture/tests/DriveBench.ReceiverVisuals"
Copy-Item tests/DriveBench.NetworkTests/Program.cs "$fixture/tests/DriveBench.NetworkTests"
$program = "$fixture/tests/DriveBench.ReceiverVisuals/Program.cs"
$entry = (Get-Content tests/DriveBench.ReceiverVisuals/Program.cs | Where-Object { $_ -match 'lifecycle-sample' })
(Get-Content -Raw $program).Replace('        if (args is ["--drive"', "$entry`n" + '        if (args is ["--drive"') | Set-Content $program
dotnet publish "$fixture/tests/DriveBench.ReceiverVisuals" -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -o "$work/bin"
if ($LASTEXITCODE) { throw 'Cannot build the shared WPF fixture' }
$env:DRIVEBENCH_TEST_120HZ = '1'
foreach ($leg in 'A1','B','A2') {
    $archive = if ($leg -eq 'B') { $CandidateZip } else { $BaselineZip }
    Expand-Archive -LiteralPath $archive -DestinationPath "$work/$leg"
    foreach ($part in 'Core','Transport','Receiver') {
        Copy-Item "$work/$leg/app/DriveBench.$part.dll" "$work/bin/" -Force
    }
    $out = Join-Path $PWD "artifacts/samples/$leg"
    $lines = @(& "$work/bin/DriveBench.ReceiverVisuals.exe" --lifecycle-sample "$work/$leg/app/DriveBench.Host.exe" $out 2>&1)
    if ($LASTEXITCODE) {
        Write-Host "::error title=Sample ${leg}::$($lines | Select-Object -Last 10 | Out-String -Stream | Join-String -Separator ' ')"
        throw 'Sample failed'
    }
    $lines | Set-Content "$out/sample.txt"
    foreach ($line in $lines) { Write-Host "::notice title=Sample ${leg}::$line" }
    $metrics = @(Get-Content -LiteralPath (Get-ChildItem "$out/*.csv").FullName |
        Where-Object { $_ -match '^metric,(HostRead,0|HostCompleted,[14]|Receiver,0),' })
    foreach ($metric in $metrics) { Write-Host "::notice title=Compact ${leg}::$metric" }
    if ($metrics.Count -ne 4) { throw 'Incomplete matched recording' }
}
