@echo off
set "SCRIPTSDIR=%~dp0"
if "%SCRIPTSDIR:~-1%"=="\" set "SCRIPTSDIR=%SCRIPTSDIR:~0,-1%"
powershell -NoProfile -Command "Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%SCRIPTSDIR%\Install-VBCable.ps1\"'"
