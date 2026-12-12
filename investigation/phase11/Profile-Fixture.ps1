param(
    [Parameter(Mandatory)][string] $Zip,
    [Parameter(Mandatory)][string] $Project,
    [Parameter(Mandatory)][string] $Collector,
    [Parameter(Mandatory)][string] $Evidence
)
$ErrorActionPreference = 'Stop'
$null = New-Item -ItemType Directory -Force $Evidence
$Evidence = (Resolve-Path $Evidence).Path
$collector = (Resolve-Path $Collector).Path
$temp = Join-Path $env:RUNNER_TEMP ('wpf-fixture-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $temp 'package'
$fixture = Join-Path $temp 'fixture'
Expand-Archive -LiteralPath $Zip -DestinationPath $package
dotnet publish $Project -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -p:TieredCompilation=false -o $fixture
if ($LASTEXITCODE) { throw 'Packaged WPF fixture build failed' }
foreach ($name in 'Receiver','Transport','Core') {
    $dll = "DriveBench.$name.dll"
    Copy-Item "$package/app/$dll" "$fixture/$dll" -Force
    if ((Get-FileHash "$package/app/$dll").Hash -ne (Get-FileHash "$fixture/$dll").Hash) {
        throw "Fixture $name assembly does not match the ZIP."
    }
}
$trace = Start-Process dotnet.exe -ArgumentList @("`"$collector`"",'capture',"`"$Evidence`"") -PassThru -RedirectStandardError "$Evidence/trace.stderr"
try {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path "$Evidence/trace-ready")) {
        if ($trace.HasExited -or $wait.Elapsed.TotalSeconds -gt 15) { throw 'ETW could not start.' }
        Start-Sleep -Milliseconds 100
    }
    & "$fixture/DriveBench.ReceiverVisuals.exe" --profile-connection "$package/app/DriveBench.Host.exe" $Evidence
    if ($LASTEXITCODE) { throw 'Active WPF fixture failed.' }
}
catch {
    Write-Host "::error title=Active WPF fixture::$($_.Exception.Message)"
    throw
}
finally {
    $null = New-Item -ItemType File -Force "$Evidence/trace-stop"
    if (!$trace.WaitForExit(15000)) { $trace.Kill(); throw 'ETW failed to retire.' }
}
if ($trace.ExitCode) { throw 'ETW failed to capture the WPF fixture.' }
dotnet $collector summarize $Evidence
if ($LASTEXITCODE) { throw 'ETW found event loss or the fixture could not be summarized.' }
Get-Content "$Evidence/fixture-resources.csv" | ForEach-Object { Write-Host "::notice title=$((Get-Item $Evidence).Name) active fixture::$_" }
