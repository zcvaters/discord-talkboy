@echo off
setlocal
title Talkboy Studio - 1-Click Fix "Discord In", Mixer & Local AI
set "SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$raw = [System.IO.File]::ReadAllText($env:SELF, [System.Text.Encoding]::UTF8); $idx = $raw.LastIndexOf('# === ' + 'PS_START ==='); Invoke-Expression $raw.Substring($idx)"
echo.
pause
exit /b 0
# === PS_START ===
$ErrorActionPreference = 'Continue'

Write-Host "============================================================================" -ForegroundColor Cyan
Write-Host "  DISCORD TALKBOY STUDIO // 1-CLICK MIXER, 'DISCORD IN' & LOCAL AI FIXER" -ForegroundColor Cyan
Write-Host "============================================================================" -ForegroundColor Cyan
Write-Host ""

# ---------------------------------------------------------------------------
# 1. Locate Talkboy installation folder (works even if run right from Downloads!)
# ---------------------------------------------------------------------------
function Find-TalkboyRoot {
    $here = Split-Path -Parent $env:SELF
    if ($here -and (Test-Path (Join-Path $here 'bin\TalkboyEngine.exe'))) { return $here }

    $running = Get-Process -Name TalkboyEngine -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($running) {
        try {
            $exe = $running.MainModule.FileName
            $binDir = Split-Path -Parent $exe
            if ((Split-Path -Leaf $binDir) -ieq 'bin') { return (Split-Path -Parent $binDir) }
            return $binDir
        } catch {}
    }

    $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Discord Talkboy Studio.lnk'
    if (Test-Path $lnk) {
        try {
            $wsh = New-Object -ComObject WScript.Shell
            $sc = $wsh.CreateShortcut($lnk)
            if ($sc.WorkingDirectory -and (Test-Path (Join-Path $sc.WorkingDirectory 'bin\TalkboyEngine.exe'))) {
                return $sc.WorkingDirectory
            }
        } catch {}
    }

    $common = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @(
        (Join-Path $env:USERPROFILE 'Downloads\Discord-Talkboy-Studio-Windows-x64\Discord-Talkboy-Studio'),
        (Join-Path $env:USERPROFILE 'Downloads\Discord-Talkboy-Studio'),
        (Join-Path $env:USERPROFILE 'Desktop\Discord-Talkboy-Studio'),
        (Join-Path $env:USERPROFILE 'Projects\discord-talkboy')
    )) { $common.Add($p) }

    foreach ($base in @((Join-Path $env:USERPROFILE 'Downloads'), ([Environment]::GetFolderPath('Desktop')))) {
        Get-ChildItem -LiteralPath $base -Directory -Filter '*Talkboy*' -ErrorAction SilentlyContinue | ForEach-Object {
            $common.Add($_.FullName)
            $common.Add((Join-Path $_.FullName 'Discord-Talkboy-Studio'))
        }
    }

    foreach ($c in $common) {
        if ($c -and (Test-Path (Join-Path $c 'bin\TalkboyEngine.exe'))) { return $c }
    }
    return $null
}

$tbRoot = Find-TalkboyRoot
if ($tbRoot) {
    Write-Host "[1/6] Found Talkboy Studio at: $tbRoot" -ForegroundColor Green
    Get-ChildItem -LiteralPath $tbRoot -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
} else {
    Write-Host "[1/6] Could not auto-find Talkboy folder (running Windows Mixer/Audio repair)..." -ForegroundColor Yellow
}

if ($tbRoot -and -not (Get-Process -Name TalkboyEngine -ErrorAction SilentlyContinue)) {
    Write-Host "      Starting TalkboyEngine.exe..." -ForegroundColor Yellow
    Start-Process -FilePath (Join-Path $tbRoot 'bin\TalkboyEngine.exe') -WorkingDirectory $tbRoot -WindowStyle Hidden
    Start-Sleep -Milliseconds 1400
}

# ---------------------------------------------------------------------------
# 2. Repair Local AI Daemon ("Loading Local AI" / "Whisper Offline" OOM & Model Fix!)
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[2/6] Repairing Local AI Engine (Parakeet TDT / Whisper / Kokoro)..." -ForegroundColor Cyan

function Resolve-NodeExe {
    $cands = @(
        'C:\Program Files\nodejs\node.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\nodejs\node.exe'),
        'C:\Program Files (x86)\nodejs\node.exe'
    )
    foreach ($c in $cands) { if (Test-Path $c) { return $c } }
    $cmd = Get-Command node -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

