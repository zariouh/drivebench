@echo off
setlocal EnableExtensions
set "DRIVEBENCH_TOOL_DIR=%~dp0"
echo.
echo  B   Dedicated feedback, Receiver tiering off [physical-test candidate]
echo  A   Asynchronous feedback, default tiering [comparison]
echo  Both profiles use dedicated IPC and default Host tiering.
echo.
echo Keep the same Android 0.3.60-minimal app.
choice /c BA /n /m "Select feedback mode (B/A): "
set "DRIVEBENCH_CHOICE=%errorlevel%"
if not "%DRIVEBENCH_CHOICE%"=="1" if not "%DRIVEBENCH_CHOICE%"=="2" goto failed
if "%DRIVEBENCH_CHOICE%"=="2" (set "DRIVEBENCH_FEEDBACK_MODE=async") else (set "DRIVEBENCH_FEEDBACK_MODE=dedicated")
set "DRIVEBENCH_IPC_MODE=both"
set "DRIVEBENCH_HOST_TIERING=default"
set "DOTNET_TieredCompilation="
set "COMPlus_TieredCompilation="
set "DRIVEBENCH_RECEIVER_TIERING=default"
set "DRIVEBENCH_TIERING_PROFILE=%~1"
if "%DRIVEBENCH_TIERING_PROFILE%"=="" (
    if "%DRIVEBENCH_CHOICE%"=="1" (set "DRIVEBENCH_TIERING_PROFILE=TR") else (set "DRIVEBENCH_TIERING_PROFILE=T0")
)
if /i "%DRIVEBENCH_TIERING_PROFILE%"=="TH" set "DRIVEBENCH_HOST_TIERING=off"
if /i "%DRIVEBENCH_TIERING_PROFILE%"=="TR" goto receiver_off
if /i "%DRIVEBENCH_TIERING_PROFILE%"=="TB" (
    set "DRIVEBENCH_HOST_TIERING=off"
    goto receiver_off
)
if /i "%DRIVEBENCH_TIERING_PROFILE%"=="T0" goto start
if /i "%DRIVEBENCH_TIERING_PROFILE%"=="TH" goto start
goto failed

:receiver_off
set "DOTNET_TieredCompilation=0"
set "DRIVEBENCH_RECEIVER_TIERING=off"

:start
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%DRIVEBENCH_TOOL_DIR%Start-DriveBench-Application-Trace.ps1"
if errorlevel 1 goto failed
pause
exit /b 0

:failed
echo DriveBench recording could not start. Extract the ZIP before opening this launcher.
pause
exit /b 1
