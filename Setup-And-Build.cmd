@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup-And-Build.ps1"
if not "%ERRORLEVEL%"=="0" (
  echo.
  echo Setup or build failed. Read the error above.
  pause
  exit /b %ERRORLEVEL%
)
pause
