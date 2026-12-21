@echo off
setlocal
cd /d "%~dp0"
if not exist "Imba-Context.exe" goto failed
if not exist "HallE.Windows.Tests.exe" goto failed
set "report=%TEMP%\Imba-Pilot-%RANDOM%-%RANDOM%"
mkdir "%report%" || goto failed
echo Running local checks with synthetic data. No microphone or sign-in needed.
"HallE.Windows.Tests.exe" > "%report%\services.txt" 2>&1
if errorlevel 1 goto failed
start "" /wait "Imba-Context.exe" --smoke-test "%report%\startup.json"
if errorlevel 1 goto failed
if not exist "%report%\startup.png" goto failed
findstr /r /c:"success.*true" "%report%\startup.json" >nul || goto failed
echo PASS - Service checks and app startup completed.
echo Local results in "%report%"
pause
exit /b 0
:failed
echo FAILED - Check that you extracted the entire ZIP to a new folder.
echo Keep Windows protections enabled. Report the step that failed.
if defined report echo Local results in "%report%"
pause
exit /b 1
