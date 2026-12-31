using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using NAudio.CoreAudioApi;

namespace DiscordTalkboy
{
    public class HotkeyWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_NOREPEAT = 0x4000;
        private readonly TalkboyAudioCore _audio;
        private readonly List<int> _ids = new List<int>();

        public HotkeyWindow(TalkboyAudioCore audio)
        {
            _audio = audio;
            CreateHandle(new CreateParams());
            Reg(1, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D1);
            Reg(2, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D2);
            Reg(3, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D3);
            Reg(4, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D4);
            Reg(5, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D5);
            Reg(6, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.R);
            Reg(7, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.P);
            Reg(8, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.X); // Panic Stop (bare F9 removed so games/IDEs keep F9!)
            Reg(10, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Q);
            Reg(11, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.W);
            Reg(12, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.B);
            Reg(13, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.L);
            Reg(14, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.M);
            Reg(15, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.G); // Instant Mocking SpongeBob Real-Voice Replay!
            Reg(16, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.E); // Instant Caught-in-4K Hard Cut + Scratch + Boom!
            Reg(17, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.C); // Instant Unnecessary Censorship Dirty Bleep!
            Reg(18, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.S); // Instant "Whatcha Say" 5-Part Tragedy Choir!
            Reg(19, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.H); // Instant HuggingFace MiniLM Real-Voice Squad Clapback!
            Reg(20, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D); // Instant TikTok Brainrot Stutter-Drop-Choir Hyper-Edit!
            Reg(21, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.J); // Instant Ghost Discord Crossed-VC Stranger Invader!
            Reg(22, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.K); // Instant Active-Game Lore Comms Roast (CS2 / Deadlock / Halo / etc.)!
            Reg(23, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.T); // Instant Leak Last Discord Quote Straight Into CS2 [ALL] Chat!
            Reg(24, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.U); // Instant ULTRA META GLASSES HYPE SLOP Phonk Edit!
        }

