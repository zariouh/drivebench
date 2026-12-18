# Use the same release fixtures on candidate and PR paths.
$ErrorActionPreference = 'Stop'
dotnet build tests/DriveBench.NetworkTests -c Release
if ($LASTEXITCODE) { throw 'Network test compilation failed' }
foreach ($case in 'db03','db19-decision','db19-confidence','db20-progress','db20-replacement',
                  'usb-binding','digital-native','digital-ipc','digital-lease') {
    dotnet tests/DriveBench.NetworkTests/bin/Release/net10.0/DriveBench.NetworkTests.dll "--$case"
    if ($LASTEXITCODE) { throw "Failed $case" }
}
dotnet run --project tests/DriveBench.Integration -c Release -- --digital-spacing
if ($LASTEXITCODE) { throw 'Failed digital spacing' }
