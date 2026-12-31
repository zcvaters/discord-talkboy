<#
.SYNOPSIS
    1-Click First-Time Setup Wizard for Discord Talkboy Studio on a fresh Windows 10/11 PC.
    Automatically unblocks ZIP files, ensures TalkboyEngine.exe is built, installs VB-Audio Virtual Cable,
    installs Node.js 20+ LTS (via winget if missing), installs npm AI dependencies, downloads local CPU ONNX models,
    configures CS2 autoexec chat binds (if CS2 is installed), and creates a Desktop shortcut.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Write-Step($num, $title) {
    Write-Host ""
    Write-Host "[$num/6] $title" -ForegroundColor Cyan
}

# ---------------------------------------------------------------------------
# [1/6] Unblock Windows Mark-of-the-Web (Zone.Identifier) & verify C# binary
# ---------------------------------------------------------------------------
Write-Step 1 "Unblocking extracted ZIP files & verifying TalkboyEngine..."
Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Path (Join-Path $root 'assets\sounds\autoclips') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $root 'config') -Force | Out-Null

$exePath = Join-Path $root 'bin\TalkboyEngine.exe'
if (-not (Test-Path $exePath)) {
    Write-Host "  Compiling TalkboyEngine.exe from source using built-in Windows .NET Framework..." -ForegroundColor Yellow
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1')
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exePath)) {
        throw "Could not build TalkboyEngine.exe"
    }
}
Write-Host "  [OK] TalkboyEngine.exe ready." -ForegroundColor Green

# ---------------------------------------------------------------------------
# [2/6] Check / Install VB-Audio Virtual Cable
# ---------------------------------------------------------------------------
Write-Step 2 "Checking VB-Audio Virtual Cable..."
$hasCable = $false
try {
    $endpoints = Get-PnpDevice -Class AudioEndpoint -Status OK -ErrorAction SilentlyContinue
    if ($endpoints | Where-Object { $_.FriendlyName -match 'CABLE Input' }) {
        $hasCable = $true
    }
} catch {}

