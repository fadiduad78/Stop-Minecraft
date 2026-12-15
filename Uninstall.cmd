@echo off
setlocal
set "GUARDIAN_EXE=%~dp0MinecraftGuardian.Service.exe"
set "GUARDIAN_MODE=--uninstall"
if not exist "%GUARDIAN_EXE%" (
  echo Extract all files from the Windows release before running this uninstaller.
  pause
  exit /b 1
)
set "GUARDIAN_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "GUARDIAN_PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
"%GUARDIAN_PS%" -NoLogo -NoProfile -Command "try { if (-not [Environment]::Is64BitOperatingSystem) { throw 'Windows x64 is required.' }; if ((Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction Stop).Release -lt 528040) { throw '.NET Framework 4.8 or later is required.' }; exit (Start-Process -FilePath $env:GUARDIAN_EXE -ArgumentList $env:GUARDIAN_MODE -Verb RunAs -Wait -PassThru -ErrorAction Stop).ExitCode } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }"
set "GUARDIAN_EXIT=%ERRORLEVEL%"
if not "%GUARDIAN_EXIT%"=="0" pause
exit /b %GUARDIAN_EXIT%
