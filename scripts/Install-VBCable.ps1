#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs official VB-Audio Virtual Cable silently so Discord Talkboy
    can route mic passthrough + voice FX + sound clips cleanly into Discord/CS2.
#>
$ErrorActionPreference = 'Continue'
$root  = Split-Path -Parent $PSScriptRoot
$setup = Join-Path $root 'drivers\vbcable\extracted\VBCABLE_Setup_x64.exe'
$log   = Join-Path $root 'vbcable_install.log'
Start-Transcript -Path $log -Force | Out-Null

if (-not (Test-Path $setup)) {
    Write-Host "[ERROR] VBCABLE_Setup_x64.exe not found at $setup" -ForegroundColor Red
    Write-Host ""
    Write-Host "Because third-party driver binaries are excluded from Git (.gitignore):" -ForegroundColor Yellow
    Write-Host "  1. Download free VB-CABLE Virtual Audio Device from https://vb-audio.com/Cable/" -ForegroundColor Cyan
    Write-Host "  2. Extract VBCABLE_Driver_Pack*.zip into: $root\drivers\vbcable\extracted\" -ForegroundColor Cyan
    Write-Host "  3. Re-run scripts\Install-VBCable.bat as Administrator." -ForegroundColor Cyan
    Stop-Transcript | Out-Null
    exit 1
}

Write-Host "Installing VB-Audio Virtual Cable (x64)..." -ForegroundColor Cyan
$p = Start-Process -FilePath $setup -ArgumentList '-i -h' -Wait -PassThru
Write-Host "VBCABLE_Setup_x64.exe exited with code: $($p.ExitCode)" -ForegroundColor Green
Start-Sleep -Seconds 3

Write-Host "Installed Audio Devices:" -ForegroundColor Yellow
Get-PnpDevice -Class AudioEndpoint -Status OK | Select-Object FriendlyName | Format-Table -AutoSize | Out-String
Stop-Transcript | Out-Null
