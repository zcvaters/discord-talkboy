<#
.SYNOPSIS
    Builds a clean, privacy-sanitized, ready-to-share Windows x64 portable package:
    dist\Discord-Talkboy-Studio-Windows-x64.zip
    Used both locally (Package-For-Friend.bat) and in GitHub Actions (.github/workflows/build-release.yml).
    NEVER includes personal recorded voice clips (autoclips / *.wav), personal device GUIDs (settings.json),
    squad voiceprints (speakers.json), or multi-GB node_modules / ONNX caches.
#>
param(
    [switch]$ForceCompile
)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $root 'dist'
$stage   = Join-Path $distDir 'staging\Discord-Talkboy-Studio'
$zipPath = Join-Path $distDir 'Discord-Talkboy-Studio-Windows-x64.zip'

# 1. Ensure TalkboyEngine.exe is built (without interrupting a live running session unless -ForceCompile)
$exePath = Join-Path $root 'bin\TalkboyEngine.exe'
if ($ForceCompile -or -not (Test-Path $exePath)) {
    $isRunning = $null -ne (Get-Process -Name TalkboyEngine -ErrorAction SilentlyContinue)
    if ($isRunning) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1') -Run
    } else {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1')
    }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exePath)) {
        throw "TalkboyEngine.exe build failed!"
    }
}

# 2. Ensure VB-Cable driver files exist for batteries-included ZIP (downloads in GitHub Actions CI where drivers/ is gitignored)
$vbDir = Join-Path $root 'drivers\vbcable\extracted'
if (-not (Test-Path (Join-Path $vbDir 'VBCABLE_Setup_x64.exe'))) {
    Write-Host "Fetching official VB-Audio Virtual Cable driver pack for portable bundle..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $vbDir -Force | Out-Null
    $tmpVbZip = Join-Path $root 'drivers\vbcable\vbcable_ci.zip'
    & curl.exe -fL --retry 3 -o $tmpVbZip 'https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip'
    if ($LASTEXITCODE -eq 0 -and (Test-Path $tmpVbZip)) {
        Expand-Archive -LiteralPath $tmpVbZip -DestinationPath $vbDir -Force
        Remove-Item $tmpVbZip -Force -ErrorAction SilentlyContinue
    }
}

# 3. Clean & create staging directory
if (Test-Path (Join-Path $distDir 'staging')) {
    Remove-Item (Join-Path $distDir 'staging') -Recurse -Force
}
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# 4. Copy root launcher, version, repair & build scripts
foreach ($f in @('VERSION', '1-Click-First-Time-Setup.bat', 'Launch-Talkboy.bat', 'Fix-Discord-In.bat', 'build.ps1', 'README.md', '.gitignore')) {
    $srcFile = Join-Path $root $f
    if (Test-Path $srcFile) { Copy-Item -LiteralPath $srcFile -Destination (Join-Path $stage $f) -Force }
}

# 5. Copy bin/ (only TalkboyEngine.exe + managed NAudio DLLs, zero .log or .pdb)
$stageBin = Join-Path $stage 'bin'
New-Item -ItemType Directory -Path $stageBin -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'bin\TalkboyEngine.exe') -Destination $stageBin -Force
Copy-Item -Path (Join-Path $root 'bin\*.dll') -Destination $stageBin -Force

# 6. Copy lib/ & src/
Copy-Item -LiteralPath (Join-Path $root 'lib') -Destination (Join-Path $stage 'lib') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $root 'src') -Destination (Join-Path $stage 'src') -Recurse -Force

# 7. Copy clean config template ONLY (exclude personal settings.json, speakers.json, triggers.json!)
$stageCfg = Join-Path $stage 'config'
New-Item -ItemType Directory -Path $stageCfg -Force | Out-Null
if (Test-Path (Join-Path $root 'config\settings.example.json')) {
    Copy-Item -LiteralPath (Join-Path $root 'config\settings.example.json') -Destination $stageCfg -Force
}

# 8. Copy clean SFX .mp3 files ONLY (exclude personal autoclips/ and personal recorded .wav clips!)
$stageSounds = Join-Path $stage 'assets\sounds'
New-Item -ItemType Directory -Path $stageSounds -Force | Out-Null
$srcSounds = Join-Path $root 'assets\sounds'
if (Test-Path $srcSounds) {
    Get-ChildItem -LiteralPath $srcSounds -Filter '*.mp3' -File -ErrorAction SilentlyContinue | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $stageSounds -Force
    }
}

# 9. Copy VB-Cable extracted driver files (skip duplicate outer vbcable.zip to keep archive < 3 MB!)
if (Test-Path $vbDir) {
    $stageVb = Join-Path $stage 'drivers\vbcable\extracted'
    New-Item -ItemType Directory -Path $stageVb -Force | Out-Null
    Copy-Item -Path (Join-Path $vbDir '*') -Destination $stageVb -Recurse -Force
}

# 10. Copy scripts/ & scripts/ai-voice/ source files ONLY (exclude multi-GB node_modules/ & models/!)
$stageScripts = Join-Path $stage 'scripts'
$stageAiVoice = Join-Path $stage 'scripts\ai-voice'
New-Item -ItemType Directory -Path $stageAiVoice -Force | Out-Null

Get-ChildItem -LiteralPath (Join-Path $root 'scripts') -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $stageScripts -Force
}
foreach ($af in @('package.json', 'package-lock.json', 'ai-daemon.mjs', 'stt-worker.mjs', 'speak.mjs', 'ai-writer.mjs')) {
    $p = Join-Path $root "scripts\ai-voice\$af"
    if (Test-Path $p) { Copy-Item -LiteralPath $p -Destination $stageAiVoice -Force }
}

# 11. Compress portable ZIP + SHA-256 hash
if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Compress-Archive -Path $stage -DestinationPath $zipPath -CompressionLevel Optimal -Force
Remove-Item (Join-Path $distDir 'staging') -Recurse -Force

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$zipPath.sha256" -Value "$hash  Discord-Talkboy-Studio-Windows-x64.zip" -Encoding Ascii

$mb = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)
Write-Host ""
Write-Host "Built sanitized portable release: $zipPath ($mb MB)" -ForegroundColor Green
Write-Host "SHA256: $hash" -ForegroundColor Gray
