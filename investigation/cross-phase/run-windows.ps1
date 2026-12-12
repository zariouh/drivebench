$ErrorActionPreference = 'Stop'
$lab = $PSScriptRoot
$work = Join-Path $env:RUNNER_TEMP 'cross-phase'
$evidence = Join-Path $env:GITHUB_WORKSPACE 'cross-phase-evidence'
$peers = Join-Path $env:GITHUB_WORKSPACE 'compiled-peers'
$null = New-Item -Type Directory -Force $work,$evidence
$asset = 'DriveBench-Windows-Receiver-0.3.53-Host-0.3.34-Receiver-ReadyToRun-x64.zip'
$zip = Join-Path $work $asset
curl.exe -fsSL --retry 2 -o "$zip" "https://github.com/zariouh/drivebench/releases/download/windows-phase9-receiver-v0.3.53/$asset"
if ($LASTEXITCODE) { throw 'Published package could not be downloaded' }
if ((Get-FileHash $zip).Hash -ne 'acd2621dd637e1e550d35d7f092c754a52d2ae1a7ff5403d602e43138b7a8291') { throw 'Published ZIP hash mismatch' }
$jna = Join-Path $work 'jna-5.17.0.jar'
curl.exe -fsSL --retry 2 -o "$jna" 'https://repo.maven.apache.org/maven2/net/java/dev/jna/jna/5.17.0/jna-5.17.0.jar'
if ($LASTEXITCODE -or (Get-FileHash $jna).Hash -ne 'b3a9408e7c51e08ef0e3bfcc08f443f6ec0f6191ba8cd7c18d53d2b22e5bdbc0') { throw 'Standalone JVM timer dependency verification failed' }
$package = Join-Path $work 'package'
Expand-Archive $zip $package
$files = (Get-ChildItem $package -Recurse -Filter DriveBench.Host.exe | Select-Object -First 1).DirectoryName
$hostExe = Join-Path $files 'DriveBench.Host.exe'
$harness = Join-Path $work 'harness'
dotnet publish "$lab/ReceiverHarness.csproj" -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.14 -o "$harness"
if ($LASTEXITCODE) { throw 'Harness build failed' }
foreach ($binary in 'DriveBench.Core.dll','DriveBench.Transport.dll') {
    Copy-Item (Join-Path $files $binary) "$harness/$binary" -Force
    if ((Get-FileHash "$harness/$binary").Hash -ne (Get-FileHash "$files/$binary").Hash) { throw "Binary copy failed: $binary" }
}
Get-FileHash $zip,"$files/DriveBench.Host.exe","$files/DriveBench.Host.dll","$harness/DriveBench.Core.dll","$harness/DriveBench.Transport.dll" |
    Format-Table -HideTableHeaders -AutoSize | Out-String -Width 240 | Set-Content "$evidence/binaries.txt"
Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber | ConvertTo-Json | Set-Content "$evidence/runner-os.json"
Get-CimInstance Win32_Processor | Select-Object Name,NumberOfLogicalProcessors | ConvertTo-Json | Set-Content "$evidence/runner-cpu.json"
powercfg /getactivescheme | Set-Content "$evidence/power.txt"

foreach ($leg in 'A1','B','A2') {
    Write-Host "Starting $leg (8 seconds warmup, 75 seconds measured)"
    $variant = $leg.Substring(0,1)
    $out = Join-Path $evidence $leg
    $markers = Join-Path $work "$leg-markers"
    $null = New-Item -Type Directory -Force $out,$markers
    $receiver = Start-Process -PassThru "$harness/DriveBench.NetworkTests.exe" -ArgumentList @("`"$hostExe`"","`"$out`"","`"$markers`"") -RedirectStandardOutput "$out/receiver.stdout" -RedirectStandardError "$out/receiver.stderr"
    try {
        $wait = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path "$markers/invite")) {
            if ($receiver.HasExited -or $wait.Elapsed.TotalSeconds -gt 25) { throw 'Windows replay receiver not ready' }
            Start-Sleep -Milliseconds 100
        }
        $peer = Start-Process -PassThru java.exe -ArgumentList @('-XX:ActiveProcessorCount=2','-Xms64m','-Xmx64m','-classpath',"`"$peers/peer-$variant.jar;$peers/kotlin-stdlib.jar;$jna`"",'com.drivebench.controller.PeerKt',"`"$markers`"","`"$out`"",'75','8') -RedirectStandardOutput "$out/jvm.stdout" -RedirectStandardError "$out/jvm.stderr"
        if (!$peer.WaitForExit(110000) -or $peer.ExitCode -ne 0) { throw "Peer failed in $leg" }
        if (!$receiver.WaitForExit(12000) -or $receiver.ExitCode -ne 0) { throw "Windows replay receiver failed in $leg" }
        Write-Host (Get-Content "$out/server.txt")
        Write-Host (Get-Content "$out/peer.txt")
    }
    finally {
        if ($peer -and !$peer.HasExited) { Stop-Process -Id $peer.Id -Force }
        if (!$receiver.HasExited) {
            Get-CimInstance Win32_Process -Filter "ParentProcessId = $($receiver.Id)" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
            Stop-Process -Id $receiver.Id -Force
        }
        Remove-Item -Recurse -Force $markers
    }
}
