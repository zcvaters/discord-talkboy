@echo off
setlocal
title Talkboy Studio - 1-Click Fix "Discord In" & Mixer Routing
set "SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$raw = [System.IO.File]::ReadAllText($env:SELF, [System.Text.Encoding]::UTF8); $idx = $raw.LastIndexOf('# === ' + 'PS_START ==='); Invoke-Expression $raw.Substring($idx)"
echo.
pause
exit /b 0
# === PS_START ===
$ErrorActionPreference = 'Continue'

Write-Host "============================================================================" -ForegroundColor Cyan
Write-Host "  DISCORD TALKBOY STUDIO // 1-CLICK 'DISCORD IN' & MIXER AUTO-FIXER" -ForegroundColor Cyan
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
    Write-Host "[1/5] Found Talkboy Studio at: $tbRoot" -ForegroundColor Green
    Get-ChildItem -LiteralPath $tbRoot -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
} else {
    Write-Host "[1/5] Could not auto-find Talkboy folder (running Windows Mixer/Audio repair)..." -ForegroundColor Yellow
}

if ($tbRoot -and -not (Get-Process -Name TalkboyEngine -ErrorAction SilentlyContinue)) {
    Write-Host "      Starting TalkboyEngine.exe..." -ForegroundColor Yellow
    Start-Process -FilePath (Join-Path $tbRoot 'bin\TalkboyEngine.exe') -WorkingDirectory $tbRoot -WindowStyle Hidden
    Start-Sleep -Milliseconds 1500
}

# ---------------------------------------------------------------------------
# 2. Load Windows CoreAudio PolicyConfig (Role-Aware for Mixers!) + NAudio Wasapi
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

    public static bool SetDefaultRole(string deviceId, int role)
    {
        try
        {
            var client = (IPolicyConfig)(new PolicyConfigClient());
            client.SetDefaultEndpoint(deviceId, role);
            return true;
        }
        catch { return false; }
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
# 3. Inspect Mixers, Multi-Bus Channels, VB-Cable & Live Discord Audio Session!
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[2/5] Scanning Audio Mixer Buses, Headsets & Live Discord Voice Output..." -ForegroundColor Cyan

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

        # Pick Mixer Main/Game output (for Headphone Monitor + Windows Default Game/System)
        $mixerMain = $renders | Where-Object { Test-IsMixerGameOrMainBus $_.FriendlyName } | Select-Object -First 1
        $mixerChat = $renders | Where-Object { Test-IsMixerChatBus $_.FriendlyName } | Select-Object -First 1

        if ($defMulti -and $defMulti.FriendlyName -notmatch 'CABLE') {
            $mainSpeakerDev = $renders | Where-Object { $_.ID -eq $defMulti.ID } | Select-Object -First 1
            # If user has a Mixer and Windows Default accidentally fell onto an HDMI monitor speaker, prefer the Mixer!
            if ($mixerMain -and $mainSpeakerDev -and $mainSpeakerDev.FriendlyName -match 'NVIDIA|AMD High Definition|Display Audio') {
                $mainSpeakerDev = $mixerMain
            }
        } elseif ($mixerMain) {
            $mainSpeakerDev = $mixerMain
        } else {
            $mainSpeakerDev = $renders | Where-Object { $_.FriendlyName -notmatch 'CABLE|NVIDIA|AMD High Definition' -and $_.FriendlyName -match 'Headphones|Headset|PRO X|Arctis|HyperX|Razer|Corsair|Astro|Logitech|Realtek|Speakers' } | Select-Object -First 1
            if (-not $mainSpeakerDev) { $mainSpeakerDev = $renders | Where-Object { $_.FriendlyName -notmatch 'CABLE' } | Select-Object -First 1 }
        }

        # Pick Mixer Chat output (preserves separate Game vs Chat physical faders on GoXLR / Fifine / Wave Link / Sonar / MixAmp!)
        if ($mixerChat) {
            $chatSpeakerDev = $mixerChat
        } elseif ($defComm -and $defComm.FriendlyName -notmatch 'CABLE') {
            $chatSpeakerDev = $renders | Where-Object { $_.ID -eq $defComm.ID } | Select-Object -First 1
        } else {
            $chatSpeakerDev = $mainSpeakerDev
        }

        # FIX #1: Did VB-Cable hijack Windows Default Speakers (Game/System) or Default Communications (Mixer Chat fader)?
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

        # FIX #2: Pick Clean Mixer Microphone (STRICTLY skipping 'Broadcast Stream Mix' / 'Wave Link Stream' / 'Stereo Mix' to prevent echo!)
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

        # Scan EVERY active Render device's AudioSessionManager to locate the EXACT Mixer Bus where Discord is outputting!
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
# 4. Select Optimal Mixer / Endpoint Capture Mode & Push Route to Talkboy!
# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "[3/5] Configuring Mixer-Compatible Capture Mode..." -ForegroundColor Cyan

$winBuild = [System.Environment]::OSVersion.Version.Build
$discordProcs = @(Get-Process -Name Discord, DiscordPTB, DiscordCanary, Vesktop, Equibop, Legcord -ErrorAction SilentlyContinue)
$discordIsAdmin = $false
$talkboyIsAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if ($discordProcs.Count -gt 0 -and -not $talkboyIsAdmin) {
    foreach ($dp in $discordProcs) {
        try { $null = $dp.Handle } catch { $discordIsAdmin = $true; break }
    }
}

# Pick exact Loopback Device (1st: exact Mixer bus hosting Discord's AudioSession! 2nd: Mixer Chat bus! 3rd: Main Speakers!)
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
Write-Host "[4/5] Pushing Repaired Mixer & Discord Routing into Talkboy Engine..." -ForegroundColor Cyan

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
    # 5. Live 10-Second Multi-Bus Audio Radar (Sniffs ALL Mixer Buses simultaneously!)
    # ---------------------------------------------------------------------------
    Write-Host ""
    Write-Host "[5/5] LIVE ALL-BUS AUDIO RADAR (10 seconds) -- Have a friend talk in Discord" -ForegroundColor Cyan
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

            # Multi-Bus Radar: If DISCORD IN is still 0%, scan EVERY active Render bus on the mixer simultaneously!
            # Whichever mixer bus lights up with Discord voice, auto-lock Talkboy onto that exact bus on the spot!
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

                    # Also sniff external analog/2-PC mixer Line-In Capture buses just in case Discord comes from an external jack!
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
        Write-Host ("  [FIXED!] DISCORD IN IS LIVE ON '{0}'! (Peak: {1}%)" -f $lockedBusName, [math]::Min(100, [math]::Round($maxLb * 140))) -ForegroundColor Green
        Write-Host "============================================================================" -ForegroundColor Green
    } else {
        # Ensure direct bus capture is locked on the Mixer Chat / Speaker endpoint so the next spoken word hits immediately!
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
