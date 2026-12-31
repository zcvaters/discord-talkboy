using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DiscordTalkboy
{
    public class TalkboyAutoUpdater : IDisposable
    {
        public const string DefaultVersion = "1.0.5";
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/zcvaters/discord-talkboy/releases/latest";
        private const string AllowedDownloadPrefix = "https://github.com/zcvaters/discord-talkboy/releases/download/";
        private const string FallbackReleasesPageUrl = "https://github.com/zcvaters/discord-talkboy/releases/latest";

        private readonly string _projectRoot;
        private readonly Action _onShutdownForUpdate;
        private readonly object _lock = new object();
        private System.Threading.Timer _pollTimer;
        private int _checkingFlag = 0;
        private int _installingFlag = 0;
        private volatile bool _disposed = false;

        public string CurrentVersion { get; private set; }
        public string LatestVersion { get; private set; }
        public bool UpdateAvailable { get; private set; }
        public string ReleaseTitle { get; private set; }
        public string ReleaseNotes { get; private set; }
        public string ReleaseHtmlUrl { get; private set; }
        public string ZipDownloadUrl { get; private set; }
        public string Sha256DownloadUrl { get; private set; }
        public string PublishedAt { get; private set; }
        public string State { get; private set; }          // idle | checking | available | up_to_date | downloading | applying | error
        public string StatusMessage { get; private set; }
        public DateTime LastCheckUtc { get; private set; }

        public TalkboyAutoUpdater(string projectRoot, Action onShutdownForUpdate)
        {
            _projectRoot = projectRoot;
            _onShutdownForUpdate = onShutdownForUpdate;

            try
            {
                // Ensure TLS 1.2 is enabled on .NET Framework 4.x for api.github.com & github.com
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch { }

            CurrentVersion = ReadLocalVersion(projectRoot);
            LatestVersion = CurrentVersion;
            UpdateAvailable = false;
            ReleaseTitle = "";
            ReleaseNotes = "";
            ReleaseHtmlUrl = FallbackReleasesPageUrl;
            ZipDownloadUrl = "";
            Sha256DownloadUrl = "";
            PublishedAt = "";
            State = "idle";
            StatusMessage = "Running v" + CurrentVersion;
            LastCheckUtc = DateTime.MinValue;

            // Check GitHub Releases automatically 4s after launch and every 15 minutes (4 req/hr << 60 req/hr limit)
            _pollTimer = new System.Threading.Timer(delegate { CheckForUpdatesAsync(false); }, null, 4000, 15 * 60 * 1000);
        }

        private static string ReadLocalVersion(string root)
        {
            try
            {
                string vf = Path.Combine(root, "VERSION");
                if (File.Exists(vf))
                {
                    string raw = (File.ReadAllText(vf, Encoding.UTF8) ?? "").Trim();
                    string norm = NormalizeVersionString(raw);
                    if (!string.IsNullOrEmpty(norm)) return norm;
                }
            }
            catch { }
            return DefaultVersion;
        }

        public static string NormalizeVersionString(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            string s = v.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1).Trim();
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            int sp = s.IndexOf(' ');
            if (sp > 0) s = s.Substring(0, sp);
            var clean = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsDigit(c) || c == '.') clean.Append(c);
            }
            return clean.ToString().Trim('.');
        }

        public static bool IsNewerVersion(string candidateVer, string currentVer)
        {
            int[] a = ParseVersionParts(candidateVer);
            int[] b = ParseVersionParts(currentVer);
            int len = Math.Max(a.Length, b.Length);
            for (int i = 0; i < len; i++)
            {
                int va = i < a.Length ? a[i] : 0;
                int vb = i < b.Length ? b[i] : 0;
                if (va > vb) return true;
                if (va < vb) return false;
            }
            return false;
        }

        private static int[] ParseVersionParts(string v)
        {
            string norm = NormalizeVersionString(v);
            if (string.IsNullOrEmpty(norm)) return new int[] { 0, 0, 0 };
            string[] tokens = norm.Split('.');
            int[] res = new int[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                int num;
                res[i] = int.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out num) ? num : 0;
            }
            return res;
        }

        public Dictionary<string, object> GetSnapshot()
        {
            lock (_lock)
            {
                var d = new Dictionary<string, object>();
                d["currentVersion"] = CurrentVersion;
                d["latestVersion"] = LatestVersion;
                d["updateAvailable"] = UpdateAvailable;
                d["releaseTitle"] = ReleaseTitle ?? "";
                d["releaseNotes"] = ReleaseNotes ?? "";
                d["releaseUrl"] = string.IsNullOrEmpty(ReleaseHtmlUrl) ? FallbackReleasesPageUrl : ReleaseHtmlUrl;
                d["canAutoInstall"] = UpdateAvailable && !string.IsNullOrEmpty(ZipDownloadUrl) && ZipDownloadUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase);
                d["state"] = State ?? "idle";
                d["message"] = StatusMessage ?? "";
                d["publishedAt"] = PublishedAt ?? "";
                d["lastCheckAgoSec"] = LastCheckUtc == DateTime.MinValue ? -1 : (int)Math.Max(0, (DateTime.UtcNow - LastCheckUtc).TotalSeconds);
                return d;
            }
        }

        public void CheckForUpdatesAsync(bool manualForce)
        {
            if (_disposed || _installingFlag != 0) return;
            lock (_lock)
            {
                if (!manualForce && LastCheckUtc != DateTime.MinValue && (DateTime.UtcNow - LastCheckUtc).TotalMinutes < 10.0) return;
                if (manualForce && LastCheckUtc != DateTime.MinValue && (DateTime.UtcNow - LastCheckUtc).TotalSeconds < 4.0) return;
            }
            if (Interlocked.CompareExchange(ref _checkingFlag, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try { CheckForUpdatesSync(); }
                finally { Interlocked.Exchange(ref _checkingFlag, 0); }
            });
        }

        public Dictionary<string, object> CheckNowBlocking()
        {
            if (_installingFlag != 0) return GetSnapshot();
            lock (_lock)
            {
                if (LastCheckUtc != DateTime.MinValue && (DateTime.UtcNow - LastCheckUtc).TotalSeconds < 3.0)
                    return GetSnapshot();
            }
            if (Interlocked.CompareExchange(ref _checkingFlag, 1, 0) == 0)
            {
                try { CheckForUpdatesSync(); }
                finally { Interlocked.Exchange(ref _checkingFlag, 0); }
            }
            return GetSnapshot();
        }

        private void CheckForUpdatesSync()
        {
            if (_disposed) return;
            lock (_lock)
            {
                if (_installingFlag == 0)
                {
                    State = "checking";
                    StatusMessage = "Checking GitHub for updates...";
                }
            }

            try
            {
                // Re-read local VERSION file in case an in-place update or build updated it
                string localVer = ReadLocalVersion(_projectRoot);

                var req = (HttpWebRequest)WebRequest.Create(LatestReleaseApiUrl);
                req.Method = "GET";
                req.UserAgent = "DiscordTalkboyStudio/" + localVer;
                req.Accept = "application/vnd.github+json";
                req.Timeout = 7000;
                req.ReadWriteTimeout = 7000;

                string json;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    json = sr.ReadToEnd();
                }

                var root = JsonHelper.Deserialize<Dictionary<string, object>>(json);
                if (root == null) throw new Exception("Empty release response");

                string tagName = root.ContainsKey("tag_name") ? Convert.ToString(root["tag_name"]) : "";
                string remoteVer = NormalizeVersionString(tagName);
                if (string.IsNullOrEmpty(remoteVer)) throw new Exception("No release tag found");

                string htmlUrl = root.ContainsKey("html_url") ? Convert.ToString(root["html_url"]) : FallbackReleasesPageUrl;
                string title = root.ContainsKey("name") ? Convert.ToString(root["name"]) : ("v" + remoteVer);
                string body = root.ContainsKey("body") ? Convert.ToString(root["body"]) : "";
                string pubAt = root.ContainsKey("published_at") ? Convert.ToString(root["published_at"]) : "";

                string zipUrl = "";
                string shaUrl = "";
                if (root.ContainsKey("assets") && root["assets"] is ArrayList)
                {
                    var assets = (ArrayList)root["assets"];
                    for (int i = 0; i < assets.Count; i++)
                    {
                        var asset = assets[i] as Dictionary<string, object>;
                        if (asset == null) continue;
                        string aName = asset.ContainsKey("name") ? (Convert.ToString(asset["name"]) ?? "") : "";
                        string aUrl = asset.ContainsKey("browser_download_url") ? (Convert.ToString(asset["browser_download_url"]) ?? "") : "";
                        if (!aUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                        if (aName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            zipUrl = aUrl;
                        else if (aName.EndsWith(".zip.sha256", StringComparison.OrdinalIgnoreCase))
                            shaUrl = aUrl;
                    }
                }

                // Summarize release notes cleanly to a crisp single-line preview for UI tooltip/banner
                string shortNotes = SummarizeNotes(body);
                bool newer = IsNewerVersion(remoteVer, localVer);

                lock (_lock)
                {
                    CurrentVersion = localVer;
                    LatestVersion = remoteVer;
                    UpdateAvailable = newer;
                    ReleaseTitle = title;
                    ReleaseNotes = shortNotes;
                    ReleaseHtmlUrl = htmlUrl;
                    ZipDownloadUrl = zipUrl;
                    Sha256DownloadUrl = shaUrl;
                    PublishedAt = pubAt;
                    LastCheckUtc = DateTime.UtcNow;
                    if (_installingFlag == 0)
                    {
                        State = newer ? "available" : "up_to_date";
                        StatusMessage = newer
                            ? ("Update v" + remoteVer + " is available! (Current: v" + localVer + ")")
                            : ("Up to date (v" + localVer + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    LastCheckUtc = DateTime.UtcNow;
                    if (_installingFlag == 0)
                    {
                        State = UpdateAvailable ? "available" : "idle";
                        StatusMessage = "Update check skipped (" + ex.Message + ")";
                    }
                }
            }
        }

        private static string SummarizeNotes(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string[] lines = raw.Replace("\r", "").Split('\n');
            var kept = new List<string>();
            for (int i = 0; i < lines.Length && kept.Count < 2; i++)
            {
                string ln = lines[i].Trim();
                if (string.IsNullOrEmpty(ln)) continue;
                if (ln.StartsWith("#")) continue;
                if (ln.StartsWith("1. Download") || ln.StartsWith("2. Double-click") || ln.StartsWith("3. Double-click")) continue;
                if (ln.StartsWith("- **For Discord") || ln.StartsWith("- **For CS2")) continue;
                ln = ln.TrimStart('-', '*', ' ').Replace("**", "").Replace("`", "");
                if (ln.Length > 0) kept.Add(ln);
            }
            string joined = string.Join(" • ", kept.ToArray());
            if (joined.Length > 180) joined = joined.Substring(0, 177) + "...";
            return joined;
        }

        public Dictionary<string, object> StartInstallUpdate()
        {
            string zipUrl;
            string shaUrl;
            string targetVer;

            lock (_lock)
            {
                if (!UpdateAvailable || string.IsNullOrEmpty(ZipDownloadUrl))
                {
                    var noUp = GetSnapshot();
                    noUp["ok"] = false;
                    noUp["error"] = "No downloadable update ZIP available.";
                    return noUp;
                }
                if (!ZipDownloadUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var badUrl = GetSnapshot();
                    badUrl["ok"] = false;
                    badUrl["error"] = "Blocked non-official update URL.";
                    return badUrl;
                }
                if (Interlocked.CompareExchange(ref _installingFlag, 1, 0) != 0)
                {
                    var busy = GetSnapshot();
                    busy["ok"] = true;
                    return busy;
                }

                zipUrl = ZipDownloadUrl;
                shaUrl = Sha256DownloadUrl;
                targetVer = LatestVersion;
                State = "downloading";
                StatusMessage = "Downloading Talkboy Studio v" + targetVer + " from GitHub...";
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                DownloadVerifyAndApply(zipUrl, shaUrl, targetVer);
            });

            var snap = GetSnapshot();
            snap["ok"] = true;
            return snap;
        }

        private void DownloadVerifyAndApply(string zipUrl, string shaUrl, string targetVer)
        {
            string stageDir = Path.Combine(_projectRoot, "_update_staging");
            try
            {
                if (Directory.Exists(stageDir))
                {
                    try { Directory.Delete(stageDir, true); } catch { }
                }
                Directory.CreateDirectory(stageDir);

                string zipFile = Path.Combine(stageDir, "update.zip");
                DownloadFileHttps(zipUrl, zipFile, 90000);

                var fi = new FileInfo(zipFile);
                if (!fi.Exists || fi.Length < 100 * 1024)
                    throw new Exception("Downloaded ZIP was incomplete (" + (fi.Exists ? fi.Length.ToString() : "0") + " bytes)");

                // Verify SHA-256 checksum if published alongside the GitHub release asset
                if (!string.IsNullOrEmpty(shaUrl) && shaUrl.StartsWith(AllowedDownloadPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string shaFile = Path.Combine(stageDir, "update.zip.sha256");
                    DownloadFileHttps(shaUrl, shaFile, 15000);
                    string rawSha = (File.ReadAllText(shaFile, Encoding.ASCII) ?? "").Trim();
                    string expectedHash = rawSha.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();
                    if (expectedHash.Length == 64)
                    {
                        string actualHash = ComputeFileSha256(zipFile);
                        if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                            throw new Exception("SHA-256 integrity check failed!");
                    }
                }

                lock (_lock)
                {
                    State = "applying";
                    StatusMessage = "Applying update v" + targetVer + " & restarting Talkboy (2s)...";
                }

                string scriptPath = Path.Combine(stageDir, "apply-update.ps1");
                File.WriteAllText(scriptPath, BuildApplyPowerShellScript(), new UTF8Encoding(false));

                int myPid = Process.GetCurrentProcess().Id;
                string args = string.Format(
                    CultureInfo.InvariantCulture,
                    "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{0}\" -Root \"{1}\" -Stage \"{2}\" -TargetVer \"{3}\" -WaitPid {4}",
                    scriptPath, _projectRoot, stageDir, targetVer, myPid);

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = args,
                    WorkingDirectory = _projectRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);

                // Give HTTP polling 450ms to observe "applying" state before releasing file handles and exiting
                Thread.Sleep(450);
                try { if (_onShutdownForUpdate != null) _onShutdownForUpdate(); } catch { }
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    State = "error";
                    StatusMessage = "Auto-update failed: " + ex.Message;
                }
                Interlocked.Exchange(ref _installingFlag, 0);
            }
        }

        private static void DownloadFileHttps(string url, string destPath, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "DiscordTalkboyStudio-AutoUpdater";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var netStream = resp.GetResponseStream())
            using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buf = new byte[32768];
                int read;
                while ((read = netStream.Read(buf, 0, buf.Length)) > 0)
                    fs.Write(buf, 0, read);
            }
        }

        private static string ComputeFileSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string BuildApplyPowerShellScript()
        {
            return @"param(
    [string]$Root,
    [string]$Stage,
    [string]$TargetVer,
    [int]$WaitPid
)
$ErrorActionPreference = 'Continue'
try { Wait-Process -Id $WaitPid -Timeout 8 -ErrorAction SilentlyContinue } catch {}
Start-Sleep -Milliseconds 400

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = Join-Path $Stage 'update.zip'
$extDir  = Join-Path $Stage 'extracted'
if (Test-Path $extDir) { Remove-Item -LiteralPath $extDir -Recurse -Force -ErrorAction SilentlyContinue }
[System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $extDir)

