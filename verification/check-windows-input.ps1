# Use the same release fixtures on candidate and PR paths.
param([string]$ExtractedHost)
$ErrorActionPreference = 'Stop'

function Invoke-InputCheck([string]$Label, [string[]]$Arguments) {
    $lines = @(dotnet @Arguments 2>&1 | ForEach-Object { $_.ToString() })
    $code = $LASTEXITCODE
    $lines | Write-Output
    if ($code) {
        $detail = (($lines | Select-Object -Last 15) -join "`n").Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
        Write-Output "::error title=${Label}::$detail"
        throw "Failed $Label ($code)"
    }
}

Invoke-InputCheck 'Network fixture build' @('build','tests/DriveBench.NetworkTests','-c','Release')
$bin = 'tests/DriveBench.NetworkTests/bin/Release/net10.0'
foreach ($case in 'db03','db19-decision','db19-confidence','db20-progress','db20-replacement',
                  'usb-binding','digital-native','digital-ipc','digital-lease') {
    Invoke-InputCheck $case @("$bin/DriveBench.NetworkTests.dll","--$case")
}
Invoke-InputCheck 'digital-spacing' @('run','--project','tests/DriveBench.Integration','-c','Release','--','--digital-spacing')
if ($ExtractedHost) {
    Invoke-InputCheck 'precise-output-loop' @('run','--project','tests/DriveBench.Integration','-c','Release','--no-build','--','--precise-output-loop')
    # The fixture compares the exact native path reported by Process.MainModule.
    $ExtractedHost = (Get-Item -LiteralPath $ExtractedHost).FullName
    $app = Split-Path $ExtractedHost
    Copy-Item "$app/DriveBench.Core.dll","$app/DriveBench.Transport.dll" $bin -Force
    $env:DRIVEBENCH_REQUIRE_COMPACT_PACKAGE = '1'
    $env:DOTNET_TC_QuickJitForLoops = '1'
    $env:COMPlus_TC_QuickJitForLoops = '1'
    foreach ($case in 'portable-host','candidate-ownership') {
        Invoke-InputCheck $case @("$bin/DriveBench.NetworkTests.dll","--$case",$ExtractedHost)
    }
}
