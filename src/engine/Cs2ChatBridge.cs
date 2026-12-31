using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace DiscordTalkboy
{
    // Zero-Movement-Freeze Discord-to-CS2 Live Text Chat Bridge.
    // Writes sanitized Source 2 `say` / `say_team` commands to `<CS2>\game\csgo\cfg\talkboy_chat.cfg`,
    // installs `bind "F8" "exec talkboy_chat"` + `bind "=" "exec talkboy_chat"` into `autoexec.cfg`,
    // and automatically taps F8 via Win32 scan-code SendInput whenever `cs2.exe` is the foreground window
    // (or queues the tap for up to 18s until the player alt-tabs back into CS2!).
    public class Cs2ChatBridge : IDisposable
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;
        private const ushort VK_F8 = 0x77;
        private const ushort SCANCODE_F8 = 0x42;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12; // Alt
        private const int VK_SHIFT = 0x10;

        private readonly object _lock = new object();
        private System.Threading.Timer _focusTimer;
        private string _cachedCfgDir = "";
        private bool _autoexecInstalled = false;
        private DateTime _lastFiredUtc = DateTime.MinValue;
        private DateTime _pendingFocusFireUntilUtc = DateTime.MinValue;
        private volatile bool _hasPendingFocusFire = false;
        private volatile bool _disposed = false;

        public string LastFormattedLine = "";
        public string LastSentTime = "";
        public int SentCount = 0;

        public Cs2ChatBridge()
        {
            try
            {
                EnsureAutoexecBindsInstalled();
            }
            catch { }
            _focusTimer = new System.Threading.Timer(FocusWatchTick, null, 300, 250);
        }

        public string ResolveCs2CfgDir()
        {
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(_cachedCfgDir) && Directory.Exists(_cachedCfgDir))
                    return _cachedCfgDir;

                // 1. Check live running cs2.exe executable path
                Process[] procs = null;
                try
                {
                    procs = Process.GetProcessesByName("cs2");
                    for (int i = 0; i < procs.Length; i++)
                    {
                        try
                        {
                            string exe = procs[i].MainModule.FileName;
                            if (!string.IsNullOrEmpty(exe))
                            {
                                // ...\game\bin\win64\cs2.exe -> ...\game\csgo\cfg
                                DirectoryInfo binWin64 = Directory.GetParent(exe);
                                DirectoryInfo bin = binWin64 != null ? binWin64.Parent : null;
                                DirectoryInfo gameDir = bin != null ? bin.Parent : null;
                                if (gameDir != null)
                                {
                                    string candidate = Path.Combine(gameDir.FullName, "csgo", "cfg");
                                    if (Directory.Exists(candidate))
                                    {
                                        _cachedCfgDir = candidate;
                                        return _cachedCfgDir;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                finally
                {
                    if (procs != null)
                        for (int i = 0; i < procs.Length; i++) { try { procs[i].Dispose(); } catch { } }
                }

                // 2. Fallback: Check Steam Registry & libraryfolders.vdf
                try
                {
                    string steamPath = "";
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    {
                        if (key != null) steamPath = Convert.ToString(key.GetValue("SteamPath")) ?? "";
                    }
                    if (!string.IsNullOrEmpty(steamPath))
                    {
                        string baseSteam = steamPath.Replace('/', '\\').TrimEnd('\\');
                        var roots = new List<string> { baseSteam };
                        string vdf = Path.Combine(baseSteam, "steamapps", "libraryfolders.vdf");
                        if (File.Exists(vdf))
                        {
                            string raw = File.ReadAllText(vdf);
                            foreach (Match m in Regex.Matches(raw, "\"path\"\\s+\"([^\"]+)\""))
                            {
                                string p = m.Groups[1].Value.Replace("\\\\", "\\");
                                if (!roots.Contains(p)) roots.Add(p);
                            }
                        }
                        foreach (var r in roots)
                        {
                            string cand = Path.Combine(r, "steamapps", "common", "Counter-Strike Global Offensive", "game", "csgo", "cfg");
                            if (Directory.Exists(cand))
                            {
                                _cachedCfgDir = cand;
                                return _cachedCfgDir;
                            }
                        }
                    }
                }
                catch { }

                string defPath = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\cfg";
                if (Directory.Exists(defPath))
                {
                    _cachedCfgDir = defPath;
                    return _cachedCfgDir;
                }
                return "";
            }
        }

        public bool EnsureAutoexecBindsInstalled()
        {
            string cfgDir = ResolveCs2CfgDir();
            if (string.IsNullOrEmpty(cfgDir)) return false;

            lock (_lock)
            {
                try
                {
                    string autoPath = Path.Combine(cfgDir, "autoexec.cfg");
                    string chatPath = Path.Combine(cfgDir, "talkboy_chat.cfg");

                    if (!File.Exists(chatPath))
                    {
                        File.WriteAllText(chatPath, "// Talkboy live Discord quote slot\r\n", new UTF8Encoding(false));
                    }

                    string bindBlock =
                        "\r\n// --- Talkboy Discord-to-CS2 Live Quote Chat Bridge ---\r\n" +
                        "bind \"F8\" \"exec talkboy_chat\"\r\n" +
                        "bind \"=\" \"exec talkboy_chat\"\r\n";

                    if (File.Exists(autoPath))
                    {
                        string existing = File.ReadAllText(autoPath, Encoding.UTF8);
                        if (existing.IndexOf("exec talkboy_chat", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            int hwIdx = existing.IndexOf("host_writeconfig", StringComparison.OrdinalIgnoreCase);
                            string updated;
                            if (hwIdx >= 0)
                            {
                                updated = existing.Substring(0, hwIdx) + bindBlock + "\r\n" + existing.Substring(hwIdx);
                            }
                            else
                            {
                                updated = existing.TrimEnd() + "\r\n" + bindBlock + "\r\nhost_writeconfig\r\n";
                            }
                            File.WriteAllText(autoPath, updated, new UTF8Encoding(false));
                        }
                    }
                    else
                    {
                        File.WriteAllText(autoPath, bindBlock.TrimStart() + "\r\nhost_writeconfig\r\n", new UTF8Encoding(false));
                    }

                    _autoexecInstalled = true;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool IsSpokenVerbalQuote(string rawQuote)
        {
            if (string.IsNullOrWhiteSpace(rawQuote)) return false;
            string t = rawQuote.Trim();
            if (t.StartsWith("Wheeze Laugh", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Loud Moment", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("[", StringComparison.OrdinalIgnoreCase))
                return false;
            int letters = 0;
            for (int i = 0; i < t.Length; i++) if (char.IsLetter(t[i])) letters++;
            return letters >= 2;
        }

        // Sanitizes & formats a Discord quote for Source 2's `.cfg` tokenizer:
        // Strips ASCII `"`, `;`, `\r`, `\n` (which break Source 2 cfg strings) and wraps with crisp Unicode curly quotes `“...”`!
        public static string FormatChatMessage(string rawQuote, string speakerLabel, string style)
        {
            string clean = (rawQuote ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            clean = clean.Replace("\"", "'").Replace(";", ",").Trim();
            while (clean.Contains("  ")) clean = clean.Replace("  ", " ");
            if (string.IsNullOrEmpty(clean)) return "";

            string spk = (speakerLabel ?? "").Replace("\r", "").Replace("\n", "").Replace("\"", "'").Replace(";", "").Trim();
            bool hasCustomName = !string.IsNullOrEmpty(spk) &&
                                 !string.Equals(spk, "You", StringComparison.OrdinalIgnoreCase) &&
                                 !spk.StartsWith("Homie #", StringComparison.OrdinalIgnoreCase);

            string st = (style ?? "discord").Trim().ToLowerInvariant();
            string msg;
            if (st == "raw")
            {
                msg = clean;
            }
            else if (st == "attribution" || st == "receipt")
            {
                string who = hasCustomName ? spk : "teammate in Discord";
                msg = "'" + clean + "' - " + who;
            }
            else // "discord"
            {
                msg = hasCustomName
                    ? string.Format("[Discord] {0}: '{1}'", spk, clean)
                    : string.Format("[Discord]: '{0}'", clean);
            }

            // Keep UTF-8 byte length safely under Source 2's 220-byte say payload ceiling
            while (Encoding.UTF8.GetByteCount(msg) > 188 && clean.Length > 16)
            {
                clean = clean.Substring(0, clean.Length - 6).TrimEnd() + "...";
                if (st == "raw") msg = clean;
                else if (st == "attribution" || st == "receipt")
                    msg = "'" + clean + "' - " + (hasCustomName ? spk : "Discord");
                else
                    msg = hasCustomName ? string.Format("[Discord] {0}: '{1}'", spk, clean) : string.Format("[Discord]: '{0}'", clean);
            }
            return msg;
        }

        // Stages `talkboy_chat.cfg` and either fires F8 immediately if CS2 is focused, or arms auto-fire when CS2 regains focus!
        public bool StageAndSendQuote(string rawQuote, string speakerLabel, string channel, string style, bool allowQueueForFocus, out string statusOut)
        {
            statusOut = "";
            string cfgDir = ResolveCs2CfgDir();
            if (string.IsNullOrEmpty(cfgDir))
            {
                statusOut = "CS2 cfg folder not found — launch Counter-Strike 2 first!";
                return false;
            }

            EnsureAutoexecBindsInstalled();

            string msg = FormatChatMessage(rawQuote, speakerLabel, style);
            if (string.IsNullOrEmpty(msg))
            {
                statusOut = "Quote was empty — wait for a spoken Discord phrase first!";
                return false;
            }

            string cmd = string.Equals(channel, "team", StringComparison.OrdinalIgnoreCase) ? "say_team" : "say";
            string cfgLine = string.Format("{0} \"{1}\"\r\n", cmd, msg);
            string chatPath = Path.Combine(cfgDir, "talkboy_chat.cfg");

            lock (_lock)
            {
                try
                {
                    string tmp = chatPath + ".tmp";
                    File.WriteAllText(tmp, cfgLine, new UTF8Encoding(false));
                    File.Copy(tmp, chatPath, true);
                    try { File.Delete(tmp); } catch { }
                }
                catch (Exception ex)
                {
                    statusOut = "CS2 cfg write error: " + ex.Message;
                    return false;
                }

                LastFormattedLine = msg;
                LastSentTime = DateTime.Now.ToString("HH:mm:ss");
                SentCount++;
            }

            string chanTag = (cmd == "say_team") ? "CS2 [TEAM]" : "CS2 [ALL]";

            if (IsCs2ForegroundWindow())
            {
                _hasPendingFocusFire = false;
                ThreadPool.QueueUserWorkItem(delegate { FireF8TapSafe(false); });
                statusOut = string.Format("SENT TO {0} CHAT: {1}", chanTag, msg);
                return true;
            }
            else if (allowQueueForFocus && IsCs2ProcessRunning())
            {
                lock (_lock)
                {
                    _pendingFocusFireUntilUtc = DateTime.UtcNow.AddSeconds(18);
                    _hasPendingFocusFire = true;
                }
                statusOut = string.Format("STAGED FOR {0} CHAT (auto-posts when you click into CS2, or tap = / F8): {1}", chanTag, msg);
                return true;
            }
            else
            {
                statusOut = string.Format("LOADED {0} BIND (tap = or F8 in CS2): {1}", chanTag, msg);
                return true;
            }
        }

        private void FocusWatchTick(object state)
        {
            if (_disposed || !_hasPendingFocusFire) return;
            try
            {
                lock (_lock)
                {
                    if (!_hasPendingFocusFire) return;
                    if (DateTime.UtcNow > _pendingFocusFireUntilUtc)
                    {
                        _hasPendingFocusFire = false;
                        return;
                    }
                }

                if (IsCs2ForegroundWindow())
                {
                    lock (_lock)
                    {
                        if (!_hasPendingFocusFire) return;
                        _hasPendingFocusFire = false;
                    }
                    // Brief 420ms settle delay after alt-tabbing back into CS2 so Source 2 input focus is active
                    Thread.Sleep(420);
                    if (IsCs2ForegroundWindow())
                    {
                        FireF8TapSafe(true);
                    }
                }
            }
            catch { }
        }

        private void FireF8TapSafe(bool alreadySettled)
        {
            try
            {
                // Wait up to 450ms for Ctrl/Alt/Shift modifiers to lift (e.g. right after pressing Ctrl+Alt+T!)
                if (!alreadySettled)
                {
                    for (int i = 0; i < 25; i++)
                    {
                        bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                        bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
                        if (!ctrlDown && !altDown) break;
                        Thread.Sleep(18);
                    }
                }

                lock (_lock)
                {
                    double sinceLast = (DateTime.UtcNow - _lastFiredUtc).TotalSeconds;
                    if (sinceLast < 1.6)
                    {
                        int waitMs = (int)((1.6 - sinceLast) * 1000);
                        if (waitMs > 0 && waitMs <= 1600) Thread.Sleep(waitMs);
                    }
                    if (!IsCs2ForegroundWindow()) return;
                    _lastFiredUtc = DateTime.UtcNow;
                }

                INPUT[] down = new INPUT[1];
                down[0].type = INPUT_KEYBOARD;
                down[0].U.ki.wVk = VK_F8;
                down[0].U.ki.wScan = SCANCODE_F8;
                down[0].U.ki.dwFlags = KEYEVENTF_SCANCODE;

                SendInput(1, down, Marshal.SizeOf(typeof(INPUT)));
                Thread.Sleep(28);

                INPUT[] up = new INPUT[1];
                up[0].type = INPUT_KEYBOARD;
                up[0].U.ki.wVk = VK_F8;
                up[0].U.ki.wScan = SCANCODE_F8;
                up[0].U.ki.dwFlags = KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP;

                SendInput(1, up, Marshal.SizeOf(typeof(INPUT)));
            }
            catch { }
        }

        public static bool IsCs2ForegroundWindow()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                if (pid == 0) return false;
                using (var p = Process.GetProcessById((int)pid))
                {
                    return string.Equals(p.ProcessName, "cs2", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static bool IsCs2ProcessRunning()
        {
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName("cs2");
                return procs != null && procs.Length > 0;
            }
            catch { return false; }
            finally
            {
                if (procs != null)
                    for (int i = 0; i < procs.Length; i++) { try { procs[i].Dispose(); } catch { } }
            }
        }

        public Dictionary<string, object> GetSnapshot()
        {
            string dir = ResolveCs2CfgDir();
            var d = new Dictionary<string, object>();
            d["ok"] = !string.IsNullOrEmpty(dir);
            d["cfgDir"] = dir;
            d["autoexecReady"] = _autoexecInstalled;
            d["cs2Running"] = IsCs2ProcessRunning();
            d["lastLine"] = LastFormattedLine ?? "";
            d["lastTime"] = LastSentTime ?? "";
            d["sentCount"] = SentCount;
            return d;
        }

        public void Dispose()
        {
            _disposed = true;
            try
            {
                if (_focusTimer != null)
                {
                    using (var done = new ManualResetEvent(false))
                    {
                        _focusTimer.Dispose(done);
                        done.WaitOne(800);
                    }
                    _focusTimer = null;
                }
            }
            catch { }
        }
    }
}