if ($tbRoot) {
    # Check Microsoft Visual C++ 2015-2022 x64 Runtime (required by sherpa-onnx-node / onnxruntime.dll!)
    $vcDll1 = Join-Path $env:SystemRoot 'System32\vcruntime140.dll'
    $vcDll2 = Join-Path $env:SystemRoot 'System32\vcruntime140_1.dll'
    $msvcp  = Join-Path $env:SystemRoot 'System32\msvcp140.dll'
    if (-not ((Test-Path $vcDll1) -and (Test-Path $vcDll2) -and (Test-Path $msvcp))) {
        Write-Host "  [!] Missing Microsoft Visual C++ 2015-2022 x64 Runtime (needed by ONNX AI) -- installing via winget..." -ForegroundColor Yellow
        $wg = Get-Command winget -ErrorAction SilentlyContinue
        if ($wg) {
            & winget install --id Microsoft.VCRedist.2015+.x64 -e --accept-package-agreements --accept-source-agreements
        }
    }

    # Hot-patch 384MB V8 heap OOM cap & 15s cold-disk timeout in existing v1.0.0 / v1.0.1 files!
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $launchBat = Join-Path $tbRoot 'Launch-Talkboy.bat'
    if (Test-Path $launchBat) {
        $lbTxt = [System.IO.File]::ReadAllText($launchBat, [System.Text.Encoding]::UTF8)
        if ($lbTxt -match 'max-old-space-size=384|Win32_Process') {
            $lbTxt = $lbTxt -replace '--max-old-space-size=384', '--max-old-space-size=1536'
            $lbTxt = [regex]::Replace($lbTxt, '\$si = New-CimInstance[^\r\n]+', 'Start-Process -FilePath $env:NODEEXE -ArgumentList @(''--expose-gc'',''--max-old-space-size=1536'',($env:APPDIR + ''\scripts\ai-voice\ai-daemon.mjs'')) -WorkingDirectory ($env:APPDIR + ''\scripts\ai-voice'') -WindowStyle Hidden }"')
            [System.IO.File]::WriteAllText($launchBat, $lbTxt, $utf8NoBom)
            Write-Host "  [PATCHED] Fixed Launch-Talkboy.bat AI launcher & raised memory limit (384 MB -> 1536 MB)!" -ForegroundColor Green
        }
    }
    $vbsFile = Join-Path $tbRoot 'scripts\Start-TalkboyEngine-Hidden.vbs'
    if (Test-Path $vbsFile) {
        $vbTxt = [System.IO.File]::ReadAllText($vbsFile, [System.Text.Encoding]::UTF8)
        if ($vbTxt -match 'max-old-space-size=384') {
            $vbTxt = $vbTxt -replace '--max-old-space-size=384', '--max-old-space-size=1536'
            [System.IO.File]::WriteAllText($vbsFile, $vbTxt, $utf8NoBom)
        }
    }
    $daemonMjs = Join-Path $tbRoot 'scripts\ai-voice\ai-daemon.mjs'
    if (Test-Path $daemonMjs) {
        $dmTxt = [System.IO.File]::ReadAllText($daemonMjs, [System.Text.Encoding]::UTF8)
        $origDm = $dmTxt
        $dmTxt = $dmTxt -replace '--max-old-space-size=256', '--max-old-space-size=1024'
        $dmTxt = $dmTxt -replace '\},\s*15000\);', '}, 60000);'
        # Stop eager first-boot Kokoro 170MB HuggingFace download from colliding with STT warmup!
        $dmTxt = $dmTxt -replace 'if\s*\(os\.freemem\(\)\s*>\s*3\.2\s*\*\s*1024\s*\*\s*1024\s*\*\s*1024\)\s*\{\s*ensureKokoro\(\);\s*ensureMiniLm\(\);\s*\}', 'setTimeout(() => { try { ensureMiniLm(); } catch {} }, 3500);'
        if ($dmTxt -ne $origDm) {
            [System.IO.File]::WriteAllText($daemonMjs, $dmTxt, $utf8NoBom)
            Write-Host "  [PATCHED] Upgraded ai-daemon.mjs (60s Windows Defender scan grace + zero OOM boot!)" -ForegroundColor Green
        }
    }

    $nodeExe = Resolve-NodeExe
    if (-not $nodeExe) {
        Write-Host "  [!] Node.js not found -- installing Node.js LTS via winget..." -ForegroundColor Yellow
        $wg = Get-Command winget -ErrorAction SilentlyContinue
        if ($wg) {
            & winget install --id OpenJS.NodeJS.LTS -e --accept-package-agreements --accept-source-agreements
            $nodeExe = Resolve-NodeExe
        }
    }

    if ($nodeExe) {
        $aiDir = Join-Path $tbRoot 'scripts\ai-voice'
        $nodeDir = Split-Path -Parent $nodeExe
        if ($env:Path -notlike "*$nodeDir*") { $env:Path = "$nodeDir;$env:Path" }

        # Ensure npm packages exist
        if (-not (Test-Path (Join-Path $aiDir 'node_modules\sherpa-onnx-node'))) {
            Write-Host "  [!] Installing missing AI Node packages (npm install)..." -ForegroundColor Yellow
            $npmCmd = Join-Path $nodeDir 'npm.cmd'
            if (-not (Test-Path $npmCmd)) { $npmCmd = 'npm.cmd' }
            Push-Location $aiDir
            try { & $npmCmd install --no-audit --no-fund } finally { Pop-Location }
        }

        # Ensure Parakeet TDT ONNX model files exist (if First-Time Setup didn't finish Step 5!)
        $parakeetEnc = Join-Path $aiDir 'models\sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8\encoder.int8.onnx'
        $dlScript    = Join-Path $tbRoot 'scripts\Download-ParakeetModel.ps1'
        if (-not (Test-Path $parakeetEnc) -and (Test-Path $dlScript)) {
            Write-Host "  [!] Local Parakeet TDT STT model missing -- downloading now (~500 MB one-time)..." -ForegroundColor Yellow
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $dlScript
        }

        # Check if port 42070 AI daemon is healthy (`whisper === 'ready'`); if offline or stuck, restart cleanly!
        $aiHealthy = $false
        try {
            $aiSt = Invoke-RestMethod -Uri 'http://127.0.0.1:42070/status' -TimeoutSec 2
            if ($aiSt.ok -and $aiSt.whisper -eq 'ready') {
                $aiHealthy = $true
                Write-Host "  [OK] Local AI Daemon is ONLINE & READY ($($aiSt.sttEngine))!" -ForegroundColor Green
            }
        } catch {}

        if (-not $aiHealthy -and (Test-Path $daemonMjs)) {
            # Kill any hung/old ai-daemon or stt-worker processes first
            Get-CimInstance Win32_Process -Filter "Name = 'node.exe'" -ErrorAction SilentlyContinue | Where-Object {
                $_.CommandLine -match 'ai-daemon\.mjs|stt-worker\.mjs'
            } | ForEach-Object {
                try { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } catch {}
            }
            Start-Sleep -Milliseconds 600

            $aiLogOut = Join-Path $tbRoot 'bin\ai-daemon.out.log'
            $aiLogErr = Join-Path $tbRoot 'bin\ai-daemon.err.log'
            Remove-Item $aiLogOut, $aiLogErr -Force -ErrorAction SilentlyContinue

            Write-Host "  [*] Starting Local AI Daemon (port 42070) and warming Speech-to-Text..." -ForegroundColor Yellow
            Start-Process -FilePath $nodeExe -ArgumentList @('--expose-gc', '--max-old-space-size=1536', $daemonMjs) -WorkingDirectory $aiDir -WindowStyle Hidden -RedirectStandardOutput $aiLogOut -RedirectStandardError $aiLogErr

            $aiReadyNow = $false
            for ($w = 1; $w -le 35; $w++) {
                Start-Sleep -Seconds 1
                try {
                    $stAi = Invoke-RestMethod -Uri 'http://127.0.0.1:42070/status' -TimeoutSec 2
                    Write-Host ("`r      Warming AI ({0}s) -> STT: {1} ({2}) | Kokoro: {3}      " -f $w, $stAi.whisper, $stAi.sttEngine, $stAi.kokoro) -NoNewline -ForegroundColor Cyan
                    if ($stAi.whisper -eq 'ready') {
                        $aiReadyNow = $true
                        Write-Host ""
                        Write-Host "  [FIXED!] LOCAL AI IS ONLINE & READY! Engine: $($stAi.sttEngine)" -ForegroundColor Green
                        break
                    } elseif ($stAi.whisper -eq 'error') {
                        Write-Host ""
                        Write-Host "  [!] STT reported error: $($stAi.whisperErr)" -ForegroundColor Red
                        break
                    }
                } catch {
                    Write-Host ("`r      Waiting for AI daemon port 42070 ({0}s)...                " -f $w) -NoNewline -ForegroundColor Gray
                }
            }
            if (-not $aiReadyNow) {
                Write-Host ""
                if (Test-Path $aiLogErr) {
                    $errTxt = (Get-Content $aiLogErr -Tail 10 -ErrorAction SilentlyContinue) -join "`n"
                    if ($errTxt) { Write-Host "  [AI LOG] $errTxt" -ForegroundColor Yellow }
                }
            }
        }
    } else {
        Write-Host "  [!] Node.js is not installed! Install Node.js LTS from https://nodejs.org/ then re-run this script." -ForegroundColor Red
    }
}

