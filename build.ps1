<#
.SYNOPSIS
    Builds Discord Talkboy Studio (src/engine/*.cs -> bin/TalkboyEngine.exe).
.PARAMETER Run
    If specified, launches TalkboyEngine.exe hidden in the background after building.
#>
param(
    [switch]$Run
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw ".NET Framework 4.x csc.exe not found at $csc"
}

$sources = Get-ChildItem -Path "$root\src\engine\*.cs" | Sort-Object Name | ForEach-Object { $_.FullName }
if (-not $sources -or $sources.Count -eq 0) {
    throw "No C# source files found under $root\src\engine\"
}

New-Item -ItemType Directory -Path "$root\bin" -Force | Out-Null
Add-Type -AssemblyName System.Speech
$speechDll = [System.Speech.Synthesis.SpeechSynthesizer].Assembly.Location

Write-Host "Compiling $($sources.Count) C# modules in src/engine/..." -ForegroundColor Cyan
$cscArgs = @(
    '/nologo', '/optimize+', '/platform:x64', '/target:exe',
    "/out:$root\bin\TalkboyEngine.new.exe",
    '/r:netstandard.dll',
    "/r:$root\lib\NAudio.Core.dll",
    "/r:$root\lib\NAudio.Wasapi.dll",
    "/r:$root\lib\NAudio.WinMM.dll",
    "/r:$speechDll",
    '/r:System.Web.Extensions.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll'
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed (exit code $LASTEXITCODE)"
}

$running = Get-Process -Name TalkboyEngine -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running TalkboyEngine..." -ForegroundColor Yellow
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 400
}

Copy-Item -Path "$root\lib\*.dll" -Destination "$root\bin\" -Force
Move-Item -Path "$root\bin\TalkboyEngine.new.exe" -Destination "$root\bin\TalkboyEngine.exe" -Force
Write-Host "Build succeeded: $root\bin\TalkboyEngine.exe" -ForegroundColor Green

if ($Run) {
    $si = New-CimInstance -ClassName Win32_ProcessStartup -Namespace root/cimv2 -Property @{ ShowWindow = [uint16]0 } -ClientOnly
    $res = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
        CommandLine = "`"$root\bin\TalkboyEngine.exe`""
        CurrentDirectory = $root
        ProcessStartupInformation = $si
    }
    if ($res.ReturnValue -ne 0) { throw "Failed to launch TalkboyEngine.exe (WMI code $($res.ReturnValue))" }
    Write-Host "Started TalkboyEngine.exe (PID $($res.ProcessId))" -ForegroundColor Green
}
