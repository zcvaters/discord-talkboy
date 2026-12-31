@echo off
setlocal
title Package Discord Talkboy Studio for Friend
set "APPDIR=%~dp0"
if "%APPDIR:~-1%"=="\" set "APPDIR=%APPDIR:~0,-1%"

powershell -NoProfile -ExecutionPolicy Bypass -File "%APPDIR%\scripts\Build-PortablePackage.ps1"
if errorlevel 1 (
    echo [!] Packaging failed.
    pause
    exit /b 1
)
echo.
echo Opening dist\ folder so you can drag-and-drop the ZIP straight to your friend...
explorer.exe /select,"%APPDIR%\dist\Discord-Talkboy-Studio-Windows-x64.zip"
endlocal