# ---------------------------------------------------------------------------
# 3. Load Windows CoreAudio PolicyConfig (Role-Aware for Mixers!) + NAudio Wasapi
# ---------------------------------------------------------------------------
$policyCode = @"
using System;
using System.Runtime.InteropServices;

public static class AudioDefaultFixer
{
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
        int GetDeviceFormat(string pszDeviceName, bool bDefault, IntPtr ppFormat);
        int ResetDeviceFormat(string pszDeviceName);
        int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr MixFormat);
        int GetProcessingPeriod(string pszDeviceName, bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
        int GetShareMode(string pszDeviceName, IntPtr pMode);
        int SetShareMode(string pszDeviceName, IntPtr mode);
        int GetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        int SetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int role);
        int SetEndpointVisibility(string pszDeviceName, bool bVisible);
    }

    public static bool SetDefaultSplit(string gameOrMainId, string chatId)
    {
        try
        {
            var client = (IPolicyConfig)(new PolicyConfigClient());
            if (!string.IsNullOrEmpty(gameOrMainId))
            {
                client.SetDefaultEndpoint(gameOrMainId, 0); // eConsole (Games/System)
                client.SetDefaultEndpoint(gameOrMainId, 1); // eMultimedia (Music/Video)
            }
            if (!string.IsNullOrEmpty(chatId))
            {
                client.SetDefaultEndpoint(chatId, 2);       // eCommunications (Discord/Voice Chat Fader!)
            }
            return true;
        }
        catch { return false; }
    }
}
"@
try { Add-Type -TypeDefinition $policyCode -ErrorAction SilentlyContinue } catch {}

