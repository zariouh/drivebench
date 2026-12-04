@echo off
setlocal
rem This launcher works in the tools folder of either build. It starts application traces only.
set "DRIVEBENCH_TOOL_DIR=%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$ErrorActionPreference='Stop'; $root=Split-Path ($env:DRIVEBENCH_TOOL_DIR.TrimEnd([char]92)) -Parent; $launcher=Join-Path $root 'DriveBench.exe'; if (!(Test-Path -LiteralPath $launcher)) { throw 'Extract the complete DriveBench ZIP and place this file in its tools folder.' }; $desktop=[Environment]::GetFolderPath('DesktopDirectory'); $env:DRIVEBENCH_LATENCY_TRACE_DIR=Join-Path $desktop ('DriveBench-application-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)); $env:DRIVEBENCH_ADMISSION_TRACE='1'; New-Item -ItemType Directory -Path $env:DRIVEBENCH_LATENCY_TRACE_DIR | Out-Null; Write-Host ('Save this folder after closing Receiver: ' + $env:DRIVEBENCH_LATENCY_TRACE_DIR); Start-Process -FilePath $launcher -WorkingDirectory $root"
if errorlevel 1 echo Could not start DriveBench with application timing.
pause