        private void Reg(int id, uint mod, uint vk) { if (RegisterHotKey(Handle, id, mod, vk)) _ids.Add(id); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        if (id == 1) _audio.GrabFromLoopback(5.0, true, "normal", 1.0f);
                        else if (id == 2) _audio.GrabFromLoopback(5.0, true, "talkboy", 0.72f);
                        else if (id == 3) _audio.GrabFromLoopback(5.0, true, "chipmunk", 1.48f);
                        else if (id == 4) _audio.GrabFromLoopback(5.0, true, "deepfried", 1.0f);
                        else if (id == 5) _audio.GrabFromLoopback(5.0, true, "reverse", 1.0f);
                        else if (id == 6) _audio.ToggleSelfRecord();
                        else if (id == 7) _audio.PlayTape(_audio.LastFx, _audio.LastSpeed, _audio.LastTrimStart, _audio.LastTrimEnd, false, false);
                        else if (id == 8) { _audio.StopPlayback(); _audio.LastActionMsg = "STOPPED (Hotkey)"; }
                        else if (id == 10) _audio.GrabRecentPhraseByIndex(0, true, _audio.LastFx, _audio.LastSpeed);
                        else if (id == 11) _audio.GrabRecentPhraseByIndex(1, true, _audio.LastFx, _audio.LastSpeed);
                        else if (id == 12) _audio.PlaySynthSfx("beep", false);
                        else if (id == 13) _audio.SetLiveMicFx(_audio.LiveMicFx == "fakelag" ? "off" : "fakelag");
                        else if (id == 14) _audio.CycleLiveMicFx();
                        else if (id == 15) _audio.MemeCutLivePhrase("mocking", false, false);
                        else if (id == 16) _audio.MemeCutLivePhrase("caught4k", false, false);
                        else if (id == 17) _audio.MemeCutLivePhrase("bleep", false, false);
                        else if (id == 18) _audio.SongifyLivePhrase("whatchasay", false, false, false);
                        else if (id == 19) _audio.RunRealVoiceClapback("fight", null, false, false);
                        else if (id == 20) _audio.MemeCutLivePhrase("brainrot", false, false);
                        else if (id == 21) _audio.RunGhostDiscordInvader("crossed", false, false);
                        else if (id == 22) _audio.RunActiveGameLoreEcho(null, false, null, false, false);
                        else if (id == 23) _audio.SendLiveOrLatestQuoteToCs2Chat();
                        else if (id == 24) _audio.MemeCutLivePhrase("metaglasses", false, false);
                    }
                    catch { }
                });
            }
            base.WndProc(ref m);
        }

        public void Dispose() { foreach (int id in _ids) UnregisterHotKey(Handle, id); DestroyHandle(); }
    }

    public class Program
    {
        private const string AllowedOrigin = "http://127.0.0.1:42069";
        private const long MaxUploadBytes = 25 * 1024 * 1024; // 25 MB sound upload cap
        private static readonly HashSet<string> AllowedAudioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".mp3", ".m4a", ".ogg", ".wma"
        };

        private static TalkboyAudioCore _audio;
        private static HttpListener _listener;
        private static string _sessionToken;
        private static volatile bool _running = true;

        private static string GenerateSessionToken()
        {
            byte[] buf = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(buf);
            var sb = new StringBuilder(32);
            for (int i = 0; i < buf.Length; i++) sb.Append(buf[i].ToString("x2"));
            return sb.ToString();
        }

        [STAThread]
        public static void Main(string[] args)
        {
            bool createdNew;
            using (var instanceMutex = new Mutex(true, "Local\\DiscordTalkboyStudioEngine", out createdNew))
            {
                if (!createdNew) return; // Already running — exit cleanly instead of failing on port bind

                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine.log"), DateTime.Now + " UNHANDLED: " + e.ExceptionObject + "\r\n"); } catch { }
                };

                _sessionToken = GenerateSessionToken();
                _audio = new TalkboyAudioCore(AppDomain.CurrentDomain.BaseDirectory);

                _listener = new HttpListener();
                _listener.Prefixes.Add("http://127.0.0.1:42069/");
                try { _listener.Start(); }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine.log"), DateTime.Now + " PORT ERROR: " + ex.Message + "\r\n"); } catch { }
                    _audio.Dispose();
                    return;
                }

                Thread httpThread = new Thread(HttpLoop);
                httpThread.IsBackground = true;
                httpThread.Start();

                using (var hk = new HotkeyWindow(_audio)) { Application.Run(); }

                _running = false;
                try { _listener.Stop(); } catch { }
                _audio.Dispose();
            }
        }

        private static void HttpLoop()
        {
            while (_running)
            {
                try { var ctx = _listener.GetContext(); ThreadPool.QueueUserWorkItem(delegate { HandleRequest(ctx); }); }
                catch { if (!_running) break; }
            }
        }

        private static bool IsForeignOrigin(HttpListenerRequest req)
        {
            string origin = req.Headers["Origin"];
            if (!string.IsNullOrEmpty(origin) && !string.Equals(origin, AllowedOrigin, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static bool RequireMutationAuth(HttpListenerRequest req, HttpListenerResponse resp)
        {
            if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 405;
                WriteJson(resp, new Dictionary<string, object> { { "error", "POST required" } });
                return false;
            }
            string tok = req.Headers["X-Talkboy-Token"];
            if (!string.Equals(tok, _sessionToken, StringComparison.Ordinal))
            {
                resp.StatusCode = 403;
                WriteJson(resp, new Dictionary<string, object> { { "error", "Forbidden: invalid session token" } });
                return false;
            }
            return true;
        }

        private static void HandleRequest(HttpListenerContext ctx)
        {
            var req = ctx.Request; var resp = ctx.Response;
            resp.AddHeader("Cache-Control", "no-store");
            resp.AddHeader("X-Content-Type-Options", "nosniff");

            try
            {
                // Block ALL cross-origin browser requests (no Access-Control-Allow-Origin: *!)
                if (IsForeignOrigin(req))
                {
                    resp.StatusCode = 403;
                    WriteJson(resp, new Dictionary<string, object> { { "error", "Cross-origin access denied" } });
                    return;
                }

                string path = req.Url.AbsolutePath.ToLowerInvariant();
                if (path == "/" || path == "/index.html")
                {
                    string html = File.ReadAllText(Path.Combine(_audio.UiDir, "index.html"), Encoding.UTF8);
                    html = html.Replace("__TB_TOKEN__", _sessionToken);
                    byte[] bytes = Encoding.UTF8.GetBytes(html);
                    resp.ContentType = "text/html; charset=utf-8"; resp.ContentLength64 = bytes.Length;
                    resp.OutputStream.Write(bytes, 0, bytes.Length); resp.Close(); return;
                }

                // Read-only GET endpoints
                if (path == "/api/status") { WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/phrases") { WriteJson(resp, _audio.GetPhrasesSnapshot()); return; }
                if (path == "/api/autoclips") { WriteJson(resp, _audio.GetAutoClipsSnapshot()); return; }
                if (path == "/api/cs2chat") { WriteJson(resp, _audio.Cs2Chat.GetSnapshot()); return; }
                if (path == "/api/vault/status")
                {
                    WriteJson(resp, _audio.Vault != null ? _audio.Vault.GetStatsSnapshot(_audio.Speakers) : new Dictionary<string, object> { { "ok", false } });
                    return;
                }
                if (path == "/api/cs2/gsi" && string.Equals(req.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(resp, _audio.Cs2Gsi != null ? _audio.Cs2Gsi.GetSnapshot() : new Dictionary<string, object> { { "live", false } });
                    return;
                }
                if (path == "/api/cs2/gsi" && string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    // Official Valve CS2 Game State Integration webhook: localhost-only + constant-time JSON auth.token check!
                    if (!req.IsLocal || _audio.Cs2Gsi == null)
                    {
                        resp.StatusCode = 403;
                        WriteJson(resp, new Dictionary<string, object> { { "error", "Forbidden" } });
                        return;
                    }
                    if (req.ContentLength64 > 262144)
                    {
                        resp.StatusCode = 413;
                        WriteJson(resp, new Dictionary<string, object> { { "error", "Payload too large" } });
                        return;
                    }
                    string gsiBody;
                    using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) gsiBody = sr.ReadToEnd();
                    int gsiCode; string gsiErr;
                    if (!_audio.Cs2Gsi.ProcessPayload(gsiBody, out gsiCode, out gsiErr))
                    {
                        resp.StatusCode = gsiCode;
                        WriteJson(resp, new Dictionary<string, object> { { "error", gsiErr } });
                        return;
                    }
                    WriteJson(resp, new Dictionary<string, object> { { "ok", true } });
                    return;
                }
                if (path == "/api/lore") { WriteJson(resp, _audio.GetGameLoreSnapshot()); return; }
                if (path == "/api/speakers") { WriteJson(resp, _audio.GetEnrichedSpeakersSnapshot()); return; }
                if (path == "/api/triggers") { WriteJson(resp, _audio.Triggers.GetSnapshot()); return; }
                if (path == "/api/update/status") { WriteJson(resp, _audio.Updater.GetSnapshot()); return; }
                if (path == "/api/devices")
                {
                    var d = new Dictionary<string, object>();
                    d["render"] = _audio.GetDevices(DataFlow.Render);
                    d["capture"] = _audio.GetDevices(DataFlow.Capture);
                    d["sounds"] = _audio.GetSoundList();
                    WriteJson(resp, d); return;
                }
                if (path == "/api/ai/status")
                {
                    byte[] rawJson = Encoding.UTF8.GetBytes(_audio.GetLocalAiDaemonStatusJson());
                    resp.ContentType = "application/json; charset=utf-8"; resp.ContentLength64 = rawJson.Length;
                    resp.OutputStream.Write(rawJson, 0, rawJson.Length); resp.Close(); return;
                }

                // Everything below is state-mutating or audio-triggering -> MUST be POST + valid X-Talkboy-Token!
                if (!RequireMutationAuth(req, resp)) return;

                if (path == "/api/update/check") { WriteJson(resp, _audio.Updater.CheckNowBlocking()); return; }
                if (path == "/api/update/install") { WriteJson(resp, _audio.Updater.StartInstallUpdate()); return; }

                if (path == "/api/tts")
                {
                    string text = req.QueryString["text"];
                    if (string.IsNullOrEmpty(text))
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) text = sr.ReadToEnd();
                    _audio.RunCharacterTts(text, req.QueryString["voice"] ?? "k_adam", req.QueryString["persona"] ?? "spartan", req.QueryString["style"] ?? "", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/convo")
                {
                    string body;
                    using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                    _audio.RunTwoPersonConvo(body, req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/ai/generate")
                {
                    string mode = req.QueryString["mode"] ?? "roast";
                    string topic = req.QueryString["topic"] ?? "CS2 whiff";
                    WriteJson(resp, _audio.RunAiWriter(mode, topic)); return;
                }

                if (path == "/api/sfx") { _audio.PlaySynthSfx(req.QueryString["name"] ?? "beep", req.QueryString["monitorOnly"] == "1"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/beep") { _audio.SetBeepHold(req.QueryString["on"] == "1"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/micfx") { _audio.SetLiveMicFx(req.QueryString["fx"] ?? "off"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/mic/punctuate") { _audio.SetAutoPunctuate(req.QueryString["mode"] ?? "off"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/gaslight/fire") { _audio.FireGaslightCue(req.QueryString["kind"] ?? "smoke", req.QueryString["monitorOnly"] == "1"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/gaslight/stealth") { _audio.SetStealthGaslight(req.QueryString["mode"] ?? "off"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/prank/invader") { WriteJson(resp, _audio.RunGhostDiscordInvader(req.QueryString["scenario"] ?? "crossed", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1")); return; }
                if (path == "/api/sidetone") { _audio.SetHearMyself(req.QueryString["on"] == "1"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/ambience")
                {
                    string mode = req.QueryString["mode"];
                    float? vol = req.QueryString["vol"] != null ? (float?)ParseDouble(req.QueryString["vol"], 0.34) : null;
                    _audio.SetAmbience(mode, vol);
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }
                if (path == "/api/voicelab")
                {
                    float? pi = req.QueryString["pitch"] != null ? (float?)ParseDouble(req.QueryString["pitch"], 0) : null;
                    float? cr = req.QueryString["crunch"] != null ? (float?)ParseDouble(req.QueryString["crunch"], 0) : null;
                    float? ra = req.QueryString["radio"] != null ? (float?)ParseDouble(req.QueryString["radio"], 0) : null;
                    float? ec = req.QueryString["echo"] != null ? (float?)ParseDouble(req.QueryString["echo"], 0) : null;
                    float? ro = req.QueryString["robot"] != null ? (float?)ParseDouble(req.QueryString["robot"], 0) : null;
                    float? ba = req.QueryString["bass"] != null ? (float?)ParseDouble(req.QueryString["bass"], 0) : null;
                    float? la = req.QueryString["lag"] != null ? (float?)ParseDouble(req.QueryString["lag"], 0) : null;
                    _audio.UpdateVoicelab(pi, cr, ra, ec, ro, ba, la);
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }
                if (path == "/api/phrase/transcribe")
                {
                    long sf = ParseLong(req.QueryString["startFrame"], 0), ef = ParseLong(req.QueryString["endFrame"], 0);
                    string orig = req.QueryString["origin"] ?? "discord";
                    WriteJson(resp, _audio.TranscribePhraseFrames(sf, ef, orig)); return;
                }
                if (path == "/api/lore/live")
                {
                    string q = req.QueryString["quote"];
                    if (string.IsNullOrEmpty(q) && req.ContentLength64 > 0)
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) q = sr.ReadToEnd();
                    WriteJson(resp, _audio.RunActiveGameLoreEcho(q, false, null, req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }
                if (path == "/api/cs2chat/live")
                {
                    WriteJson(resp, _audio.SendLiveOrLatestQuoteToCs2Chat());
                    return;
                }
                if (path == "/api/cs2/trolls-only")
                {
                    WriteJson(resp, _audio.EnableCs2TrollsOnly());
                    return;
                }
                if (path == "/api/meta/slop-mode")
                {
                    WriteJson(resp, _audio.EnableUltraMetaSlopMode(req.QueryString["mic"] == "1"));
                    return;
                }
                if (path == "/api/cs2/next-quote")
                {
                    WriteJson(resp, _audio.SendNextQueuedCs2Quote());
                    return;
                }
                if (path == "/api/cs2/roast-stats")
                {
                    WriteJson(resp, _audio.SendLiveStatRoastToCs2Chat(req.QueryString["channel"]));
                    return;
                }
                if (path == "/api/cs2/callout")
                {
                    string txt = req.QueryString["text"];
                    if (string.IsNullOrEmpty(txt) && req.ContentLength64 > 0)
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) txt = sr.ReadToEnd();
                    WriteJson(resp, _audio.PlayQuickCs2Callout(txt, req.QueryString["monitorOnly"] == "1"));
                    return;
                }
                if (path == "/api/vault/backfill")
                {
                    WriteJson(resp, _audio.BackfillAutoClipsIntoVault());
                    return;
                }
                if (path == "/api/vault/config")
                {
                    if (req.QueryString["auto"] != null) _audio.VaultAutoArchive = req.QueryString["auto"] == "1";
                    _audio.SaveSettings();
                    WriteJson(resp, _audio.Vault != null ? _audio.Vault.GetStatsSnapshot(_audio.Speakers) : new Dictionary<string, object> { { "ok", true } });
                    return;
                }
                if (path == "/api/vault/wipe-speaker")
                {
                    int n = _audio.Vault != null ? _audio.Vault.WipeSpeaker(req.QueryString["id"]) : 0;
                    var vs = _audio.Vault != null ? _audio.Vault.GetStatsSnapshot(_audio.Speakers) : new Dictionary<string, object>();
                    vs["removed"] = n;
                    _audio.LastActionMsg = string.Format("Wiped {0} vaulted clips for speaker.", n);
                    WriteJson(resp, vs);
                    return;
                }
                if (path == "/api/vault/clear")
                {
                    int n = _audio.Vault != null ? _audio.Vault.ClearAll() : 0;
                    var vs = _audio.Vault != null ? _audio.Vault.GetStatsSnapshot(_audio.Speakers) : new Dictionary<string, object>();
                    vs["removed"] = n;
                    _audio.LastActionMsg = string.Format("Cleared {0} clips from Persistent Word Vault.", n);
                    WriteJson(resp, vs);
                    return;
                }
                if (path == "/api/smooth/live")
                {
                    WriteJson(resp, _audio.SmoothSpeakLivePhrase(req.QueryString["clean"] == "1", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }
                if (path == "/api/smooth/clip")
                {
                    WriteJson(resp, _audio.SmoothSpeakClip(req.QueryString["source"] ?? "autoclip", req.QueryString["file"], req.QueryString["clean"] == "1", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }
                if (path == "/api/cs2chat/send")
                {
                    string q = req.QueryString["quote"];
                    string spk = req.QueryString["speaker"] ?? "";
                    string ch = req.QueryString["channel"];
                    string st = req.QueryString["style"];
                    if (string.IsNullOrEmpty(q) && req.ContentLength64 > 0)
                    {
                        string body;
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                        var parsed = JsonHelper.Deserialize<Dictionary<string, object>>(body);
                        if (parsed != null)
                        {
                            if (parsed.ContainsKey("quote")) q = Convert.ToString(parsed["quote"]);
                            if (parsed.ContainsKey("speaker")) spk = Convert.ToString(parsed["speaker"]);
                            if (parsed.ContainsKey("channel")) ch = Convert.ToString(parsed["channel"]);
                            if (parsed.ContainsKey("style")) st = Convert.ToString(parsed["style"]);
                        }
                    }
                    WriteJson(resp, _audio.SendQuoteToCs2Chat(q, spk, ch, st));
                    return;
                }
                if (path == "/api/autoclips/config")
                {
                    if (req.QueryString["enabled"] != null) _audio.AutoClipEnabled = req.QueryString["enabled"] == "1";
                    if (req.QueryString["threshold"] != null) _audio.AutoClipThreshold = Math.Max(35, Math.Min(90, (int)ParseLong(req.QueryString["threshold"], 58)));
                    if (req.QueryString["autoEcho"] != null) _audio.AutoEchoGold = req.QueryString["autoEcho"] == "1";
                    if (req.QueryString["autoCs2Chat"] != null) _audio.AutoCs2Chat = req.QueryString["autoCs2Chat"] == "1";
                    if (req.QueryString["cs2Channel"] != null)
                    {
                        string cc = req.QueryString["cs2Channel"].Trim().ToLowerInvariant();
                        if (cc == "all" || cc == "team") _audio.Cs2ChatChannel = cc;
                    }
                    if (req.QueryString["cs2Style"] != null)
                    {
                        string cs = req.QueryString["cs2Style"].Trim().ToLowerInvariant();
                        if (cs == "discord" || cs == "raw" || cs == "attribution" || cs == "radio" || cs == "caught" || cs == "metaglasses") _audio.Cs2ChatStyle = cs;
                    }
                    if (req.QueryString["cs2Self"] != null) _audio.Cs2ChatIncludeSelf = req.QueryString["cs2Self"] == "1";
                    if (req.QueryString["cs2Filter"] != null) _audio.Cs2ChatFilter = req.QueryString["cs2Filter"] == "1";
                    if (req.QueryString["cs2Cooldown"] != null)
                    {
                        _audio.Cs2ChatCooldownSec = Math.Max(3, Math.Min(90, (int)ParseLong(req.QueryString["cs2Cooldown"], 14)));
                        if (_audio.Cs2Chat != null) _audio.Cs2Chat.AutoSendCooldownSec = _audio.Cs2ChatCooldownSec;
                    }
                    if (req.QueryString["cs2Timing"] != null)
                    {
                        string ct = req.QueryString["cs2Timing"].Trim().ToLowerInvariant();
                        if (ct == "instant" || ct == "safe") _audio.Cs2ChatTiming = ct;
                    }
                    if (req.QueryString["cs2GsiTrolls"] != null) _audio.Cs2GsiTrolls = req.QueryString["cs2GsiTrolls"] == "1";
                    if (req.QueryString["cs2GsiChat"] != null) _audio.Cs2GsiChat = req.QueryString["cs2GsiChat"] == "1";
                    if (req.QueryString["echoMode"] != null)
                    {
                        string em = req.QueryString["echoMode"].Trim().ToLowerInvariant();
                        if (em == "smart" || em == "lore" || em == "cs2" || em == "slop" || em == "cuts" || em == "slow") _audio.AutoEchoMode = em;
                    }
                    if (req.QueryString["voiceSource"] != null)
                    {
                        string vs = req.QueryString["voiceSource"].Trim().ToLowerInvariant();
                        if (vs == "both" || vs == "discord" || vs == "me") _audio.VoiceSourceMode = vs;
                    }
                    if (req.QueryString["gameOverride"] != null)
                    {
                        string go = req.QueryString["gameOverride"].Trim().ToLowerInvariant();
                        if (!string.IsNullOrEmpty(go)) _audio.GameLoreOverride = go;
                    }
                    if (req.QueryString["triggers"] != null) _audio.AutoClipTriggers = req.QueryString["triggers"];
                    _audio.SaveSettings();
                    WriteJson(resp, _audio.GetAutoClipsSnapshot()); return;
                }
                if (path == "/api/autoclips/play")
                {
                    _audio.PlayAutoClip(req.QueryString["file"], req.QueryString["fx"] ?? "normal", (float)ParseDouble(req.QueryString["speed"], 1.0), req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }
                if (path == "/api/autoclips/load")
                {
                    _audio.LoadAutoClipToDeck(req.QueryString["file"]);
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }
                if (path == "/api/autoclips/remix")
                {
                    _audio.RemixAutoClip(req.QueryString["file"], req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }
                if (path == "/api/autoclips/keep") { WriteJson(resp, _audio.KeepAutoClipToSoundboard(req.QueryString["file"])); return; }
                if (path == "/api/autoclips/delete") { WriteJson(resp, _audio.DeleteAutoClip(req.QueryString["file"])); return; }
                if (path == "/api/autoclips/clear") { WriteJson(resp, _audio.ClearAutoClips()); return; }

                if (path == "/api/roast/live")
                {
                    _audio.RunLiveCharacterRoast(req.QueryString["char"] ?? "random", req.QueryString["quote"], req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/parody/dub")
                {
                    string q = req.QueryString["quote"];
                    if (string.IsNullOrEmpty(q)) using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) q = sr.ReadToEnd();
                    _audio.RunCharacterParodyDub(req.QueryString["char"] ?? "kratos", q, req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/parody/skit")
                {
                    string q = req.QueryString["quote"];
                    if (string.IsNullOrEmpty(q)) using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) q = sr.ReadToEnd();
                    _audio.RunParodyDuoSkit(req.QueryString["duo"] ?? "kratos", q, req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/chop/analyze")
                {
                    WriteJson(resp, _audio.AnalyzeClipWords(req.QueryString["source"] ?? "autoclip", req.QueryString["file"])); return;
                }

                if (path == "/api/chop/vault")
                {
                    int maxC = (int)ParseLong(req.QueryString["maxClips"], 22);
                    string spk = req.QueryString["speaker"] ?? "all";
                    WriteJson(resp, _audio.GetGlobalWordVault(maxC, spk)); return;
                }

                if (path == "/api/speakers/rename")
                {
                    WriteJson(resp, _audio.RenameSpeakerAndSync(req.QueryString["id"], req.QueryString["name"])); return;
                }

                if (path == "/api/speakers/merge")
                {
                    WriteJson(resp, _audio.MergeSpeakers(req.QueryString["from"], req.QueryString["into"])); return;
                }

                if (path == "/api/speakers/consolidate")
                {
                    WriteJson(resp, _audio.ConsolidateSpeakers()); return;
                }

                if (path == "/api/speakers/preview")
                {
                    WriteJson(resp, _audio.PreviewSpeakerVoice(req.QueryString["id"])); return;
                }

                if (path == "/api/speakers/recluster")
                {
                    WriteJson(resp, _audio.BackfillAutoClipSpeakers(req.QueryString["reset"] == "1")); return;
                }

                if (path == "/api/songify/live")
                {
                    WriteJson(resp, _audio.SongifyLivePhrase(req.QueryString["style"] ?? "tpain", req.QueryString["clean"] == "1", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }

                if (path == "/api/songify/clip")
                {
                    WriteJson(resp, _audio.SongifyClip(req.QueryString["source"] ?? "autoclip", req.QueryString["file"], req.QueryString["style"] ?? "tpain", req.QueryString["clean"] == "1", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }

                if (path == "/api/troll/mine")
                {
                    WriteJson(resp, _audio.MineComedyReceipts(req.QueryString["speaker"] ?? "all", req.QueryString["category"] ?? "all"));
                    return;
                }

                if (path == "/api/troll/clapback")
                {
                    string q = req.QueryString["quote"];
                    if (string.IsNullOrEmpty(q) && req.ContentLength64 > 0)
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) q = sr.ReadToEnd();
                    WriteJson(resp, _audio.RunRealVoiceClapback(req.QueryString["mode"] ?? "fight", q, req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }

                if (path == "/api/chop/play")
                {
                    string body;
                    using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                    WriteJson(resp, _audio.StitchAndPlayWordChop(body)); return;
                }

                if (path == "/api/meme/live")
                {
                    WriteJson(resp, _audio.MemeCutLivePhrase(req.QueryString["style"] ?? "bleep", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }

                if (path == "/api/meme/clip")
                {
                    WriteJson(resp, _audio.MemeCutClip(req.QueryString["source"] ?? "autoclip", req.QueryString["file"], req.QueryString["style"] ?? "bleep", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }

                if (path == "/api/prank/hotmic")
                {
                    WriteJson(resp, _audio.RunHotMicPrank(req.QueryString["id"] ?? "car", req.QueryString["monitorOnly"] == "1", req.QueryString["loadOnly"] == "1"));
                    return;
                }

                if (path == "/api/triggers/master")
                {
                    _audio.Triggers.SetMasterEnabled(req.QueryString["enabled"] == "1");
                    _audio.LastActionMsg = _audio.Triggers.MasterEnabled ? "AUTO-REACTIONS LIVE — listening for trigger words!" : "Auto-Reactions paused.";
                    WriteJson(resp, _audio.Triggers.GetSnapshot()); return;
                }
                if (path == "/api/triggers/add")
                {
                    string body;
                    using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                    var incoming = JsonHelper.Deserialize<Dictionary<string, object>>(body);
                    if (incoming == null) { resp.StatusCode = 400; WriteJson(resp, new Dictionary<string, object> { { "error", "Invalid JSON" } }); return; }
                    WriteJson(resp, _audio.Triggers.AddOrUpdateRule(incoming)); return;
                }
                if (path == "/api/triggers/toggle") { WriteJson(resp, _audio.Triggers.ToggleRule(req.QueryString["id"])); return; }
                if (path == "/api/triggers/delete") { WriteJson(resp, _audio.Triggers.DeleteRule(req.QueryString["id"])); return; }
                if (path == "/api/triggers/test")
                {
                    _audio.TestReactiveRule(req.QueryString["id"], req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/combo")
                {
                    string steps = req.QueryString["steps"];
                    if (string.IsNullOrEmpty(steps))
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) steps = sr.ReadToEnd();
                    _audio.RunChaosCombo(steps, req.QueryString["monitorOnly"] == "1", true);
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/phrase/grab")
                {
                    long sf = ParseLong(req.QueryString["startFrame"], 0), ef = ParseLong(req.QueryString["endFrame"], 0);
                    string mode = req.QueryString["mode"] ?? "preview", fx = req.QueryString["fx"];
                    string orig = req.QueryString["origin"] ?? "discord";
                    float? spd = !string.IsNullOrEmpty(req.QueryString["speed"]) ? (float?)ParseDouble(req.QueryString["speed"], 1.0) : null;
                    if (ef > sf) _audio.GrabPhraseByFrames(sf, ef, mode, fx, spd, orig);
                    else _audio.GrabRecentPhraseByIndex((int)ParseLong(req.QueryString["index"], 0), mode == "blast", fx, spd);
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/refresh") { _audio.RefreshAndStartAudio(true); _audio.SaveSettings(); WriteJson(resp, _audio.GetStatusSnapshot()); return; }

                if (path == "/api/clip")
                {
                    double sec = ParseDouble(req.QueryString["sec"], 5.0);
                    bool autoPlay = req.QueryString["autoPlay"] == "1";
                    string fx = req.QueryString["fx"];
                    float? spd = !string.IsNullOrEmpty(req.QueryString["speed"]) ? (float?)ParseDouble(req.QueryString["speed"], 1.0) : null;
                    _audio.GrabFromLoopback(sec, autoPlay, fx, spd);
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/record/start") { _audio.StartSelfRecord(); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/record/stop") { _audio.StopSelfRecord(req.QueryString["autoPlay"] == "1"); WriteJson(resp, _audio.GetStatusSnapshot()); return; }

                if (path == "/api/play")
                {
                    _audio.PlayTape(req.QueryString["fx"] ?? _audio.LastFx, (float)ParseDouble(req.QueryString["speed"], _audio.LastSpeed),
                        (float)ParseDouble(req.QueryString["trimStart"], _audio.LastTrimStart), (float)ParseDouble(req.QueryString["trimEnd"], _audio.LastTrimEnd),
                        req.QueryString["loop"] == "1", req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/stop") { _audio.StopPlayback(); _audio.LastActionMsg = "Stopped."; WriteJson(resp, _audio.GetStatusSnapshot()); return; }

                if (path == "/api/save")
                {
                    string saved = _audio.SaveCurrentTape(req.QueryString["name"] ?? "clip");
                    var r = _audio.GetStatusSnapshot(); r["savedFile"] = saved; r["sounds"] = _audio.GetSoundList();
                    WriteJson(resp, r); return;
                }

                if (path == "/api/sound/play")
                {
                    _audio.LoadOrPlaySoundFile(req.QueryString["file"], true, req.QueryString["fx"] ?? "normal", (float)ParseDouble(req.QueryString["speed"], 1.0), req.QueryString["loop"] == "1", req.QueryString["monitorOnly"] == "1");
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }
                if (path == "/api/sound/load") { _audio.LoadOrPlaySoundFile(req.QueryString["file"], false, "normal", 1.0f, false, false); WriteJson(resp, _audio.GetStatusSnapshot()); return; }
                if (path == "/api/sound/delete")
                {
                    string safe = Path.GetFileName(req.QueryString["file"] ?? "");
                    string full = Path.Combine(_audio.SoundsDir, safe);
                    if (!string.IsNullOrEmpty(safe) && File.Exists(full)) File.Delete(full);
                    var r = _audio.GetStatusSnapshot(); r["sounds"] = _audio.GetSoundList(); WriteJson(resp, r); return;
                }
                if (path == "/api/sound/upload")
                {
                    string rawName = Path.GetFileName(req.QueryString["name"] ?? ("upload_" + DateTime.Now.Ticks + ".mp3"));
                    string ext = Path.GetExtension(rawName);
                    if (string.IsNullOrEmpty(ext) || !AllowedAudioExts.Contains(ext))
                    {
                        resp.StatusCode = 400;
                        WriteJson(resp, new Dictionary<string, object> { { "error", "Only .wav, .mp3, .m4a, .ogg, .wma uploads are allowed" } });
                        return;
                    }
                    if (req.ContentLength64 > MaxUploadBytes)
                    {
                        resp.StatusCode = 413;
                        WriteJson(resp, new Dictionary<string, object> { { "error", "Upload exceeds 25 MB limit" } });
                        return;
                    }
                    string stem = Path.GetFileNameWithoutExtension(rawName);
                    var sbName = new StringBuilder();
                    foreach (char c in stem) if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ') sbName.Append(c);
                    string safeStem = sbName.ToString().Trim();
                    if (string.IsNullOrEmpty(safeStem)) safeStem = "upload_" + DateTime.Now.ToString("HHmmss");
                    string finalName = safeStem + ext.ToLowerInvariant();
                    string dstPath = Path.Combine(_audio.SoundsDir, finalName);

                    long total = 0;
                    byte[] buf = new byte[16384];
                    bool overflow = false;
                    using (var fs = File.Create(dstPath))
                    {
                        int n;
                        while ((n = req.InputStream.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (total > MaxUploadBytes) { overflow = true; break; }
                            fs.Write(buf, 0, n);
                        }
                    }
                    if (overflow)
                    {
                        try { File.Delete(dstPath); } catch { }
                        resp.StatusCode = 413;
                        WriteJson(resp, new Dictionary<string, object> { { "error", "Upload exceeds 25 MB limit" } });
                        return;
                    }
                    _audio.LastActionMsg = "Added sound: " + finalName;
                    var r = _audio.GetStatusSnapshot(); r["sounds"] = _audio.GetSoundList(); WriteJson(resp, r); return;
                }

                if (path == "/api/config")
                {
                    bool restartDevices = false, restartLoopback = false;
                    if (req.QueryString["micPassthrough"] != null) _audio.MicPassthrough = req.QueryString["micPassthrough"] == "1";
                    if (req.QueryString["duckMic"] != null) _audio.DuckMicWhilePlaying = req.QueryString["duckMic"] == "1";
                    if (req.QueryString["autoTrim"] != null) _audio.AutoTrimSilence = req.QueryString["autoTrim"] == "1";
                    if (req.QueryString["voiceFocus"] != null) _audio.VoiceFocus = req.QueryString["voiceFocus"] == "1";
                    if (req.QueryString["voiceBand"] != null) _audio.VoiceBand = req.QueryString["voiceBand"];
                    if (req.QueryString["pauseGapMs"] != null) _audio.PauseGapMs = Math.Max(150, Math.Min(1200, (int)ParseLong(req.QueryString["pauseGapMs"], 350)));
                    if (req.QueryString["voiceSource"] != null)
                    {
                        string vs = req.QueryString["voiceSource"].Trim().ToLowerInvariant();
                        if (vs == "both" || vs == "discord" || vs == "me") _audio.VoiceSourceMode = vs;
                    }
                    if (req.QueryString["gameOverride"] != null)
                    {
                        string go = req.QueryString["gameOverride"].Trim().ToLowerInvariant();
                        if (!string.IsNullOrEmpty(go)) _audio.GameLoreOverride = go;
                    }
                    if (req.QueryString["captureMode"] != null)
                    {
                        string cm = req.QueryString["captureMode"].ToLowerInvariant();
                        if (cm != _audio.CaptureMode && (cm == "discord" || cm == "speakers")) { _audio.CaptureMode = cm; restartLoopback = true; }
                    }
                    if (req.QueryString["micGain"] != null) _audio.MicGain = Math.Max(0.2f, Math.Min(2.0f, (float)ParseDouble(req.QueryString["micGain"], 1.0)));
                    if (req.QueryString["discordVol"] != null) _audio.DiscordVolume = Math.Max(0.1f, Math.Min(1.5f, (float)ParseDouble(req.QueryString["discordVol"], 0.9)));
                    if (req.QueryString["monitorVol"] != null) _audio.MonitorVolume = Math.Max(0f, Math.Min(1.2f, (float)ParseDouble(req.QueryString["monitorVol"], 0.6)));
                    if (req.QueryString["loopbackId"] != null) { _audio.SelectedLoopbackId = req.QueryString["loopbackId"]; restartDevices = true; }
                    if (req.QueryString["micId"] != null) { _audio.SelectedMicId = req.QueryString["micId"]; restartDevices = true; }
                    if (req.QueryString["discordOutId"] != null) { _audio.SelectedDiscordOutId = req.QueryString["discordOutId"]; restartDevices = true; }
                    if (req.QueryString["monitorOutId"] != null) { _audio.SelectedMonitorOutId = req.QueryString["monitorOutId"]; restartDevices = true; }
                    if (restartDevices) _audio.RefreshAndStartAudio(false);
                    else if (restartLoopback) _audio.RestartLoopbackOnly();
                    _audio.SaveSettings();
                    WriteJson(resp, _audio.GetStatusSnapshot()); return;
                }

                if (path == "/api/shutdown") { WriteJson(resp, new Dictionary<string, object> { { "ok", true } }); Application.Exit(); return; }

                resp.StatusCode = 404; resp.Close();
            }
            catch (Exception ex)
            {
                try { resp.StatusCode = 500; WriteJson(resp, new Dictionary<string, object> { { "error", ex.Message } }); } catch { }
            }
        }

        private static double ParseDouble(string s, double fb) { double v; return (!string.IsNullOrEmpty(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) ? v : fb; }
        private static long ParseLong(string s, long fb) { long v; return (!string.IsNullOrEmpty(s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) ? v : fb; }

        private static void WriteJson(HttpListenerResponse resp, object obj)
        {
            byte[] data = Encoding.UTF8.GetBytes(JsonHelper.Serialize(obj));
            resp.ContentType = "application/json; charset=utf-8"; resp.ContentLength64 = data.Length;
            resp.OutputStream.Write(data, 0, data.Length); resp.Close();
        }
    }
}
