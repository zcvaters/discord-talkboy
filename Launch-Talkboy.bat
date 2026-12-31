@echo off
setlocal
title Discord Talkboy Studio Launcher
set "APPDIR=%~dp0"
if "%APPDIR:~-1%"=="\" set "APPDIR=%APPDIR:~0,-1%"

REM 0. Unblock extracted ZIP files if downloaded from Discord/web and check first-time AI setup
if not exist "%APPDIR%\scripts\ai-voice\node_modules\sherpa-onnx-node" (
    echo [!] First-time setup has not been run yet. Launching 1-Click-First-Time-Setup.bat...
    call "%APPDIR%\1-Click-First-Time-Setup.bat"
    exit /b %ERRORLEVEL%
)
powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command "if (Get-Item -LiteralPath '%APPDIR%\bin\TalkboyEngine.exe' -Stream Zone.Identifier -ErrorAction SilentlyContinue) { Get-ChildItem -LiteralPath '%APPDIR%' -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue }"

REM 1. Start TalkboyEngine.exe hidden if not already running
tasklist /FI "IMAGENAME eq TalkboyEngine.exe" 2>NUL | find /I "TalkboyEngine.exe" >NUL
if errorlevel 1 (
    start "" /B /D "%APPDIR%" "%APPDIR%\bin\TalkboyEngine.exe"
    timeout /t 1 /nobreak >NUL
)

REM 2. Resolve Node.js dynamically and start local AI daemon (port 42070) if offline
set "NODEEXE="
for /f "delims=" %%I in ('where node 2^>NUL') do if not defined NODEEXE set "NODEEXE=%%I"
if not defined NODEEXE if exist "C:\Program Files\nodejs\node.exe" set "NODEEXE=C:\Program Files\nodejs\node.exe"
if not defined NODEEXE if exist "%LOCALAPPDATA%\Programs\nodejs\node.exe" set "NODEEXE=%LOCALAPPDATA%\Programs\nodejs\node.exe"

if defined NODEEXE (
    powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command "try { Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:42070/status' -TimeoutSec 1 | Out-Null } catch { $si = New-CimInstance -ClassName Win32_ProcessStartup -Namespace root/cimv2 -Property @{ ShowWindow = [uint16]0 } -ClientOnly; Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = ('\"' + $env:NODEEXE + '\" --expose-gc --max-old-space-size=384 \"' + $env:APPDIR + '\scripts\ai-voice\ai-daemon.mjs\"'); CurrentDirectory = ($env:APPDIR + '\scripts\ai-voice'); ProcessStartupInformation = $si } | Out-Null }"
)

REM 3. Open Studio UI in Edge app window (fall back to x64 Edge or default browser)
set "EDGEEXE="
if exist "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" set "EDGEEXE=C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
if not defined EDGEEXE if exist "C:\Program Files\Microsoft\Edge\Application\msedge.exe" set "EDGEEXE=C:\Program Files\Microsoft\Edge\Application\msedge.exe"

if defined EDGEEXE (
    start "" "%EDGEEXE%" --app=http://127.0.0.1:42069 --window-size=1180,880
) else (
    start "" "http://127.0.0.1:42069"
)
endlocal