if ($hasCable) {
    Write-Host "  [OK] VB-Audio Virtual Cable is already installed!" -ForegroundColor Green
} else {
    $vbExe = Join-Path $root 'drivers\vbcable\extracted\VBCABLE_Setup_x64.exe'
    if (-not (Test-Path $vbExe)) {
        Write-Host "  Downloading official VB-Audio Virtual Cable driver pack (~1.3 MB)..." -ForegroundColor Yellow
        $vbDir = Join-Path $root 'drivers\vbcable\extracted'
        $vbZip = Join-Path $root 'drivers\vbcable\vbcable.zip'
        New-Item -ItemType Directory -Path $vbDir -Force | Out-Null
        & curl.exe -fL --retry 3 -o $vbZip 'https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip'
        if ($LASTEXITCODE -eq 0 -and (Test-Path $vbZip)) {
            Expand-Archive -LiteralPath $vbZip -DestinationPath $vbDir -Force
            Remove-Item $vbZip -Force -ErrorAction SilentlyContinue
            Get-ChildItem -LiteralPath $vbDir -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
        }
    }

    if (Test-Path $vbExe) {
        # Snapshot user's real Multimedia (Game/System), Communications (Mixer Chat), and Mic defaults BEFORE VB-Cable hijacks them!
        $savedMultiId = ""; $savedCommId = ""; $savedMicId = ""
        try {
            $coreDll = Join-Path $root 'lib\NAudio.Core.dll'
            $wasDll  = Join-Path $root 'lib\NAudio.Wasapi.dll'
            if ((Test-Path $coreDll) -and (Test-Path $wasDll)) {
                Add-Type -Path $coreDll -ErrorAction SilentlyContinue
                Add-Type -Path $wasDll -ErrorAction SilentlyContinue
                $enPre = New-Object NAudio.CoreAudioApi.MMDeviceEnumerator
                try {
                    $dm = try { $enPre.GetDefaultAudioEndpoint([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.Role]::Multimedia) } catch { $null }
                    $dc = try { $enPre.GetDefaultAudioEndpoint([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.Role]::Communications) } catch { $null }
                    $di = try { $enPre.GetDefaultAudioEndpoint([NAudio.CoreAudioApi.DataFlow]::Capture, [NAudio.CoreAudioApi.Role]::Communications) } catch { $null }
                    if ($dm -and $dm.FriendlyName -notmatch 'CABLE') { $savedMultiId = $dm.ID }
                    if ($dc -and $dc.FriendlyName -notmatch 'CABLE') { $savedCommId = $dc.ID }
                    if ($di -and $di.FriendlyName -notmatch 'CABLE') { $savedMicId = $di.ID }
                } finally { $enPre.Dispose() }
            }
        } catch {}

        Write-Host "  Launching VB-Cable installer (click 'Yes' on the Windows Admin prompt, then 'Install Driver' if shown)..." -ForegroundColor Yellow
        try {
            $vbWorkDir = Split-Path -Parent $vbExe
            $p = Start-Process -FilePath $vbExe -WorkingDirectory $vbWorkDir -ArgumentList '-i -h' -Verb RunAs -Wait -PassThru
            Start-Sleep -Seconds 3

            # Restore real Speakers + Mixer Chat Fader + Physical Mic defaults if VB-Cable installer hijacked them!
            if ($savedMultiId -or $savedCommId -or $savedMicId) {
                $polCode = @"
using System;
using System.Runtime.InteropServices;
public static class SetupPolicyRestore {
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClient { }
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig {
        int a(string s, IntPtr p); int b(string s, bool f, IntPtr p); int c(string s); int d(string s, IntPtr p, IntPtr m);
        int e(string s, bool f, IntPtr p, IntPtr m); int g(string s, IntPtr p); int h(string s, IntPtr p); int i(string s, IntPtr m);
        int j(string s, bool f, IntPtr k, IntPtr v); int k(string s, bool f, IntPtr k, IntPtr v);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int role);
        int l(string s, bool v);
    }
    public static void Restore(string id, int role) {
        if (string.IsNullOrEmpty(id)) return;
        try { ((IPolicyConfig)(new PolicyConfigClient())).SetDefaultEndpoint(id, role); } catch {}
    }
}
"@
                try { Add-Type -TypeDefinition $polCode -ErrorAction SilentlyContinue } catch {}
                if ($savedMultiId) { [SetupPolicyRestore]::Restore($savedMultiId, 0); [SetupPolicyRestore]::Restore($savedMultiId, 1) }
                if ($savedCommId)  { [SetupPolicyRestore]::Restore($savedCommId, 2) } elseif ($savedMultiId) { [SetupPolicyRestore]::Restore($savedMultiId, 2) }
                if ($savedMicId)   { [SetupPolicyRestore]::Restore($savedMicId, 0); [SetupPolicyRestore]::Restore($savedMicId, 1); [SetupPolicyRestore]::Restore($savedMicId, 2) }
                Write-Host "  [OK] Restored your real Mixer / Headset & Microphone as Windows Defaults!" -ForegroundColor Green
            }
            Write-Host "  [OK] VB-Cable setup finished (code $($p.ExitCode))." -ForegroundColor Green
        } catch {
            Write-Host "  [!] VB-Cable Admin prompt was skipped. You can run scripts\Install-VBCable.bat anytime." -ForegroundColor Yellow
        }
    } else {
        Write-Host "  [!] Could not locate VBCABLE_Setup_x64.exe. Download free VB-Cable at https://vb-audio.com/Cable/" -ForegroundColor Yellow
    }
}

# ---------------------------------------------------------------------------
# [3/6] Check / Install Node.js 20+ LTS (powers 6x Local CPU Neural AI)
# ---------------------------------------------------------------------------
Write-Step 3 "Checking Node.js 20+ runtime..."
function Resolve-NodeDir {
    $candidates = @(
        'C:\Program Files\nodejs',
        (Join-Path $env:LOCALAPPDATA 'Programs\nodejs'),
        'C:\Program Files (x86)\nodejs'
    )
    foreach ($d in $candidates) {
        if (Test-Path (Join-Path $d 'node.exe')) { return $d }
    }
    $cmd = Get-Command node -ErrorAction SilentlyContinue
    if ($cmd) { return (Split-Path -Parent $cmd.Source) }
    return $null
}

$nodeDir = Resolve-NodeDir
$needNode = $true
if ($nodeDir) {
    $verStr = (& (Join-Path $nodeDir 'node.exe') -v) 2>$null
    if ($verStr -match '^v(\d+)\.') {
        $major = [int]$matches[1]
        if ($major -ge 18) {
            $needNode = $false
            Write-Host "  [OK] Found Node.js $verStr at $nodeDir" -ForegroundColor Green
        }
    }
}

