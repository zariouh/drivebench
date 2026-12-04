@echo off
setlocal
rem The inherited mode lasts only for this launch and its child Host.
set "DRIVEBENCH_TOOL_DIR=%~dp0"
echo.
echo   A  Existing asynchronous IPC [comparison]
echo   R  Dedicated Host reader
echo   W  Dedicated Receiver writer
echo   B  Dedicated reader and writer [recommended]
echo.
choice /c ARWB /n /m "Select IPC mode (A/R/W/B): "
set "DRIVEBENCH_CHOICE=%errorlevel%"
set "DRIVEBENCH_IPC_MODE="
if "%DRIVEBENCH_CHOICE%"=="4" set "DRIVEBENCH_IPC_MODE=both"
if "%DRIVEBENCH_CHOICE%"=="3" set "DRIVEBENCH_IPC_MODE=writer"
if "%DRIVEBENCH_CHOICE%"=="2" set "DRIVEBENCH_IPC_MODE=reader"
if "%DRIVEBENCH_CHOICE%"=="1" set "DRIVEBENCH_IPC_MODE=async"
if not defined DRIVEBENCH_IPC_MODE goto :choice_failed
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$ErrorActionPreference='Stop'; $root=Split-Path ($env:DRIVEBENCH_TOOL_DIR.TrimEnd([char]92)) -Parent; $launcher=Join-Path $root 'DriveBench.exe'; if (!(Test-Path -LiteralPath $launcher)) { throw 'Extract the complete DriveBench ZIP and place this file in its tools folder.' }; $desktop=[Environment]::GetFolderPath('DesktopDirectory'); $hostVersion=(Get-Item -LiteralPath (Join-Path $root 'app/DriveBench.Host.dll')).VersionInfo.ProductVersion; $profile=if ($hostVersion -like '*-optimized-loop+*') {'optimized-loop'} else {'standard-loop'}; $env:DRIVEBENCH_LATENCY_TRACE_DIR=Join-Path $desktop ('DriveBench-application-phase3-' + $profile + '-' + $env:DRIVEBENCH_IPC_MODE + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)); $env:DRIVEBENCH_ADMISSION_TRACE='1'; New-Item -ItemType Directory -Path $env:DRIVEBENCH_LATENCY_TRACE_DIR | Out-Null; Write-Host ('Save this folder after closing Receiver: ' + $env:DRIVEBENCH_LATENCY_TRACE_DIR); Start-Process -FilePath $launcher -WorkingDirectory $root"
if errorlevel 1 echo Could not start DriveBench with application timing.
pause

exit /b
:choice_failed
echo No IPC mode selected.
exit /b 1
