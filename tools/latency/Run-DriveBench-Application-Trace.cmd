@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-DriveBench-Application-Trace.ps1"
if errorlevel 1 (
    echo DriveBench recording could not start. Extract the complete ZIP and try again.
    pause
    exit /b 1
)