$naudioLoaded = $false
if ($tbRoot) {
    $coreDll = Join-Path $tbRoot 'bin\NAudio.Core.dll'
    $wasapiDll = Join-Path $tbRoot 'bin\NAudio.Wasapi.dll'
    if ((Test-Path $coreDll) -and (Test-Path $wasapiDll)) {
        try {
            Add-Type -Path $coreDll -ErrorAction Stop
            Add-Type -Path $wasapiDll -ErrorAction Stop
            $naudioLoaded = $true
        } catch {}
    }
}

function Test-IsBroadcastMix([string]$name) {
    if (-not $name) { return $false }
    return ($name -match 'Broadcast Stream Mix|Stream Mix|Wave Link Stream|Wave Link Monitor|Monitor Mix|Stereo Mix|What U Hear|Loopback')
}

function Test-IsMixerDevice([string]$name) {
    if (-not $name) { return $false }
    return ($name -match 'GoXLR|TC-Helicon|FIFINE|Maono|Rodecaster|RODECaster|Wave Link|Elgato Wave|VoiceMeeter|VAIO|Focusrite|Scarlett|Behringer|Xenyx|UMC|Yamaha|AG03|AG06|MG10|Steinberg|Mackie|Bridge Cast|Roland|Razer Audio Mixer|MixAmp|GameDAC|Sonar|PreSonus|MOTU|Volt|Audient|USB Audio CODEC')
}

function Test-IsMixerChatBus([string]$name) {
    if (-not $name -or $name -match 'CABLE') { return $false }
    return ($name -match '^Chat\s*\(|Voice Chat|Headset Earphone|Sonar - Chat|AUX VAIO|VoiceMeeter Aux|VAIO3|MixAmp Pro Voice|GameDAC Chat|Bridge Cast Chat|Rodecaster.*Chat|RODECaster.*Chat')
}

function Test-IsMixerGameOrMainBus([string]$name) {
    if (-not $name -or $name -match 'CABLE') { return $false }
    if (Test-IsMixerChatBus $name) { return $false }
    return ($name -match '^System\s*\(|^Game\s*\(|^Main\s*\(|Wave Link Monitor|Wave Link System|Sonar - Gaming|VoiceMeeter Input|Bridge Cast Game|Razer Audio Mixer - Game' -or (Test-IsMixerDevice $name))
}

# ---------------------------------------------------------------------------
# 4. Inspect Mixers, Multi-Bus Channels, VB-Cable & Live Discord Audio Session!
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[3/6] Scanning Audio Mixer Buses, Headsets & Live Discord Voice Output..." -ForegroundColor Cyan

$cableRenderId = ""
$cableCaptureName = "CABLE Output (VB-Audio Virtual Cable)"
$mixerDetected = $false
$mixerBrandNames = [System.Collections.Generic.List[string]]::new()
$voicemeeterRunning = [bool](Get-Process -Name 'voicemeeter*' -ErrorAction SilentlyContinue)

$mainSpeakerDev = $null
$chatSpeakerDev = $null
$discordSessionDev = $null
$discordSessionName = ""
$discordSessionPeak = 0.0
$discordOnCableWarning = $false
$cleanMicDev = $null
$skippedStreamMixName = ""

