@echo off
setlocal
cd /d "%~dp0"
if not exist "DriveBench.App.exe" (
  echo Copy this diagnostic and its four DriveBench.Diagnose files into your existing DriveBench application folder first.
  pause
  exit /b 2
)
if not exist "Nefarius.ViGEm.Client.dll" (
  echo The original application folder is incomplete: Nefarius.ViGEm.Client.dll is missing.
  echo Extract the complete original Windows package before retrying.
  pause
  exit /b 2
)
if not exist "%LOCALAPPDATA%\DriveBench" mkdir "%LOCALAPPDATA%\DriveBench"
if not exist "%LOCALAPPDATA%\DriveBench" (
  echo Could not create the diagnostic output folder.
  pause
  exit /b 3
)
echo Checking the virtual controller. This may take up to 15 seconds.
"%~dp0DriveBench.Diagnose.exe" > "%LOCALAPPDATA%\DriveBench\diagnostic-console.txt" 2>&1
set "DriveBenchProbeExit=%ERRORLEVEL%"
echo. >> "%LOCALAPPDATA%\DriveBench\diagnostic-console.txt"
echo Probe exit code: %DriveBenchProbeExit% >> "%LOCALAPPDATA%\DriveBench\diagnostic-console.txt"
type "%LOCALAPPDATA%\DriveBench\diagnostic-console.txt"
echo.
echo Please send the last lines above, including any FAIL message and the exit code.
start "" notepad.exe "%LOCALAPPDATA%\DriveBench\diagnostic-console.txt"
pause
exit /b %DriveBenchProbeExit%
