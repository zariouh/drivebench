@echo off
setlocal EnableExtensions
set "DRIVEBENCH_TOOL_DIR=%~dp0"
echo.
echo  B   Dedicated feedback on dedicated IPC
echo  A   Asynchronous feedback comparison on dedicated IPC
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
if /i "%~1"=="TH" set "DRIVEBENCH_HOST_TIERING=off"
if /i "%~1"=="TR" goto receiver_off
if /i "%~1"=="TB" (
    set "DRIVEBENCH_HOST_TIERING=off"
    goto receiver_off
)
if "%~1"=="" goto start
if /i "%~1"=="T0" goto start
if /i "%~1"=="TH" goto start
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