if ($naudioLoaded) {
    $enum = New-Object NAudio.CoreAudioApi.MMDeviceEnumerator
    try {
        $defMulti = try { $enum.GetDefaultAudioEndpoint([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.Role]::Multimedia) } catch { $null }
        $defComm  = try { $enum.GetDefaultAudioEndpoint([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.Role]::Communications) } catch { $null }
        $defMic   = try { $enum.GetDefaultAudioEndpoint([NAudio.CoreAudioApi.DataFlow]::Capture, [NAudio.CoreAudioApi.Role]::Communications) } catch { $null }

        $renders  = @($enum.EnumerateAudioEndPoints([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.DeviceState]::Active))
        $captures = @($enum.EnumerateAudioEndPoints([NAudio.CoreAudioApi.DataFlow]::Capture, [NAudio.CoreAudioApi.DeviceState]::Active))

        foreach ($r in $renders) {
            if ($r.FriendlyName -match 'CABLE Input' -and $r.FriendlyName -notmatch '16ch') {
                $cableRenderId = $r.ID
            }
            if (Test-IsMixerDevice $r.FriendlyName) {
                $mixerDetected = $true
                if ($mixerBrandNames.Count -lt 4) { $mixerBrandNames.Add($r.FriendlyName) }
            }
        }
        foreach ($c in $captures) {
            if ($c.FriendlyName -match 'CABLE Output' -and $c.FriendlyName -notmatch '16ch') {
                $cableCaptureName = $c.FriendlyName
            }
            if (Test-IsMixerDevice $c.FriendlyName) {
                $mixerDetected = $true
                if ($mixerBrandNames.Count -lt 4 -and -not $mixerBrandNames.Contains($c.FriendlyName)) { $mixerBrandNames.Add($c.FriendlyName) }
            }
        }

        if ($mixerDetected -or $voicemeeterRunning) {
            $mixerDetected = $true
            Write-Host "  [MIXER DETECTED] Hardware/Software Mixer buses found:" -ForegroundColor Magenta
            foreach ($mn in $mixerBrandNames) { Write-Host "    * $mn" -ForegroundColor Magenta }
        }

        $mixerMain = $renders | Where-Object { Test-IsMixerGameOrMainBus $_.FriendlyName } | Select-Object -First 1
        $mixerChat = $renders | Where-Object { Test-IsMixerChatBus $_.FriendlyName } | Select-Object -First 1

        if ($defMulti -and $defMulti.FriendlyName -notmatch 'CABLE') {
            $mainSpeakerDev = $renders | Where-Object { $_.ID -eq $defMulti.ID } | Select-Object -First 1
            if ($mixerMain -and $mainSpeakerDev -and $mainSpeakerDev.FriendlyName -match 'NVIDIA|AMD High Definition|Display Audio') {
                $mainSpeakerDev = $mixerMain
            }
        } elseif ($mixerMain) {
            $mainSpeakerDev = $mixerMain
        } else {
            $mainSpeakerDev = $renders | Where-Object { $_.FriendlyName -notmatch 'CABLE|NVIDIA|AMD High Definition' -and $_.FriendlyName -match 'Headphones|Headset|PRO X|Arctis|HyperX|Razer|Corsair|Astro|Logitech|Realtek|Speakers' } | Select-Object -First 1
            if (-not $mainSpeakerDev) { $mainSpeakerDev = $renders | Where-Object { $_.FriendlyName -notmatch 'CABLE' } | Select-Object -First 1 }
        }

        if ($mixerChat) {
            $chatSpeakerDev = $mixerChat
        } elseif ($defComm -and $defComm.FriendlyName -notmatch 'CABLE') {
            $chatSpeakerDev = $renders | Where-Object { $_.ID -eq $defComm.ID } | Select-Object -First 1
        } else {
            $chatSpeakerDev = $mainSpeakerDev
        }

        $multiHijacked = ($defMulti -and $defMulti.FriendlyName -match 'CABLE')
        $commHijacked  = ($defComm -and $defComm.FriendlyName -match 'CABLE')
        if ($multiHijacked -or $commHijacked) {
            Write-Host "  [!] CAUGHT BUG: VB-Cable hijacked Windows Default Playback/Chat routing!" -ForegroundColor Yellow
            $restoreMainId = if ($mainSpeakerDev) { $mainSpeakerDev.ID } else { "" }
            $restoreChatId = if ($chatSpeakerDev) { $chatSpeakerDev.ID } else { $restoreMainId }
            if ([AudioDefaultFixer]::SetDefaultSplit($restoreMainId, $restoreChatId)) {
                if ($mainSpeakerDev) { Write-Host "  [FIXED] Windows Game/System Output -> $($mainSpeakerDev.FriendlyName)" -ForegroundColor Green }
                if ($chatSpeakerDev) { Write-Host "  [FIXED] Windows Voice Chat Output  -> $($chatSpeakerDev.FriendlyName) (keeps Mixer Chat fader separate!)" -ForegroundColor Green }
                Start-Sleep -Milliseconds 900
            }
        } else {
            Write-Host "  [OK] Game/System Output : $(if($mainSpeakerDev){$mainSpeakerDev.FriendlyName}else{'Unknown'})" -ForegroundColor Green
            if ($chatSpeakerDev -and $mainSpeakerDev -and $chatSpeakerDev.ID -ne $mainSpeakerDev.ID) {
                Write-Host "  [OK] Mixer Chat Output  : $($chatSpeakerDev.FriendlyName)" -ForegroundColor Green
            }
        }

        if ($defMic -and (Test-IsBroadcastMix $defMic.FriendlyName)) {
            $skippedStreamMixName = $defMic.FriendlyName
        }
        $cleanMicDev = $captures | Where-Object { $_.FriendlyName -notmatch 'CABLE' -and -not (Test-IsBroadcastMix $_.FriendlyName) -and $_.FriendlyName -match 'Chat Mic|MicrophoneFX|VoiceMeeter Out B1' } | Select-Object -First 1
        if (-not $cleanMicDev -and $defMic -and $defMic.FriendlyName -notmatch 'CABLE' -and -not (Test-IsBroadcastMix $defMic.FriendlyName)) {
            $cleanMicDev = $captures | Where-Object { $_.ID -eq $defMic.ID } | Select-Object -First 1
        }
        if (-not $cleanMicDev) {
            $cleanMicDev = $captures | Where-Object { $_.FriendlyName -notmatch 'CABLE' -and -not (Test-IsBroadcastMix $_.FriendlyName) -and (Test-IsMixerDevice $_.FriendlyName) } | Select-Object -First 1
        }
        if (-not $cleanMicDev) {
            $cleanMicDev = $captures | Where-Object { $_.FriendlyName -notmatch 'CABLE' -and -not (Test-IsBroadcastMix $_.FriendlyName) } | Select-Object -First 1
        }
        if ($skippedStreamMixName -and $cleanMicDev) {
            Write-Host "  [ANTI-ECHO] Skipped '$skippedStreamMixName' (full system mix) -> picked clean mic '$($cleanMicDev.FriendlyName)'!" -ForegroundColor Yellow
        }

        foreach ($r in $renders) {
            try {
                $sessions = $r.AudioSessionManager.Sessions
                for ($i = 0; $i -lt $sessions.Count; $i++) {
                    $s = $sessions[$i]
                    $spid = $s.GetProcessID
                    if ($spid -gt 0) {
                        $pName = try { (Get-Process -Id $spid -ErrorAction Stop).ProcessName } catch { "" }
                        if ($pName -match '^(Discord|DiscordPTB|DiscordCanary|Vesktop|Equibop|Legcord)$') {
                            $pk = [double]$s.AudioMeterInformation.MasterPeakValue
                            Write-Host "  [FOUND] Discord voice session ($pName PID $spid) is bound to bus: $($r.FriendlyName)" -ForegroundColor Cyan
                            if ($r.FriendlyName -match 'CABLE' -and -not $voicemeeterRunning) {
                                $discordOnCableWarning = $true
                            } elseif ($r.FriendlyName -notmatch 'CABLE') {
                                if (-not $discordSessionDev -or $pk -gt $discordSessionPeak -or (Test-IsMixerChatBus $r.FriendlyName)) {
                                    $discordSessionDev = $r
                                    $discordSessionName = $pName
                                    $discordSessionPeak = $pk
                                }
                            }
                        }
                    }
                }
            } catch {}
        }

        if ($discordOnCableWarning) {
            $chatHint = if ($chatSpeakerDev) { $chatSpeakerDev.FriendlyName } elseif ($mainSpeakerDev) { $mainSpeakerDev.FriendlyName } else { "your Mixer's Chat channel / Headphones" }
            Write-Host ""
            Write-Host "  [!!!] FOUND AN ISSUE IN DISCORD SETTINGS:" -ForegroundColor Red
            Write-Host "        Your Discord 'OUTPUT DEVICE' is set to 'CABLE Input'!" -ForegroundColor Yellow
            Write-Host "        In Discord -> Settings -> Voice & Video:" -ForegroundColor White
            Write-Host "          * Set OUTPUT DEVICE = $chatHint" -ForegroundColor Green
            Write-Host "          * Set INPUT DEVICE  = $cableCaptureName" -ForegroundColor Green
            Write-Host ""
        }
    } finally {
        $enum.Dispose()
    }
}

