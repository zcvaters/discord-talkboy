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
        private string _installedAutoexecDir = "";
        private DateTime _lastFiredUtc = DateTime.MinValue;
        private DateTime _lastAutoSendUtc = DateTime.MinValue;
        private DateTime _pendingFocusFireUntilUtc = DateTime.MinValue;
        private volatile bool _hasPendingFocusFire = false;
        private volatile bool _disposed = false;

        // Rotating queue of recent quotes + dedup history + deferred safe-window slot (post-death / freezetime)
        private readonly List<string> _recentSentNormalized = new List<string>();
        private readonly List<string[]> _quoteQueue = new List<string[]>(); // [rawQuote, speaker, channel, style, mapName]
        private int _queueCycleIdx = 0;
        private string[] _deferredSafeItem = null; // [cmd, formattedMsg, rawNorm]
        private DateTime _deferredSafeUntilUtc = DateTime.MinValue;

        public int AutoSendCooldownSec = 14;
        public string LastFormattedLine = "";
        public string LastSentTime = "";
        public string LastSkipReason = "";
        public int SentCount = 0;
        public int FilteredCount = 0;

        private static readonly HashSet<string> FillerExactQuotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "oh god", "oh wait", "my bad", "my my bad", "i don't know", "i dont know", "idk",
            "there you go", "there you go yeah", "yeah", "yes", "no", "ok", "okay", "wait",
            "what", "huh", "nice", "good", "bro", "dude", "man", "yo", "hey", "hello",
            "bye", "thanks", "thank you", "haha", "hahaha", "hehe", "hehehe", "lol", "lmao",
            "oh", "uh", "um", "hmm", "oops", "welp", "damn", "bruh", "whoa", "wow"
        };

        private static readonly HashSet<string> DanglingTailWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "to", "of", "and", "or", "but", "if", "in", "on", "at", "for",
            "with", "was", "is", "are", "were", "that", "this", "because", "so", "like", "just"
        };

        private static readonly string[] HighImpactShortPhrases = new string[]
        {
            "door stuck", "holy shit", "what the hell", "what the fuck", "no shot", "no way",
            "shut up", "one hp", "team flash", "nice flash", "rush b", "my eyes", "vote kick",
            "press f1", "are you blind", "clip that", "be for real", "oh my god", "i'm dead",
            "im dead", "fake defuse", "no kit", "good luck", "nice whiff", "wide swing",
            "nice aim", "you're trolling", "youre trolling", "why you mad", "drop avp", "drop awp"
        };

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
                string autoPath = Path.Combine(cfgDir, "autoexec.cfg");
                string chatPath = Path.Combine(cfgDir, "talkboy_chat.cfg");
                if (string.Equals(_installedAutoexecDir, cfgDir, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(autoPath) && File.Exists(chatPath))
                {
                    return true;
                }

                try
                {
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

                    _installedAutoexecDir = cfgDir;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        // Collapses exact back-to-back STT loop repeats ("I don't want to hear it anymore. I don't want to hear it anymore.")
        public static string CollapseDuplicateLoop(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string s = text.Trim();
            Match m = Regex.Match(s, @"^(.{10,}?)[.!?]?\s+\1[.!?]?$", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Trim() + (s.EndsWith("?") ? "?" : (s.EndsWith("!") ? "!" : "."));
            // Also collapse repeated 3+ word halves separated by punctuation
            string[] parts = Regex.Split(s, @"(?<=[.!?])\s+");
            if (parts.Length >= 2)
            {
                var dedup = new List<string>();
                for (int i = 0; i < parts.Length; i++)
                {
                    string p = parts[i].Trim();
                    if (string.IsNullOrEmpty(p)) continue;
                    string norm = NormalizeAlpha(p);
                    if (dedup.Count > 0 && norm.Length >= 8 && string.Equals(NormalizeAlpha(dedup[dedup.Count - 1]), norm, StringComparison.Ordinal))
                        continue;
                    dedup.Add(p);
                }
                if (dedup.Count > 0 && dedup.Count < parts.Length) return string.Join(" ", dedup.ToArray());
            }
            return s;
        }

        public static string CleanQuoteText(string rawQuote)
        {
            string clean = (rawQuote ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            clean = clean.Replace("\"", "'").Replace(";", ",").Trim();
            while (clean.Contains("  ")) clean = clean.Replace("  ", " ");
            clean = CollapseDuplicateLoop(clean);
            clean = clean.Trim().TrimEnd(',', '-', '—');
            return clean.Trim();
        }

        private static string NormalizeAlpha(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool lastSpace = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c) || c == '\'')
                {
                    sb.Append(char.ToLowerInvariant(c));
                    lastSpace = false;
                }
                else if (char.IsWhiteSpace(c) && !lastSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            return sb.ToString().Trim();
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

        // Strict comedy filter for AUTO-leaking (manual Ctrl+Alt+T / CS Chat bypasses this!).
        // Blocks laugh-only spam, generic filler ("oh wait", "my bad"), clipped fragments ("Straight off, I was"),
        // and obvious garbled 1-letter STT glitches so every CS2 [ALL] leak actually lands a laugh.
        public static bool IsWorthyAutoLeakQuote(string rawQuote, out string reasonOut)
        {
            reasonOut = "";
            if (!IsSpokenVerbalQuote(rawQuote)) { reasonOut = "non-verbal"; return false; }

            string clean = CleanQuoteText(rawQuote);
            string norm = NormalizeAlpha(clean);
            if (norm.Length < 6) { reasonOut = "too short"; return false; }

            // Reject pure laughter strings ("hehehehe", "ha ha ha ha")
            string compact = norm.Replace(" ", "");
            if (Regex.IsMatch(compact, "^(ha|he|hi|ah|oh|uh|um|hm)+$")) { reasonOut = "laugh/filler only"; return false; }
            if (FillerExactQuotes.Contains(norm)) { reasonOut = "filler quote"; return false; }

            string[] words = norm.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) { reasonOut = "empty"; return false; }

            bool hasHighImpact = false;
            for (int i = 0; i < HighImpactShortPhrases.Length; i++)
            {
                if (norm.Contains(HighImpactShortPhrases[i])) { hasHighImpact = true; break; }
            }

            if (words.Length < 3 && !hasHighImpact) { reasonOut = "too short (<3 words)"; return false; }

            // Reject clipped mid-sentence endings like "Straight off, I was"
            if (words.Length <= 4 && !hasHighImpact && DanglingTailWords.Contains(words[words.Length - 1]))
            {
                reasonOut = "clipped fragment";
                return false;
            }

            // Reject garbled short contractions like "i't" when no high-impact phrase rescues it
            if (Regex.IsMatch(norm, @"\bi't\b|\bd't\b|\bw't\b")) { reasonOut = "garbled STT"; return false; }

            // Reject excessive single-word spam (e.g. "oh oh oh oh")
            var unique = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
            if (words.Length >= 3 && unique.Count == 1) { reasonOut = "repeated word"; return false; }

            return true;
        }

        // Sanitizes & formats a Discord quote for Source 2's `.cfg` tokenizer:
        // Strips ASCII `"`, `;`, `\r`, `\n` (which break Source 2 cfg strings).
        public static string FormatChatMessage(string rawQuote, string speakerLabel, string style, string mapPretty = "")
        {
            string clean = CleanQuoteText(rawQuote);
            if (string.IsNullOrEmpty(clean)) return "";

            string spk = (speakerLabel ?? "").Replace("\r", "").Replace("\n", "").Replace("\"", "'").Replace(";", "").Trim();
            bool hasCustomName = !string.IsNullOrEmpty(spk) &&
                                 !string.Equals(spk, "You", StringComparison.OrdinalIgnoreCase) &&
                                 !spk.StartsWith("Homie #", StringComparison.OrdinalIgnoreCase);

            string st = (style ?? "discord").Trim().ToLowerInvariant();
            string msg = BuildFormattedString(clean, spk, hasCustomName, st, mapPretty);

            // Keep UTF-8 byte length safely under Source 2's 220-byte say payload ceiling
            while (Encoding.UTF8.GetByteCount(msg) > 188 && clean.Length > 16)
            {
                clean = clean.Substring(0, clean.Length - 6).TrimEnd() + "...";
                msg = BuildFormattedString(clean, spk, hasCustomName, st, mapPretty);
            }
            return msg;
        }

        private static string BuildFormattedString(string clean, string spk, bool hasCustomName, string st, string mapPretty)
        {
            if (st == "raw") return clean;
            if (st == "attribution" || st == "receipt")
                return "'" + clean + "' - " + (hasCustomName ? spk : "guy in Discord");
            if (st == "radio")
            {
                string who = hasCustomName ? spk : "COMMS";
                string loc = !string.IsNullOrEmpty(mapPretty) ? (" @ " + mapPretty) : "";
                return string.Format("(DISCORD) {0}{1}: '{2}'", who, loc, clean);
            }
            if (st == "caught")
            {
                return hasCustomName
                    ? string.Format("[4K] {0}: '{1}'", spk, clean)
                    : string.Format("[CAUGHT IN 4K] '{0}'", clean);
            }
            if (st == "metaglasses" || st == "slop")
            {
                string who = hasCustomName ? spk : "bro";
                int pick = Math.Abs(clean.GetHashCode()) % 4;
                if (pick == 0) return string.Format("POV: [Meta Glasses] {0}: '{1}' (CLIPPED IN 4K)", who, clean);
                if (pick == 1) return string.Format("HEY META CLIP THAT -> {0}: '{1}' [POV]", who, clean);
                if (pick == 2) return string.Format("[RAY-BAN META POV] '{0}' - {1} (VIRAL)", clean, who);
                return string.Format("POV: my Meta Glasses just caught {0} yelling '{1}'", who, clean);
            }
            return hasCustomName
                ? string.Format("[Discord] {0}: '{1}'", spk, clean)
                : string.Format("[Discord]: '{0}'", clean);
        }

        // Backward-compatible overload
        public bool StageAndSendQuote(string rawQuote, string speakerLabel, string channel, string style, bool allowQueueForFocus, out string statusOut)
        {
            return StageAndSendQuote(rawQuote, speakerLabel, channel, style, allowQueueForFocus, false, false, true, "", out statusOut);
        }

        // Stages `talkboy_chat.cfg` and either fires F8 immediately if CS2 is focused, defers until death/freezetime
        // when `deferIfUnsafe` is true, or arms auto-fire when CS2 regains focus!
        public bool StageAndSendQuote(
            string rawQuote,
            string speakerLabel,
            string channel,
            string style,
            bool allowQueueForFocus,
            bool isAuto,
            bool applySmartFilter,
            bool safeToChatNow,
            string mapPretty,
            out string statusOut)
        {
            statusOut = "";
            string cfgDir = ResolveCs2CfgDir();
            if (string.IsNullOrEmpty(cfgDir))
            {
                statusOut = "CS2 cfg folder not found — launch Counter-Strike 2 first!";
                return false;
            }

            if (isAuto && applySmartFilter)
            {
                string skipWhy;
                if (!IsWorthyAutoLeakQuote(rawQuote, out skipWhy))
                {
                    lock (_lock) { FilteredCount++; LastSkipReason = skipWhy; }
                    statusOut = "Skipped weak CS2 leak (" + skipWhy + ")";
                    return false;
                }
            }

            string cleanNorm = NormalizeAlpha(CleanQuoteText(rawQuote));
            if (string.IsNullOrEmpty(cleanNorm))
            {
                statusOut = "Quote was empty — wait for a spoken Discord phrase first!";
                return false;
            }

            if (isAuto)
            {
                lock (_lock)
                {
                    if (_recentSentNormalized.Contains(cleanNorm))
                    {
                        FilteredCount++;
                        LastSkipReason = "duplicate";
                        statusOut = "Skipped duplicate CS2 quote.";
                        return false;
                    }
                    int cd = Math.Max(3, Math.Min(90, AutoSendCooldownSec));
                    double sinceAuto = (DateTime.UtcNow - _lastAutoSendUtc).TotalSeconds;
                    if (sinceAuto < cd)
                    {
                        // Still push to the manual queue so user can tap next-quote or Ctrl+Alt+T!
                        PushQueueLocked(rawQuote, speakerLabel, channel, style, mapPretty);
                        LastSkipReason = string.Format("cooldown ({0:0}s)", cd - sinceAuto);
                        statusOut = string.Format("Queued for CS2 chat (cooldown {0:0}s): {1}", cd - sinceAuto, CleanQuoteText(rawQuote));
                        return false;
                    }
                }
            }

            EnsureAutoexecBindsInstalled();

            string msg = FormatChatMessage(rawQuote, speakerLabel, style, mapPretty);
            if (string.IsNullOrEmpty(msg))
            {
                statusOut = "Quote was empty — wait for a spoken Discord phrase first!";
                return false;
            }

            string cmd = string.Equals(channel, "team", StringComparison.OrdinalIgnoreCase) ? "say_team" : "say";
            string cfgLine = string.Format("{0} \"{1}\"\r\n", cmd, msg);
            string chatPath = Path.Combine(cfgDir, "talkboy_chat.cfg");
            string chanTag = (cmd == "say_team") ? "CS2 [TEAM]" : "CS2 [ALL]";

            // Write talkboy_chat.cfg immediately so manual `=` / `F8` ALWAYS has the latest quote ready!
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

                PushQueueLocked(rawQuote, speakerLabel, channel, style, mapPretty);
                LastFormattedLine = msg;
                LastSentTime = DateTime.Now.ToString("HH:mm:ss");
                LastSkipReason = "";
                if (isAuto) _lastAutoSendUtc = DateTime.UtcNow;
                _recentSentNormalized.Add(cleanNorm);
                while (_recentSentNormalized.Count > 8) _recentSentNormalized.RemoveAt(0);
                SentCount++;
            }

            // Smart Timing: if alive mid-round and caller requested safe-window deferral, hold auto F8 tap until death/freezetime!
            if (isAuto && !safeToChatNow)
            {
                lock (_lock)
                {
                    _deferredSafeItem = new string[] { cmd, msg, cleanNorm };
                    _deferredSafeUntilUtc = DateTime.UtcNow.AddSeconds(65);
                }
                statusOut = string.Format("ARMED FOR DEATH/FREEZE -> {0}: {1}", chanTag, msg);
                return true;
            }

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

        // Flushes any auto-leak quote that waited for death / round-end / freezetime!
        public bool FlushPendingSafeQuote(out string statusOut)
        {
            statusOut = "";
            string[] item = null;
            lock (_lock)
            {
                if (_deferredSafeItem == null) return false;
                if (DateTime.UtcNow > _deferredSafeUntilUtc) { _deferredSafeItem = null; return false; }
                item = _deferredSafeItem;
                _deferredSafeItem = null;
            }

            string cfgDir = ResolveCs2CfgDir();
            if (string.IsNullOrEmpty(cfgDir)) return false;

            string chatPath = Path.Combine(cfgDir, "talkboy_chat.cfg");
            string cfgLine = string.Format("{0} \"{1}\"\r\n", item[0], item[1]);
            try
            {
                string tmp = chatPath + ".tmp";
                File.WriteAllText(tmp, cfgLine, new UTF8Encoding(false));
                File.Copy(tmp, chatPath, true);
                try { File.Delete(tmp); } catch { }
            }
            catch { return false; }

            string chanTag = (item[0] == "say_team") ? "CS2 [TEAM]" : "CS2 [ALL]";
            if (IsCs2ForegroundWindow())
            {
                ThreadPool.QueueUserWorkItem(delegate { FireF8TapSafe(true); });
                statusOut = string.Format("SAFE-WINDOW LEAK TO {0}: {1}", chanTag, item[1]);
            }
            else
            {
                lock (_lock)
                {
                    _pendingFocusFireUntilUtc = DateTime.UtcNow.AddSeconds(18);
                    _hasPendingFocusFire = true;
                }
                statusOut = string.Format("SAFE-WINDOW STAGED {0}: {1}", chanTag, item[1]);
            }
            return true;
        }

        // Cycles through the last 8 captured Discord quotes and sends the next one to CS2 chat
        public bool SendNextQueuedQuote(string channelOverride, string styleOverride, string mapPretty, out string statusOut)
        {
            statusOut = "";
            string[] picked = null;
            lock (_lock)
            {
                if (_quoteQueue.Count == 0)
                {
                    statusOut = "Quote queue is empty — wait for a Discord quote first!";
                    return false;
                }
                if (_queueCycleIdx >= _quoteQueue.Count) _queueCycleIdx = 0;
                picked = _quoteQueue[_queueCycleIdx];
                _queueCycleIdx = (_queueCycleIdx + 1) % _quoteQueue.Count;
            }

            string ch = !string.IsNullOrEmpty(channelOverride) ? channelOverride : picked[2];
            string st = !string.IsNullOrEmpty(styleOverride) ? styleOverride : picked[3];
            string mp = !string.IsNullOrEmpty(mapPretty) ? mapPretty : picked[4];
            return StageAndSendQuote(picked[0], picked[1], ch, st, true, false, false, true, mp, out statusOut);
        }

        private void PushQueueLocked(string rawQuote, string speaker, string channel, string style, string mapPretty)
        {
            string norm = NormalizeAlpha(CleanQuoteText(rawQuote));
            for (int i = 0; i < _quoteQueue.Count; i++)
            {
                if (NormalizeAlpha(CleanQuoteText(_quoteQueue[i][0])) == norm) return;
            }
            _quoteQueue.Insert(0, new string[] { rawQuote ?? "", speaker ?? "", channel ?? "all", style ?? "raw", mapPretty ?? "" });
            while (_quoteQueue.Count > 8) _quoteQueue.RemoveAt(_quoteQueue.Count - 1);
            _queueCycleIdx = Math.Min(_queueCycleIdx, Math.Max(0, _quoteQueue.Count - 1));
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
                        bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                        if (!ctrlDown && !altDown && !shiftDown) break;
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
            lock (_lock)
            {
                d["autoexecReady"] = !string.IsNullOrEmpty(_installedAutoexecDir);
                d["queueCount"] = _quoteQueue.Count;
                d["hasDeferredSafe"] = _deferredSafeItem != null;
                d["filteredCount"] = FilteredCount;
                d["lastSkipReason"] = LastSkipReason ?? "";
                d["cooldownSec"] = AutoSendCooldownSec;
            }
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
