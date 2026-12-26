@echo off
setlocal
rem Ask for administrator rights if this window does not have them yet.
set "SELF=%~f0"
fltmc >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath $env:SELF -Verb RunAs"
  exit /b
)
"%~dp0DdnsWindows.Service.exe" uninstall
pause