# ---------------------------------------------------------------------------
# 5. Select Optimal Mixer / Endpoint Capture Mode & Push Route to Talkboy!
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[4/6] Configuring Mixer-Compatible Capture Mode..." -ForegroundColor Cyan

$winBuild = [System.Environment]::OSVersion.Version.Build
$discordProcs = @(Get-Process -Name Discord, DiscordPTB, DiscordCanary, Vesktop, Equibop, Legcord -ErrorAction SilentlyContinue)
$discordIsAdmin = $false
$talkboyIsAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if ($discordProcs.Count -gt 0 -and -not $talkboyIsAdmin) {
    foreach ($dp in $discordProcs) {
        try { $null = $dp.Handle } catch { $discordIsAdmin = $true; break }
    }
}

$targetLoopbackDev = if ($discordSessionDev) { $discordSessionDev } elseif ($chatSpeakerDev) { $chatSpeakerDev } else { $mainSpeakerDev }

$forceDirectBusMode = $false
$reasonForce = ""

if ($mixerDetected) {
    $forceDirectBusMode = $true
    $busLbl = if ($targetLoopbackDev) { $targetLoopbackDev.FriendlyName } else { "Mixer Chat Bus" }
    $reasonForce = "Mixer detected -- tapping '$busLbl' directly (bypasses USB Mixer / Voicemeeter Process_Loopback 0% bug!)"
} elseif ($discordProcs.Count -eq 0) {
    $forceDirectBusMode = $true
    $reasonForce = "Desktop Discord.exe not detected (Browser Discord / custom client)"
} elseif ($discordIsAdmin -and -not $talkboyIsAdmin) {
    $forceDirectBusMode = $true
    $reasonForce = "Discord is running as Administrator (blocks non-admin Process Loopback)"
} elseif ($winBuild -lt 20348) {
    $forceDirectBusMode = $true
    $reasonForce = "Windows 10 build $winBuild does not support Process_Loopback"
} elseif ($discordSessionName -and $discordSessionName -notmatch '^Discord') {
    $forceDirectBusMode = $true
    $reasonForce = "Using $discordSessionName client"
}

if ($forceDirectBusMode) {
    Write-Host "  [MIXER / DIRECT LOCK] $reasonForce" -ForegroundColor Yellow
} else {
    Write-Host "  [OK] Desktop Discord ($($discordProcs[0].ProcessName)) & Windows Build $winBuild ready." -ForegroundColor Green
}

Write-Host ""
Write-Host "[5/6] Pushing Repaired Mixer & Discord Routing into Talkboy Engine..." -ForegroundColor Cyan

