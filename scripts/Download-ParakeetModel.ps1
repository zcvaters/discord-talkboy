<#
.SYNOPSIS
    Downloads the free local CPU ONNX models for Discord Talkboy Studio:
      1. NVIDIA Parakeet TDT-CTC 110M Turbo (int8) — <100ms real-time STT + word timestamps (auto-upgrades if Parakeet 0.6B v2 is present)
      2. WeSpeaker CAM++ VoxCeleb LM — ~15ms neural speaker fingerprinting & homie clustering
      3. CED-Tiny AudioSet (int8) — ~14ms neural laugh / scream / sigh / cough event tagging
      4. GTCRN 16kHz Denoiser & DPDFNet2 48kHz HR Studio Vocal Isolator
      5. PyAnnote Segmentation 3.0 — neural speaker diarization & overlap isolation
#>
$ErrorActionPreference = 'Stop'
$root      = Split-Path -Parent $PSScriptRoot
$modelsDir = Join-Path $root 'scripts\ai-voice\models'
New-Item -ItemType Directory -Path $modelsDir -Force | Out-Null

# 1. NVIDIA Parakeet TDT-CTC 110M Turbo (int8) — <100ms real-time gaming dictation, 315 MB RAM, full punctuation + timestamps!
$parakeetDir = Join-Path $modelsDir 'sherpa-onnx-nemo-parakeet_tdt_ctc_110m-en-36000-int8'
$parakeetOnnx = Join-Path $parakeetDir 'model.int8.onnx'
$parakeetValid = (Test-Path $parakeetOnnx) -and ((Get-Item $parakeetOnnx).Length -ge 125MB) -and (Test-Path (Join-Path $parakeetDir 'tokens.txt'))
if (-not $parakeetValid) {
    if (Test-Path $parakeetDir) { Remove-Item -LiteralPath $parakeetDir -Recurse -Force -ErrorAction SilentlyContinue }
    $tarPath = Join-Path $modelsDir 'parakeet-110m-turbo-int8.tar.bz2'
    $url     = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet_tdt_ctc_110m-en-36000-int8.tar.bz2'
    Write-Host "Downloading NVIDIA Parakeet TDT-CTC 110M Turbo (int8, ~99 MB, <100ms dictation)..." -ForegroundColor Cyan
    & curl.exe -fL --retry 3 -o $tarPath $url
    if ($LASTEXITCODE -ne 0) { throw "Parakeet Turbo download failed ($LASTEXITCODE)" }
    & tar.exe -xjf $tarPath -C $modelsDir
    if ($LASTEXITCODE -ne 0) { throw "Parakeet Turbo extraction failed ($LASTEXITCODE)" }
    Remove-Item $tarPath -Force -ErrorAction SilentlyContinue
} else {
    Write-Host "Parakeet 110M Turbo (int8) already installed." -ForegroundColor Green
}

# 2. WeSpeaker English VoxCeleb CAM++ Large-Margin Speaker Embedding ONNX (~28 MB)
$spkModel = Join-Path $modelsDir 'wespeaker_en_voxceleb_CAM++_LM.onnx'
if (-not (Test-Path $spkModel)) {
    $spkUrl = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/wespeaker_en_voxceleb_CAM%2B%2B_LM.onnx'
    Write-Host "Downloading WeSpeaker CAM++ LM Speaker Embedding ONNX (~28 MB)..." -ForegroundColor Cyan
    & curl.exe -fL --retry 3 -o $spkModel $spkUrl
    if ($LASTEXITCODE -ne 0) { throw "WeSpeaker download failed ($LASTEXITCODE)" }
} else {
    Write-Host "WeSpeaker CAM++ LM Speaker Embedding already installed." -ForegroundColor Green
}

# 3. CED-Tiny AudioSet 527-Class Neural Audio Event Tagger (~27 MB)
$cedDir = Join-Path $modelsDir 'sherpa-onnx-ced-tiny-audio-tagging-2024-04-19'
if (-not (Test-Path (Join-Path $cedDir 'model.int8.onnx'))) {
    $cedTar = Join-Path $modelsDir 'ced-tiny-audio-tagging.tar.bz2'
    $cedUrl = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/audio-tagging-models/sherpa-onnx-ced-tiny-audio-tagging-2024-04-19.tar.bz2'
    Write-Host "Downloading CED-Tiny Neural Audio Event Tagger (~27 MB)..." -ForegroundColor Cyan
    & curl.exe -fL --retry 3 -o $cedTar $cedUrl
    if ($LASTEXITCODE -ne 0) { throw "CED-Tiny download failed ($LASTEXITCODE)" }
    & tar.exe -xjf $cedTar -C $modelsDir
    if ($LASTEXITCODE -ne 0) { throw "CED-Tiny extraction failed ($LASTEXITCODE)" }
    Remove-Item $cedTar -Force -ErrorAction SilentlyContinue
} else {
    Write-Host "CED-Tiny Neural Audio Tagger already installed." -ForegroundColor Green
}

# 4. GTCRN 16kHz Neural Denoiser (0.51 MB) & DPDFNet2 48kHz Studio Vocal Isolator (10.1 MB)
$gtcrnModel = Join-Path $modelsDir 'gtcrn_simple.onnx'
if (-not (Test-Path $gtcrnModel)) {
    Write-Host "Downloading GTCRN Neural Speech Denoiser (~0.5 MB)..." -ForegroundColor Cyan
    & curl.exe -fL --retry 3 -o $gtcrnModel 'https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx'
    if ($LASTEXITCODE -ne 0) { throw "GTCRN download failed ($LASTEXITCODE)" }
}
$dpdf48Model = Join-Path $modelsDir 'dpdfnet2_48khz_hr.onnx'
if (-not (Test-Path $dpdf48Model)) {
    Write-Host "Downloading DPDFNet2 48kHz HR Neural Studio Vocal Isolator (~10 MB)..." -ForegroundColor Cyan
    & curl.exe -fL --retry 3 -o $dpdf48Model 'https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/dpdfnet2_48khz_hr.onnx'
    if ($LASTEXITCODE -ne 0) { throw "DPDFNet2 download failed ($LASTEXITCODE)" }
}

# 5. PyAnnote Segmentation 3.0 Neural Speaker Diarizer (~6 MB) — isolates clean single-speaker windows & flags cross-talk
$pyannoteDir  = Join-Path $modelsDir 'sherpa-onnx-pyannote-segmentation-3-0'
$pyannoteOnnx = Join-Path $pyannoteDir 'model.onnx'
if (-not (Test-Path $pyannoteOnnx)) {
    $pyTar = Join-Path $modelsDir 'pyannote-segmentation-3-0.tar.bz2'
    $pyUrl = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-segmentation-models/sherpa-onnx-pyannote-segmentation-3-0.tar.bz2'
    Write-Host "Downloading PyAnnote Segmentation 3.0 Neural Diarizer (~6 MB)..." -ForegroundColor Cyan
    & curl.exe -fL --retry 3 -o $pyTar $pyUrl
    if ($LASTEXITCODE -ne 0) { throw "PyAnnote 3.0 download failed ($LASTEXITCODE)" }
    & tar.exe -xjf $pyTar -C $modelsDir
    if ($LASTEXITCODE -ne 0) { throw "PyAnnote 3.0 extraction failed ($LASTEXITCODE)" }
    Remove-Item $pyTar -Force -ErrorAction SilentlyContinue
} else {
    Write-Host "PyAnnote Segmentation 3.0 already installed." -ForegroundColor Green
}

Write-Host "All local ONNX audio models ready in $modelsDir" -ForegroundColor Green
