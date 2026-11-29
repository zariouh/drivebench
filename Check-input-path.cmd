@echo off
setlocal
cd /d "%~dp0"
if not exist "DriveBench.App.exe" (
  echo Extract this ZIP into the existing DriveBench folder that contains DriveBench.App.exe first.
  pause
  exit /b 2
)
if not exist "%LOCALAPPDATA%\DriveBench" mkdir "%LOCALAPPDATA%\DriveBench"
if not exist "%LOCALAPPDATA%\DriveBench" (
  echo Could not create the diagnostic output folder.
  pause
  exit /b 3
)
echo Keep DriveBench and its ViGEm test host running. Close LFS for this first capture.
echo When ready, press any key. Then return to DriveBench, set steering +100%% and pedals zero,
echo and click its 5-second game test once while this probe records for 25 seconds.
pause
echo Starting the capture now. Return to DriveBench and run the test.
"%~dp0DriveBench.InputCheck.exe" > "%LOCALAPPDATA%\DriveBench\input-path-console.txt" 2>&1
set "DriveBenchInputCheckExit=%ERRORLEVEL%"
echo. >> "%LOCALAPPDATA%\DriveBench\input-path-console.txt"
echo Probe exit code: %DriveBenchInputCheckExit% >> "%LOCALAPPDATA%\DriveBench\input-path-console.txt"
type "%LOCALAPPDATA%\DriveBench\input-path-console.txt"
start "" notepad.exe "%LOCALAPPDATA%\DriveBench\input-path-console.txt"
echo Please send the SUMMARY section and any ERROR lines above.
pause
exit /b %DriveBenchInputCheckExit%