$apiReachable = $false
$tok = ""
try {
    $resp = Invoke-WebRequest -Uri "http://127.0.0.1:42069/" -UseBasicParsing -TimeoutSec 3
    if ($resp.Content -match 'const TB_TOKEN = "([a-f0-9]+)"') {
        $tok = $matches[1]
        $apiReachable = $true
    }
} catch {}

if ($apiReachable) {
    $hdr = @{ "X-Talkboy-Token" = $tok }
    $qs = @("voiceFocus=1", "micPassthrough=1")
    if ($cableRenderId)     { $qs += "discordOutId=" + [Uri]::EscapeDataString($cableRenderId) }
    if ($cleanMicDev)       { $qs += "micId=" + [Uri]::EscapeDataString($cleanMicDev.ID) }
    if ($mainSpeakerDev)    { $qs += "monitorOutId=" + [Uri]::EscapeDataString($mainSpeakerDev.ID) }
    if ($targetLoopbackDev) { $qs += "loopbackId=" + [Uri]::EscapeDataString($targetLoopbackDev.ID) }
    if ($forceDirectBusMode){ $qs += "captureMode=speakers" } else { $qs += "captureMode=discord" }

    $cfgUrl = "http://127.0.0.1:42069/api/config?" + ($qs -join "&")
    $null = Invoke-RestMethod -Method Post -Headers $hdr -Uri $cfgUrl -TimeoutSec 4

    $lockedBusName = if ($targetLoopbackDev) { $targetLoopbackDev.FriendlyName } else { "Default Output" }
    $lockedMicName = if ($cleanMicDev)       { $cleanMicDev.FriendlyName }       else { "Default Mic" }
    $lockedMonName = if ($mainSpeakerDev)    { $mainSpeakerDev.FriendlyName }    else { "Default Speakers" }

    Write-Host "  * Discord In (Mixer Bus)   : $lockedBusName" -ForegroundColor Green
    Write-Host "  * Physical / Mixer Mic     : $lockedMicName" -ForegroundColor Green
    Write-Host "  * Headphone / Game Monitor : $lockedMonName" -ForegroundColor Green
    if ($cableRenderId) { Write-Host "  * Virtual Cable to Discord : CABLE Input -> $cableCaptureName" -ForegroundColor Green }

    # ---------------------------------------------------------------------------
    # 6. Live 10-Second Multi-Bus Audio Radar (Sniffs ALL Mixer Buses simultaneously!)
    # ---------------------------------------------------------------------------
    Write-Host ""
    Write-Host "[6/6] LIVE ALL-BUS AUDIO RADAR (10 seconds) -- Have a friend talk in Discord" -ForegroundColor Cyan
    Write-Host "      (or click 'Let's Check' / play a sound in Discord Voice & Video now!)" -ForegroundColor Cyan

    $maxLb = 0.0
    $maxMic = 0.0
    $radarRelocked = $false
    $hottestExternalCaptureName = ""
    $hottestExternalCapturePeak = 0.0

    for ($t = 1; $t -le 20; $t++) {
        Start-Sleep -Milliseconds 500
        try {
            $cur = Invoke-RestMethod -Uri "http://127.0.0.1:42069/api/status" -TimeoutSec 2
            $lb = [double]$cur.loopbackLevel
            $mc = [double]$cur.micLevel
            if ($lb -gt $maxLb) { $maxLb = $lb }
            if ($mc -gt $maxMic) { $maxMic = $mc }

            if ($naudioLoaded -and $maxLb -lt 0.003 -and -not $radarRelocked) {
                $enRadar = New-Object NAudio.CoreAudioApi.MMDeviceEnumerator
                try {
                    $bestBusId = ""
                    $bestBusName = ""
                    $bestBusPk = 0.0
                    $bestBusHasDiscord = $false

                    $rList = @($enRadar.EnumerateAudioEndPoints([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.DeviceState]::Active))
                    foreach ($rb in $rList) {
                        try {
                            if ($rb.FriendlyName -match 'CABLE') { continue }
                            $devPk = [double]$rb.AudioMeterInformation.MasterPeakValue
                            $discSessPk = 0.0
                            try {
                                $ss = $rb.AudioSessionManager.Sessions
                                for ($k = 0; $k -lt $ss.Count; $k++) {
                                    $sp = $ss[$k].GetProcessID
                                    if ($sp -gt 0) {
                                        $pn = try { (Get-Process -Id $sp -ErrorAction Stop).ProcessName } catch { "" }
                                        if ($pn -match 'Discord|Vesktop|Equibop|Legcord|chrome|msedge|firefox|opera|brave') {
                                            $sv = [double]$ss[$k].AudioMeterInformation.MasterPeakValue
                                            if ($sv -gt $discSessPk) { $discSessPk = $sv }
                                        }
                                    }
                                }
                            } catch {}

                            if ($discSessPk -gt 0.012 -and ($discSessPk -gt $bestBusPk -or -not $bestBusHasDiscord)) {
                                $bestBusId = $rb.ID
                                $bestBusName = $rb.FriendlyName
                                $bestBusPk = $discSessPk
                                $bestBusHasDiscord = $true
                            } elseif (-not $bestBusHasDiscord -and $devPk -gt 0.025 -and $devPk -gt $bestBusPk) {
                                $bestBusId = $rb.ID
                                $bestBusName = $rb.FriendlyName
                                $bestBusPk = $devPk
                            }
                        } finally {
                            $rb.Dispose()
                        }
                    }

                    $cList = @($enRadar.EnumerateAudioEndPoints([NAudio.CoreAudioApi.DataFlow]::Capture, [NAudio.CoreAudioApi.DeviceState]::Active))
                    foreach ($cb in $cList) {
                        try {
                            if ($cb.FriendlyName -match 'CABLE') { continue }
                            if ($cleanMicDev -and $cb.ID -eq $cleanMicDev.ID) { continue }
                            $cpk = [double]$cb.AudioMeterInformation.MasterPeakValue
                            if ($cpk -gt $hottestExternalCapturePeak) {
                                $hottestExternalCapturePeak = $cpk
                                $hottestExternalCaptureName = $cb.FriendlyName
                            }
                        } finally {
                            $cb.Dispose()
                        }
                    }

                    if ($bestBusId -and $bestBusPk -gt 0.012) {
                        $curSelId = [string]$cur.selectedLoopbackId
                        if (($cur.captureMode -ne 'speakers') -or ($curSelId -ne $bestBusId)) {
                            $radarRelocked = $true
                            $lockedBusName = $bestBusName
                            Write-Host ""
                            Write-Host ("  [RADAR LOCK!] Detected live audio ({0}%) on bus '{1}' -- locking Discord In onto it!" -f [math]::Round($bestBusPk * 100), $bestBusName) -ForegroundColor Yellow
                            $reUrl = "http://127.0.0.1:42069/api/config?captureMode=speakers&voiceFocus=1&loopbackId=" + [Uri]::EscapeDataString($bestBusId)
                            $null = Invoke-RestMethod -Method Post -Headers $hdr -Uri $reUrl -TimeoutSec 3
                        }
                    }
                } catch {}
                finally { $enRadar.Dispose() }
            }

            $lbPct = [math]::Min(100, [math]::Round($lb * 140))
            $mcPct = [math]::Min(100, [math]::Round($mc * 140))
            Write-Host ("`r  Live Meters -> DISCORD IN: {0,3}%  |  YOUR MIXER MIC: {1,3}%   " -f $lbPct, $mcPct) -NoNewline -ForegroundColor White
        } catch {}
    }

    Write-Host ""
    Write-Host ""
    if ($maxLb -gt 0.005) {
        Write-Host "============================================================================" -ForegroundColor Green
        Write-Host ("  [FIXED!] DISCORD IN + LOCAL AI ARE LIVE ON '{0}'! (Peak: {1}%)" -f $lockedBusName, [math]::Min(100, [math]::Round($maxLb * 140))) -ForegroundColor Green
        Write-Host "============================================================================" -ForegroundColor Green
    } else {
        $null = Invoke-RestMethod -Method Post -Headers $hdr -Uri "http://127.0.0.1:42069/api/config?captureMode=speakers&voiceFocus=1" -TimeoutSec 3
        Write-Host "============================================================================" -ForegroundColor Green
        Write-Host "  [LOCKED IN] Talkboy 'Discord In' is locked directly onto:" -ForegroundColor Green
        Write-Host "              $lockedBusName" -ForegroundColor Cyan
        Write-Host "  (Nobody in Discord talked during those 10s -- as soon as a friend speaks," -ForegroundColor White
        Write-Host "   DISCORD IN will light up! Note: your own voice moves YOUR MIXER MIC.)" -ForegroundColor White
        if ($hottestExternalCapturePeak -gt 0.03 -and $hottestExternalCaptureName) {
            Write-Host ""
            Write-Host ("  [NOTE] Detected external mixer input '{0}' ({1}%)." -f $hottestExternalCaptureName, [math]::Round($hottestExternalCapturePeak * 100)) -ForegroundColor Yellow
            Write-Host "         If Discord runs on a 2nd PC/phone into your analog mixer, run Discord on this PC's '$lockedBusName' bus so Talkboy can isolate it from your mic!" -ForegroundColor Yellow
        }
        Write-Host "============================================================================" -ForegroundColor Green
    }

    Write-Host ""
    Write-Host "  --- QUICK MIXER + DISCORD VOICE & VIDEO CHECKLIST ---" -ForegroundColor Cyan
    Write-Host "  In Discord -> User Settings -> Voice & Video:" -ForegroundColor White
    Write-Host "    1. OUTPUT DEVICE : $lockedBusName  (keeps Discord on your Mixer Chat fader!)" -ForegroundColor Green
    Write-Host "    2. INPUT DEVICE  : $cableCaptureName  (routes your '$lockedMicName' + Soundboard!)" -ForegroundColor Green
    if ($voicemeeterRunning) {
        Write-Host "    * Voicemeeter Tip: In Voicemeeter -> Menu -> System Settings, ensure 'WDM Input Exclusive Mode' is OFF (or use MME) so Windows can share audio!" -ForegroundColor Yellow
    }
} else {
    Write-Host "  [!] TalkboyEngine was not running on port 42069 -- start Launch-Talkboy.bat first, then run this script again!" -ForegroundColor Red
}