$srcRoot = Join-Path $extDir 'Discord-Talkboy-Studio'
if (-not (Test-Path (Join-Path $srcRoot 'bin\TalkboyEngine.exe'))) {
    $found = Get-ChildItem -LiteralPath $extDir -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $srcRoot = $found.FullName }
}

function Get-QuickHash([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return '' }
    try { return (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash } catch { return '' }
}

$oldPkgHash = Get-QuickHash (Join-Path $Root 'scripts\ai-voice\package.json')
$newPkgHash = Get-QuickHash (Join-Path $srcRoot 'scripts\ai-voice\package.json')
$oldDaemonHash = (Get-QuickHash (Join-Path $Root 'scripts\ai-voice\ai-daemon.mjs')) + ':' + (Get-QuickHash (Join-Path $Root 'scripts\ai-voice\stt-worker.mjs'))
$newDaemonHash = (Get-QuickHash (Join-Path $srcRoot 'scripts\ai-voice\ai-daemon.mjs')) + ':' + (Get-QuickHash (Join-Path $srcRoot 'scripts\ai-voice\stt-worker.mjs'))

# 1. Copy root files (preserving any personal non-shipped files)
Get-ChildItem -LiteralPath $srcRoot -File -ErrorAction SilentlyContinue | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Root $_.Name) -Force
}
Set-Content -LiteralPath (Join-Path $Root 'VERSION') -Value $TargetVer -Encoding UTF8

