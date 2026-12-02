@echo off
setlocal
rem Run this from the tools folder of an extracted portable bundle.
set "DRIVEBENCH_TOOL_DIR=%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$ErrorActionPreference='Stop'; $root=Split-Path ($env:DRIVEBENCH_TOOL_DIR.TrimEnd([char]92)) -Parent; $launcher=Join-Path $root 'DriveBench.exe'; $capture=Join-Path $root 'app\DriveBench.Capture.exe'; if (!(Test-Path -LiteralPath $launcher) -or !(Test-Path -LiteralPath $capture)) { throw 'Extract the complete DriveBench ZIP first.' }; $env:DRIVEBENCH_LATENCY_TRACE_DIR=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ('DriveBench-latency-' + [guid]::NewGuid().ToString('N').Substring(0,8)); $env:DRIVEBENCH_ADMISSION_TRACE='1'; New-Item -ItemType Directory -Path $env:DRIVEBENCH_LATENCY_TRACE_DIR | Out-Null; Write-Host ('Windows application traces: ' + $env:DRIVEBENCH_LATENCY_TRACE_DIR); Start-Process -FilePath $launcher -WorkingDirectory $root; Start-Process -FilePath $capture -WorkingDirectory (Split-Path $capture -Parent) -Verb RunAs"
if errorlevel 1 echo Could not start the complete recording setup.
echo Follow the capture window after pairing. See docs\LATENCY-CAPTURE.md.
pause
