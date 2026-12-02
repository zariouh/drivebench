@echo off
setlocal
rem Launch this from the extracted Windows bundle as your normal Windows user.
for /f "delims=" %%D in ('powershell.exe -NoProfile -Command "[Environment]::GetFolderPath('DesktopDirectory')"') do set "DB_DESKTOP=%%D"
if not defined DB_DESKTOP (
    echo Could not locate the Windows Desktop.
    pause
    exit /b 1
)
set "DRIVEBENCH_LATENCY_TRACE_DIR=%DB_DESKTOP%\DriveBench-latency-%RANDOM%-%RANDOM%"
set "DRIVEBENCH_ADMISSION_TRACE=1"
mkdir "%DRIVEBENCH_LATENCY_TRACE_DIR%" || exit /b 1
echo Windows application traces will be saved here:
echo "%DRIVEBENCH_LATENCY_TRACE_DIR%"
start "" "%~dp0DriveBench.Receiver.exe"
start "" "%~dp0DriveBench.Capture.exe"
echo Follow the capture window after pairing. See LATENCY-CAPTURE.md.
pause