# 2. Copy bin\ with retry guard for Windows file-handle release
New-Item -ItemType Directory -Path (Join-Path $Root 'bin') -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $srcRoot 'bin') -File -ErrorAction SilentlyContinue | ForEach-Object {
    $dst = Join-Path $Root ('bin\' + $_.Name)
    for ($r = 1; $r -le 12; $r++) {
        try {
            Copy-Item -LiteralPath $_.FullName -Destination $dst -Force -ErrorAction Stop
            break
        } catch {
            Start-Sleep -Milliseconds 350
        }
    }
}

# 3. Copy lib\ and src\ cleanly
if (Test-Path (Join-Path $srcRoot 'lib')) {
    Copy-Item -Path (Join-Path $srcRoot 'lib\*') -Destination (Join-Path $Root 'lib') -Recurse -Force
}
if (Test-Path (Join-Path $srcRoot 'src')) {
    if (Test-Path (Join-Path $Root 'src\engine')) {
        Get-ChildItem -LiteralPath (Join-Path $Root 'src\engine') -Filter '*.cs' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    }
    Copy-Item -Path (Join-Path $srcRoot 'src\*') -Destination (Join-Path $Root 'src') -Recurse -Force
}

# 4. Copy scripts\ & scripts\ai-voice\ code ONLY (NEVER touch node_modules\ or models\!)
New-Item -ItemType Directory -Path (Join-Path $Root 'scripts\ai-voice') -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $srcRoot 'scripts') -File -ErrorAction SilentlyContinue | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Root ('scripts\' + $_.Name)) -Force
}
if (Test-Path (Join-Path $srcRoot 'scripts\ai-voice')) {
    Get-ChildItem -LiteralPath (Join-Path $srcRoot 'scripts\ai-voice') -File -ErrorAction SilentlyContinue | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Root ('scripts\ai-voice\' + $_.Name)) -Force
    }
}

