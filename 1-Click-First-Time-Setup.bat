@echo off
setlocal
title Discord Talkboy Studio - 1-Click First-Time Setup
set "APPDIR=%~dp0"
if "%APPDIR:~-1%"=="\" set "APPDIR=%APPDIR:~0,-1%"

echo ============================================================================
echo   DISCORD TALKBOY STUDIO // 1-CLICK FIRST-TIME SETUP
echo   100%% Free Local 6x Neural AI + VB-Cable + CS2 Live Chat Bridge (0%% GPU)
echo ============================================================================
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%APPDIR%\scripts\FirstTimeSetup.ps1"
if errorlevel 1 (
    echo.
    echo [!] Setup encountered an issue above. Press any key to close...
    pause >NUL
    exit /b 1
)
endlocal