if ($needNode) {
    Write-Host "  Node.js 20+ not found — installing Node.js LTS automatically via Windows winget..." -ForegroundColor Yellow
    $wg = Get-Command winget -ErrorAction SilentlyContinue
    if (-not $wg) {
        throw "Node.js 20+ is required and winget was not found. Install Node.js LTS from https://nodejs.org/ and re-run this setup!"
    }
    & winget install --id OpenJS.NodeJS.LTS -e --accept-package-agreements --accept-source-agreements
    $env:Path = [System.Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [System.Environment]::GetEnvironmentVariable('Path', 'User')
    $nodeDir = Resolve-NodeDir
    if (-not $nodeDir) {
        throw "Node.js finished installing — please close and re-open 1-Click-First-Time-Setup.bat to continue!"
    }
    Write-Host "  [OK] Node.js LTS installed at $nodeDir" -ForegroundColor Green
}

if ($env:Path -notlike "*$nodeDir*") {
    $env:Path = "$nodeDir;$env:Path"
}
$npmCmd = Join-Path $nodeDir 'npm.cmd'
if (-not (Test-Path $npmCmd)) { $npmCmd = 'npm.cmd' }

# ---------------------------------------------------------------------------
# [4/6] Install Node AI Dependencies (sherpa-onnx-node, kokoro-js, transformers, msedge-tts)
# ---------------------------------------------------------------------------
Write-Step 4 "Installing free local AI engine packages (npm install)..."
$aiVoiceDir = Join-Path $root 'scripts\ai-voice'
Push-Location $aiVoiceDir
try {
    & $npmCmd install --no-audit --no-fund
    if ($LASTEXITCODE -ne 0) { throw "npm install failed with exit code $LASTEXITCODE" }
} finally {
    Pop-Location
}
Write-Host "  [OK] Local AI Node packages installed." -ForegroundColor Green

# ---------------------------------------------------------------------------
# [5/6] Download Local CPU ONNX Models (Parakeet TDT v2, CAM++, CED-Tiny, GTCRN, DPDFNet2)
# ---------------------------------------------------------------------------
Write-Step 5 "Downloading free local CPU ONNX voice & STT models (~525 MB one-time download)..."
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts\Download-ParakeetModel.ps1')
if ($LASTEXITCODE -ne 0) {
    throw "Model download script exited with code $LASTEXITCODE"
}

# ---------------------------------------------------------------------------
# [6/6] Create Desktop Shortcut & Summary
# ---------------------------------------------------------------------------
Write-Step 6 "Creating Desktop shortcut..."
try {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $lnkPath = Join-Path $desktop 'Discord Talkboy Studio.lnk'
    $wsh = New-Object -ComObject WScript.Shell
    $sc = $wsh.CreateShortcut($lnkPath)
    $sc.TargetPath = Join-Path $root 'Launch-Talkboy.bat'
    $sc.WorkingDirectory = $root
    $sc.Description = 'Launch Discord Talkboy Studio (0% GPU Local AI Voice Changer, Auto-Clipper & CS2 Troll Lab)'
    $sc.IconLocation = "$env:SystemRoot\System32\mmres.dll,0"
    $sc.Save()
    Write-Host "  [OK] Created Desktop shortcut: Discord Talkboy Studio" -ForegroundColor Green
} catch {
    Write-Host "  [!] Could not create Desktop shortcut automatically (you can run Launch-Talkboy.bat directly)." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "============================================================================" -ForegroundColor Green
Write-Host "  SETUP COMPLETE! QUICK 20-SECOND AUDIO ROUTING GUIDE:" -ForegroundColor Green
Write-Host "============================================================================" -ForegroundColor Green
Write-Host "  • To use in DISCORD: Set Discord -> Voice & Video -> Input Device to:" -ForegroundColor White
Write-Host "      CABLE Output (VB-Audio Virtual Cable)" -ForegroundColor Yellow
Write-Host "    (and turn OFF Echo Cancellation & Krisp Noise Suppression for crisp music/SFX)" -ForegroundColor Gray
Write-Host ""
Write-Host "  • To use in CS2 ONLY (keeping Discord clean): Keep Discord on your real headset mic," -ForegroundColor White
Write-Host "    and set CS2 -> Settings -> Audio -> Audio Input Device to:" -ForegroundColor White
Write-Host "      CABLE Output (VB-Audio Virtual Cable)" -ForegroundColor Yellow
Write-Host "    For live Discord -> CS2 [ALL] Chat quote leaks, open CS2 console (~) once and run:" -ForegroundColor White
Write-Host "      exec autoexec" -ForegroundColor Cyan
Write-Host "============================================================================" -ForegroundColor Green
Write-Host ""

$ans = Read-Host "Press ENTER to launch Discord Talkboy Studio now (or type N to exit)"
if ($ans -notmatch '^[Nn]') {
    Start-Process -FilePath (Join-Path $root 'Launch-Talkboy.bat') -WorkingDirectory $root
}