# 5. Copy config\settings.example.json & shipped default SFX ONLY (NEVER touch settings.json, speakers.json, triggers.json, autoclips, or user clips!)
if (Test-Path (Join-Path $srcRoot 'config\settings.example.json')) {
    New-Item -ItemType Directory -Path (Join-Path $Root 'config') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $srcRoot 'config\settings.example.json') -Destination (Join-Path $Root 'config\settings.example.json') -Force
}
if (Test-Path (Join-Path $srcRoot 'assets\sounds')) {
    New-Item -ItemType Directory -Path (Join-Path $Root 'assets\sounds') -Force | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $srcRoot 'assets\sounds') -File -ErrorAction SilentlyContinue | ForEach-Object {
        $dstSnd = Join-Path $Root ('assets\sounds\' + $_.Name)
        if (-not (Test-Path -LiteralPath $dstSnd)) {
            Copy-Item -LiteralPath $_.FullName -Destination $dstSnd -Force
        }
    }
}

Get-ChildItem -LiteralPath (Join-Path $Root 'bin') -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue

# 6. If package.json changed, run npm install; if ai-daemon.mjs changed, recycle ai-daemon so watchdog starts new code!
if ($newPkgHash -and ($oldPkgHash -ne $newPkgHash)) {
    $npm = 'C:\Program Files\nodejs\npm.cmd'
    if (-not (Test-Path $npm)) { $npm = Join-Path $env:LOCALAPPDATA 'Programs\nodejs\npm.cmd' }
    if (-not (Test-Path $npm)) { $npm = 'npm.cmd' }
    Push-Location (Join-Path $Root 'scripts\ai-voice')
    try { & $npm install --no-audit --no-fund } catch {}
    Pop-Location
}
if ($oldDaemonHash -ne $newDaemonHash) {
    Get-CimInstance Win32_Process -Filter ""Name = 'node.exe'"" -ErrorAction SilentlyContinue | Where-Object {
        $_.CommandLine -match 'ai-daemon\.mjs|stt-worker\.mjs'
    } | ForEach-Object {
        try { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } catch {}
    }
}

# 7. Relaunch updated TalkboyEngine.exe hidden & remove staging folder
Start-Process -FilePath (Join-Path $Root 'bin\TalkboyEngine.exe') -WorkingDirectory $Root -WindowStyle Hidden
Start-Sleep -Seconds 1
Remove-Item -LiteralPath $Stage -Recurse -Force -ErrorAction SilentlyContinue
";
        }

        public void Dispose()
        {
            _disposed = true;
            try
            {
                if (_pollTimer != null)
                {
                    _pollTimer.Dispose();
                    _pollTimer = null;
                }
            }
            catch { }
        }
    }
}
