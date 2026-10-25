@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Startup-PersonalRSS.ps1" -Action Start -OpenBrowser
if errorlevel 1 (
    echo.
    echo PersonalRSS could not start. See the message above.
    pause
    exit /b 1
)
