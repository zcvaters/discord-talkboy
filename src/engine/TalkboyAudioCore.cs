using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DiscordTalkboy
{
    public class TalkboyAudioCore : IDisposable
    {
        public readonly string ProjectRoot;
        public readonly string UiDir;
        public readonly string SoundsDir;
        public readonly string AutoClipsDir;
        public readonly string AutoClipsIndexPath;
        public readonly string ConfigPath;
        public readonly string TriggersPath;
        public readonly string SpeakersPath;
        public readonly string AiSpeakScript;
        public readonly string AiWriterScript;
        public readonly string NodeExe;
        public readonly bool NeuralTtsAvailable;
        public readonly ReactiveRuleStore Triggers;
        public readonly SquadSpeakerRegistry Speakers;
        public readonly WordVaultStore Vault;
        public readonly Cs2ChatBridge Cs2Chat;
        public readonly Cs2GsiBridge Cs2Gsi;
        public readonly TalkboyAutoUpdater Updater;
        public volatile bool VaultAutoArchive = true;
        private readonly object _backfillLock = new object();
        private readonly List<string> _recentClapbackFiles = new List<string>();
        private readonly object _clapbackLock = new object();
        private readonly Dictionary<string, float[]> _reactionAudioCache = new Dictionary<string, float[]>();
        private readonly object _reactionCacheLock = new object();
        private readonly Dictionary<string, Dictionary<string, object>> _chopWordCache = new Dictionary<string, Dictionary<string, object>>();
        private readonly object _chopLock = new object();

        private readonly RingBufferFloat _loopbackRing = new RingBufferFloat(48000 * 2 * 26, 0.0085f);
        private readonly RingBufferFloat _micRing = new RingBufferFloat(48000 * 2 * 26, 0.0190f);
        private readonly MicPassthroughProvider _micProvider = new MicPassthroughProvider();
        private readonly SidetoneProvider _sidetone = new SidetoneProvider();
        private readonly LiveBeepProvider _discordBeep = new LiveBeepProvider();
        private readonly LiveBeepProvider _monitorBeep = new LiveBeepProvider();
        private readonly OverlaySfxProvider _discordOverlay = new OverlaySfxProvider();
        private readonly OverlaySfxProvider _monitorOverlay = new OverlaySfxProvider();
        private readonly AmbienceProvider _discordAmbience = new AmbienceProvider();
        private readonly AmbienceProvider _monitorAmbience = new AmbienceProvider();
        private readonly Random _gaslightRng = new Random();
        private readonly object _gaslightLock = new object();
        private DateTime _nextGaslightUtc = DateTime.MaxValue;
        public volatile string AutoPunctuateMode = "off";
        public volatile string StealthGaslightMode = "off";

        // Single-flight Parakeet TDT transcript + word-timestamp + live speaker cache
        private readonly Dictionary<string, string> _transcriptCache = new Dictionary<string, string>();
        private readonly Dictionary<string, List<Dictionary<string, object>>> _phraseWordsCache = new Dictionary<string, List<Dictionary<string, object>>>();
        private readonly Dictionary<string, string> _phraseSpeakerCache = new Dictionary<string, string>();
        private readonly Dictionary<string, ManualResetEvent> _txInFlight = new Dictionary<string, ManualResetEvent>();
        private readonly object _txLock = new object();
        private long _lastUiForegroundPollTicks = 0;

        // Real-time live streaming caption & fast Auto-Clipper state
        private readonly object _autoClipLock = new object();
        private readonly HashSet<string> _autoClipChecked = new HashSet<string>();
        private readonly List<long[]> _clippedRanges = new List<long[]>();
        private readonly List<long[]> _clippedRangesMic = new List<long[]>();
        private readonly List<Dictionary<string, object>> _autoClips = new List<Dictionary<string, object>>();
        private DateTime _lastAutoClipUtc = DateTime.MinValue;
        private double _autoClipCooldownSec = 4.5;
        private int _sttBusy = 0;
        private string _lastLiveOrigin = "discord";
        private long _lastLiveStartFrame = 0;
        private long _lastLiveEndFrame = 0;
        public volatile string LiveCaption = "";
        public volatile string LiveCaptionOrigin = "discord";
        public volatile string LiveCaptionSpeakerId = "";
        public volatile string LiveCaptionSpeaker = "";
        public volatile int LiveCaptionSpeakerColor = 0;
        public volatile bool LiveSpeaking = false;
        public volatile int LiveCaptionMs = 0;
        private long _liveCaptionStartFrame = 0;
        private long _liveCaptionEndFrame = 0;
        private long _liveCaptionUtcTicks = 0;

        private float _baselinePeak = 0.14f;
        private int _baselineSamples = 0;
        private float _micBaselinePeak = 0.18f;
        private int _micBaselineSamples = 0;
        public volatile bool AutoClipEnabled = true;
        public volatile int AutoClipThreshold = 58;
        public volatile bool AutoEchoGold = false;
        public volatile string AutoEchoMode = "smart";      // smart | lore | cuts | slow
        public volatile string VoiceSourceMode = "both";    // both (Discord + My Mic) | discord | me
        public volatile string GameLoreOverride = "auto";   // auto | cs2 | deadlock | halo | ...
        public volatile bool AutoCs2Chat = true;            // Automatically post spoken Discord Auto-Clips into CS2 chat!
        public volatile string Cs2ChatChannel = "all";      // all (say) | team (say_team)
        public volatile string Cs2ChatStyle = "discord";    // discord | raw | attribution | radio | caught
        public volatile bool Cs2ChatIncludeSelf = false;    // Default false so auto-leak exposes Discord friends, not your own callouts
        public volatile bool Cs2ChatFilter = true;          // Filter out laugh-only filler & clipped fragments from auto-leaks
        public volatile int Cs2ChatCooldownSec = 14;        // Minimum spacing between auto-leaks so CS2 chat stays funny, not spammy
        public volatile string Cs2ChatTiming = "instant";   // instant | safe (wait for death/freezetime/round-over when GSI live)
        public volatile bool Cs2GsiTrolls = true;           // Trigger authentic CS2 audio stings on live GSI match events
        public volatile bool Cs2GsiChat = false;            // Optional: auto-post funny GSI event roasts to CS2 [TEAM] chat
        public volatile string AutoClipTriggers = "";

        private readonly object _settingsLock = new object();
        private WasapiLoopbackCapture _loopbackCapture;
        private ProcessLoopbackCapture _discordProcessCapture;
        private WasapiCapture _micCapture;
        private WasapiOut _discordOut;
        private WasapiOut _monitorOut;
        private MixingSampleProvider _discordMixer;
        private MixingSampleProvider _monitorMixer;
        private System.Threading.Timer _watchdogTimer;
        private System.Threading.Timer _sttTimer;

        private ClipPlaybackProvider _activeDiscordClip;
        private ClipPlaybackProvider _activeMonitorClip;
        private readonly object _playLock = new object();
        private readonly object _tapeLock = new object();
        private readonly object _recLock = new object();
        private readonly object _deviceLock = new object();
        private volatile bool _tearingDown = false;
        private volatile bool _micNeedsRecovery = false;

        private float[] _tapeSamples = new float[0];
        private string _tapeLabel = "EMPTY CASSETTE";
        private bool _tapeIsPreProcessed = false;
        private float[] _tapePeaks = new float[120];
        private double _tapeDurationSec = 0;

        private volatile bool _isRecordingSelf = false;
        private List<float> _selfRecBuffer = new List<float>();

        public string SelectedLoopbackId = "";
        public string SelectedMicId = "";
        public string SelectedDiscordOutId = "";
        public string SelectedMonitorOutId = "";

        public volatile string CaptureMode = "discord";
        public volatile bool DiscordProcessIsolated = false;
        public uint CapturedDiscordPid = 0;
        public volatile bool VoiceFocus = true;
        public volatile string VoiceBand = "all";
        public volatile int PauseGapMs = 350;

        public volatile bool HasVBCable = false;
        public volatile bool MicPassthrough = true;
        public volatile bool DuckMicWhilePlaying = true;
        public volatile bool AutoTrimSilence = true;
        public volatile float MicGain = 1.0f;
        public volatile float DiscordVolume = 0.90f;
        public volatile float MonitorVolume = 0.60f;
        public volatile string LiveMicFx = "off";
        public volatile string AmbienceMode = "off";
        public volatile float AmbienceVolume = 0.34f;
        public volatile bool HearMyself = false;
        public volatile bool BeepHolding = false;

        public volatile string LastFx = "talkboy";
        public volatile float LastSpeed = 0.72f;
        public volatile float LastTrimStart = 0f;
        public volatile float LastTrimEnd = 1f;
        public volatile bool LastLoop = false;
        public volatile bool IsPreviewing = false;

        public volatile float LoopbackLevel = 0f;
        public volatile float MicLevel = 0f;
        private volatile bool _processLoopbackEverHeardAudio = false;
        private int _monoXlrLeftStreak = 0;
        private int _monoXlrRightStreak = 0;
        private int _watchdogAiTickCounter = 0;
        private DateTime _lastAiDaemonSpawnUtc = DateTime.MinValue;
        private volatile string _lastGoodAiStatusJson = "";
        private long _ignoreLoopbackUntilTicks = 0;
        public volatile string LastActionMsg = "Talkboy Studio ready — DISCORD-ONLY + Local AI active!";

        public TalkboyAudioCore(string exeDir)
        {
            string trimmed = exeDir.TrimEnd('\\', '/');
            if (trimmed.EndsWith("\\bin", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(Directory.GetParent(trimmed).FullName, "src")))
                ProjectRoot = Directory.GetParent(trimmed).FullName;
            else
                ProjectRoot = trimmed;

            UiDir = Directory.Exists(Path.Combine(ProjectRoot, "src", "ui")) ? Path.Combine(ProjectRoot, "src", "ui") : Path.Combine(ProjectRoot, "ui");
            SoundsDir = Directory.Exists(Path.Combine(ProjectRoot, "assets", "sounds")) ? Path.Combine(ProjectRoot, "assets", "sounds") : Path.Combine(ProjectRoot, "sounds");
            AutoClipsDir = Path.Combine(SoundsDir, "autoclips");
            AutoClipsIndexPath = Path.Combine(AutoClipsDir, "autoclips.json");
            ConfigPath = Path.Combine(ProjectRoot, "config", "settings.json");
            TriggersPath = Path.Combine(ProjectRoot, "config", "triggers.json");
            SpeakersPath = Path.Combine(ProjectRoot, "config", "speakers.json");
            AiSpeakScript = Path.Combine(ProjectRoot, "scripts", "ai-voice", "speak.mjs");
            AiWriterScript = Path.Combine(ProjectRoot, "scripts", "ai-voice", "ai-writer.mjs");

            NodeExe = ResolveNodeExecutable();
            NeuralTtsAvailable = File.Exists(AiSpeakScript) && File.Exists(Path.Combine(ProjectRoot, "scripts", "ai-voice", "node_modules", "msedge-tts", "package.json"));

            Directory.CreateDirectory(SoundsDir);
            Directory.CreateDirectory(AutoClipsDir);
            Directory.CreateDirectory(Path.Combine(ProjectRoot, "config"));

            LoadSettings();
            Triggers = new ReactiveRuleStore(TriggersPath);
            Speakers = new SquadSpeakerRegistry(SpeakersPath);
            Vault = new WordVaultStore(Path.Combine(SoundsDir, "wordvault"), Path.Combine(ProjectRoot, "config", "wordvault.json"));
            Cs2Chat = new Cs2ChatBridge();
            Cs2Chat.AutoSendCooldownSec = Cs2ChatCooldownSec;
            Cs2Gsi = new Cs2GsiBridge(Path.Combine(ProjectRoot, "config", "cs2_gsi_token.txt"));
            Cs2Gsi.OnMatchEvent = HandleCs2GsiMatchEvent;
            Cs2Gsi.OnSafeChatWindow = HandleCs2SafeChatWindow;
            try
            {
                string cfgDir = Cs2Chat.ResolveCs2CfgDir();
                if (!string.IsNullOrEmpty(cfgDir)) Cs2Gsi.EnsureGsiConfigInstalled(cfgDir);
            }
            catch { }
            Updater = new TalkboyAutoUpdater(ProjectRoot, delegate { try { Dispose(); } catch { } });
            LoadAutoClipsIndex();
            PreStageLatestClipForCs2Chat();
            _micProvider.Sidetone = _sidetone;

            MediaFoundationApi.Startup();
            RefreshAndStartAudio(false);
            _watchdogTimer = new System.Threading.Timer(WatchdogTick, null, 2500, 2500);
            _sttTimer = new System.Threading.Timer(SttFastTick, null, 600, 350);
            ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(900); EnsureLocalAiDaemonRunning(); Thread.Sleep(1200); BackfillAutoClipSpeakers(false); BackfillAutoClipsIntoVault(); ConsolidateSpeakers(); });
        }

        private static string ResolveNodeExecutable()
        {
            string[] candidates = new string[]
            {
                @"C:\Program Files\nodejs\node.exe",
                @"C:\Program Files (x86)\nodejs\node.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\nodejs\node.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"nvm\nodejs\node.exe")
            };
            foreach (var c in candidates) if (File.Exists(c)) return c;
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in pathEnv.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string clean = dir.Trim().Trim('"');
                    if (string.IsNullOrEmpty(clean)) continue;
                    string p = Path.Combine(clean, "node.exe");
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
            return "node";
        }

        // Fast <1ms kernel TCP listener probe: stays TRUE even while ai-daemon.mjs's single JS thread is busy running ONNX!
        private static bool IsLocalTcpPortOpen(int port)
        {
            try
            {
                using (var tcp = new System.Net.Sockets.TcpClient())
                {
                    IAsyncResult ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                    bool connected = ar.AsyncWaitHandle.WaitOne(250);
                    if (!connected) return false;
                    tcp.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        // Auto-respawn guard for ai-daemon.mjs (port 42070): guarantees Whisper/Parakeet & Local AI never stay offline!
        private void EnsureLocalAiDaemonRunning()
        {
            if (_tearingDown) return;
            if (IsLocalTcpPortOpen(42070)) return;

            if ((DateTime.UtcNow - _lastAiDaemonSpawnUtc).TotalSeconds < 22.0) return;
            string aiDir = Path.Combine(ProjectRoot, "scripts", "ai-voice");
            string daemonScript = Path.Combine(aiDir, "ai-daemon.mjs");
            if (!File.Exists(daemonScript) || !Directory.Exists(Path.Combine(aiDir, "node_modules"))) return;

            string nodeBin = ResolveNodeExecutable();
            if (nodeBin != "node" && !File.Exists(nodeBin)) return;

            _lastAiDaemonSpawnUtc = DateTime.UtcNow;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = nodeBin,
                    Arguments = "--expose-gc --max-old-space-size=1536 \"" + daemonScript + "\"",
                    WorkingDirectory = aiDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }
            catch { }
        }

        private void SetIgnoreLoopbackMs(int ms)
        {
            Interlocked.Exchange(ref _ignoreLoopbackUntilTicks, DateTime.UtcNow.AddMilliseconds(ms).Ticks);
        }

        private bool IsIgnoringLoopback()
        {
            return DateTime.UtcNow.Ticks < Interlocked.Read(ref _ignoreLoopbackUntilTicks);
        }

        // Full Persistent Settings (UTF-8 without BOM)
        private void LoadSettings()
        {
            if (!File.Exists(ConfigPath)) return;
            try
            {
                string raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
                var cfg = JsonHelper.Deserialize<Dictionary<string, object>>(raw);
                if (cfg == null) return;

                if (cfg.ContainsKey("autoClipEnabled")) AutoClipEnabled = Convert.ToBoolean(cfg["autoClipEnabled"]);
                if (cfg.ContainsKey("autoClipThreshold")) AutoClipThreshold = Math.Max(35, Math.Min(90, Convert.ToInt32(cfg["autoClipThreshold"])));
                if (cfg.ContainsKey("autoEchoGold")) AutoEchoGold = Convert.ToBoolean(cfg["autoEchoGold"]);
                if (cfg.ContainsKey("autoEchoMode"))
                {
                    string em = (Convert.ToString(cfg["autoEchoMode"]) ?? "smart").Trim().ToLowerInvariant();
                    if (em == "smart" || em == "lore" || em == "cs2" || em == "slop" || em == "cuts" || em == "slow") AutoEchoMode = em;
                }
                if (cfg.ContainsKey("voiceSourceMode"))
                {
                    string vs = (Convert.ToString(cfg["voiceSourceMode"]) ?? "both").Trim().ToLowerInvariant();
                    if (vs == "both" || vs == "discord" || vs == "me") VoiceSourceMode = vs;
                }
                if (cfg.ContainsKey("gameLoreOverride"))
                {
                    string go = (Convert.ToString(cfg["gameLoreOverride"]) ?? "auto").Trim().ToLowerInvariant();
                    if (!string.IsNullOrEmpty(go)) GameLoreOverride = go;
                }
                if (cfg.ContainsKey("autoCs2Chat")) AutoCs2Chat = Convert.ToBoolean(cfg["autoCs2Chat"]);
                if (cfg.ContainsKey("cs2ChatChannel"))
                {
                    string cc = (Convert.ToString(cfg["cs2ChatChannel"]) ?? "all").Trim().ToLowerInvariant();
                    if (cc == "all" || cc == "team") Cs2ChatChannel = cc;
                }
                if (cfg.ContainsKey("cs2ChatStyle"))
                {
                    string cs = (Convert.ToString(cfg["cs2ChatStyle"]) ?? "discord").Trim().ToLowerInvariant();
                    if (cs == "discord" || cs == "raw" || cs == "attribution" || cs == "radio" || cs == "caught" || cs == "metaglasses") Cs2ChatStyle = cs;
                }
                if (cfg.ContainsKey("cs2ChatIncludeSelf")) Cs2ChatIncludeSelf = Convert.ToBoolean(cfg["cs2ChatIncludeSelf"]);
                if (cfg.ContainsKey("cs2ChatFilter")) Cs2ChatFilter = Convert.ToBoolean(cfg["cs2ChatFilter"]);
                if (cfg.ContainsKey("cs2ChatCooldownSec")) Cs2ChatCooldownSec = Math.Max(3, Math.Min(90, Convert.ToInt32(cfg["cs2ChatCooldownSec"])));
                if (cfg.ContainsKey("cs2ChatTiming"))
                {
                    string ct = (Convert.ToString(cfg["cs2ChatTiming"]) ?? "instant").Trim().ToLowerInvariant();
                    if (ct == "instant" || ct == "safe") Cs2ChatTiming = ct;
                }
                if (cfg.ContainsKey("cs2GsiTrolls")) Cs2GsiTrolls = Convert.ToBoolean(cfg["cs2GsiTrolls"]);
                if (cfg.ContainsKey("cs2GsiChat")) Cs2GsiChat = Convert.ToBoolean(cfg["cs2GsiChat"]);
                if (cfg.ContainsKey("vaultAutoArchive")) VaultAutoArchive = Convert.ToBoolean(cfg["vaultAutoArchive"]);
                if (cfg.ContainsKey("autoClipTriggers")) AutoClipTriggers = Convert.ToString(cfg["autoClipTriggers"]) ?? "";

                if (cfg.ContainsKey("captureMode"))
                {
                    string cm = (Convert.ToString(cfg["captureMode"]) ?? "discord").ToLowerInvariant();
                    if (cm == "discord" || cm == "speakers") CaptureMode = cm;
                }
                if (cfg.ContainsKey("voiceFocus")) VoiceFocus = Convert.ToBoolean(cfg["voiceFocus"]);
                if (cfg.ContainsKey("voiceBand")) VoiceBand = Convert.ToString(cfg["voiceBand"]) ?? "all";
                if (cfg.ContainsKey("pauseGapMs")) PauseGapMs = Math.Max(150, Math.Min(1200, Convert.ToInt32(cfg["pauseGapMs"])));

                if (cfg.ContainsKey("micPassthrough")) MicPassthrough = Convert.ToBoolean(cfg["micPassthrough"]);
                if (cfg.ContainsKey("duckMic")) DuckMicWhilePlaying = Convert.ToBoolean(cfg["duckMic"]);
                if (cfg.ContainsKey("autoTrim")) AutoTrimSilence = Convert.ToBoolean(cfg["autoTrim"]);
                if (cfg.ContainsKey("micGain")) MicGain = Math.Max(0.2f, Math.Min(2.0f, Convert.ToSingle(cfg["micGain"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("discordVol")) DiscordVolume = Math.Max(0.1f, Math.Min(1.5f, Convert.ToSingle(cfg["discordVol"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("monitorVol")) MonitorVolume = Math.Max(0f, Math.Min(1.2f, Convert.ToSingle(cfg["monitorVol"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("ambienceVol")) AmbienceVolume = Math.Max(0f, Math.Min(1.0f, Convert.ToSingle(cfg["ambienceVol"], CultureInfo.InvariantCulture)));

                if (cfg.ContainsKey("labPitch")) _micProvider.LabPitch = Math.Max(-12f, Math.Min(12f, Convert.ToSingle(cfg["labPitch"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("labCrunch")) _micProvider.LabCrunch = Math.Max(0f, Math.Min(1f, Convert.ToSingle(cfg["labCrunch"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("labRadio")) _micProvider.LabRadio = Math.Max(0f, Math.Min(1f, Convert.ToSingle(cfg["labRadio"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("labEcho")) _micProvider.LabEcho = Math.Max(0f, Math.Min(1f, Convert.ToSingle(cfg["labEcho"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("labRobot")) _micProvider.LabRobot = Math.Max(0f, Math.Min(1f, Convert.ToSingle(cfg["labRobot"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("labBass")) _micProvider.LabBass = Math.Max(0f, Math.Min(1f, Convert.ToSingle(cfg["labBass"], CultureInfo.InvariantCulture)));
                if (cfg.ContainsKey("labLag")) _micProvider.LabLag = Math.Max(0f, Math.Min(1f, Convert.ToSingle(cfg["labLag"], CultureInfo.InvariantCulture)));

                if (cfg.ContainsKey("selectedLoopbackId")) SelectedLoopbackId = Convert.ToString(cfg["selectedLoopbackId"]) ?? "";
                if (cfg.ContainsKey("selectedMicId")) SelectedMicId = Convert.ToString(cfg["selectedMicId"]) ?? "";
                if (cfg.ContainsKey("selectedDiscordOutId")) SelectedDiscordOutId = Convert.ToString(cfg["selectedDiscordOutId"]) ?? "";
                if (cfg.ContainsKey("selectedMonitorOutId")) SelectedMonitorOutId = Convert.ToString(cfg["selectedMonitorOutId"]) ?? "";
            }
            catch { }
        }

        public void SaveSettings()
        {
            lock (_settingsLock)
            {
                try
                {
                    var cfg = new Dictionary<string, object>();
                    cfg["autoClipEnabled"] = AutoClipEnabled;
                    cfg["autoClipThreshold"] = AutoClipThreshold;
                    cfg["autoEchoGold"] = AutoEchoGold;
                    cfg["autoEchoMode"] = AutoEchoMode ?? "smart";
                    cfg["voiceSourceMode"] = VoiceSourceMode ?? "both";
                    cfg["gameLoreOverride"] = GameLoreOverride ?? "auto";
                    cfg["autoCs2Chat"] = AutoCs2Chat;
                    cfg["cs2ChatChannel"] = Cs2ChatChannel ?? "all";
                    cfg["cs2ChatStyle"] = Cs2ChatStyle ?? "discord";
                    cfg["cs2ChatIncludeSelf"] = Cs2ChatIncludeSelf;
                    cfg["cs2ChatFilter"] = Cs2ChatFilter;
                    cfg["cs2ChatCooldownSec"] = Cs2ChatCooldownSec;
                    cfg["cs2ChatTiming"] = Cs2ChatTiming ?? "instant";
                    cfg["cs2GsiTrolls"] = Cs2GsiTrolls;
                    cfg["cs2GsiChat"] = Cs2GsiChat;
                    cfg["vaultAutoArchive"] = VaultAutoArchive;
                    cfg["autoClipTriggers"] = AutoClipTriggers ?? "";
                    cfg["captureMode"] = CaptureMode;
                    cfg["voiceFocus"] = VoiceFocus;
                    cfg["voiceBand"] = VoiceBand;
                    cfg["pauseGapMs"] = PauseGapMs;
                    cfg["micPassthrough"] = MicPassthrough;
                    cfg["duckMic"] = DuckMicWhilePlaying;
                    cfg["autoTrim"] = AutoTrimSilence;
                    cfg["micGain"] = Math.Round(MicGain, 2);
                    cfg["discordVol"] = Math.Round(DiscordVolume, 2);
                    cfg["monitorVol"] = Math.Round(MonitorVolume, 2);
                    cfg["ambienceVol"] = Math.Round(AmbienceVolume, 2);
                    cfg["labPitch"] = Math.Round(_micProvider.LabPitch, 1);
                    cfg["labCrunch"] = Math.Round(_micProvider.LabCrunch, 2);
                    cfg["labRadio"] = Math.Round(_micProvider.LabRadio, 2);
                    cfg["labEcho"] = Math.Round(_micProvider.LabEcho, 2);
                    cfg["labRobot"] = Math.Round(_micProvider.LabRobot, 2);
                    cfg["labBass"] = Math.Round(_micProvider.LabBass, 2);
                    cfg["labLag"] = Math.Round(_micProvider.LabLag, 2);
                    cfg["selectedLoopbackId"] = SelectedLoopbackId ?? "";
                    cfg["selectedMicId"] = SelectedMicId ?? "";
                    cfg["selectedDiscordOutId"] = SelectedDiscordOutId ?? "";
                    cfg["selectedMonitorOutId"] = SelectedMonitorOutId ?? "";

                    string tmp = ConfigPath + ".tmp";
                    File.WriteAllText(tmp, JsonHelper.Serialize(cfg), new UTF8Encoding(false));
                    File.Copy(tmp, ConfigPath, true);
                    try { File.Delete(tmp); } catch { }
                }
                catch { }
            }
        }

        private void WatchdogTick(object state)
        {
            if (_tearingDown) return;
            try
            {
                _watchdogAiTickCounter++;
                if (_watchdogAiTickCounter >= 4) // every ~10 seconds, verify port 42070 Local AI daemon is alive!
                {
                    _watchdogAiTickCounter = 0;
                    ThreadPool.QueueUserWorkItem(delegate { EnsureLocalAiDaemonRunning(); });
                }

                if (_micNeedsRecovery) { _micNeedsRecovery = false; RestartMicOnly(); }
                if (string.Equals(CaptureMode, "discord", StringComparison.OrdinalIgnoreCase))
                {
                    uint rootPid = ProcessTreeHelper.FindDiscordRootPid();
                    bool needRestart = (rootPid > 0)
                        ? (_discordProcessCapture == null || !_discordProcessCapture.IsRunning || CapturedDiscordPid != rootPid)
                        : (_discordProcessCapture != null);
                    if (needRestart) RestartLoopbackOnly();

                    // Self-Heal Guard A: if Process_Loopback is attached (e.g. USB Mixer / Voicemeeter / Admin Discord / Win10)
                    // and has never delivered audio while Discord's Windows AudioSession meter IS actively playing (>1.2%),
                    // automatically switch to direct endpoint capture on Discord's exact Mixer Chat / Speaker device!
                    if (!needRestart && DiscordProcessIsolated && !_processLoopbackEverHeardAudio && LoopbackLevel < 0.0015f)
                    {
                        string activeDiscDevId;
                        string activeDiscDevName;
                        float rawSessionPeak;
                        if (TryFindDiscordAudioSessionEndpoint(out activeDiscDevId, out activeDiscDevName, out rawSessionPeak) && rawSessionPeak > 0.012f)
                        {
                            if (!string.IsNullOrEmpty(activeDiscDevId)) SelectedLoopbackId = activeDiscDevId;
                            CaptureMode = "speakers";
                            VoiceFocus = true;
                            RestartLoopbackOnly();
                            SaveSettings();
                            LastActionMsg = "Auto-healed Discord In -> capturing Mixer/Chat bus (" + activeDiscDevName + ")!";
                        }
                    }
                }
                else if (string.Equals(CaptureMode, "speakers", StringComparison.OrdinalIgnoreCase) && LoopbackLevel < 0.0015f)
                {
                    // Self-Heal Guard B (Multi-Bus Mixers like GoXLR / Fifine SC3 / Wave Link / Voicemeeter / Sonar):
                    // If currently capturing System/Game bus (0% Discord) while Discord is actively playing on the Mixer's Chat bus,
                    // automatically follow Discord onto its active Chat bus!
                    string activeDiscDevId;
                    string activeDiscDevName;
                    float rawSessionPeak;
                    if (TryFindDiscordAudioSessionEndpoint(out activeDiscDevId, out activeDiscDevName, out rawSessionPeak) &&
                        !string.IsNullOrEmpty(activeDiscDevId) &&
                        !string.Equals(activeDiscDevId, SelectedLoopbackId, StringComparison.OrdinalIgnoreCase) &&
                        rawSessionPeak > 0.015f)
                    {
                        SelectedLoopbackId = activeDiscDevId;
                        RestartLoopbackOnly();
                        SaveSettings();
                        LastActionMsg = "Mixer Auto-Lock -> switched Discord In to active bus (" + activeDiscDevName + ")!";
                    }
                }

                // Stealth Background Gaslight Timer: fires subtle room/OS cues underneath open mic without cutting voice!
                string gm = StealthGaslightMode;
                if (!string.IsNullOrEmpty(gm) && gm != "off")
                {
                    bool fireNow = false;
                    lock (_gaslightLock)
                    {
                        if (DateTime.UtcNow >= _nextGaslightUtc)
                        {
                            fireNow = true;
                            int minSec = (gm == "smoke") ? 24 : 30;
                            int maxSec = (gm == "smoke") ? 44 : 56;
                            _nextGaslightUtc = DateTime.UtcNow.AddSeconds(_gaslightRng.Next(minSec, maxSec));
                        }
                    }
                    if (fireNow) FireGaslightCue(gm, false);
                }
            }
            catch { }
        }

        // Fast 350ms real-time streaming STT + instant Auto-Clipper loop (0% GPU — NVIDIA Parakeet TDT v2 on CPU)
        private void SttFastTick(object state)
        {
            if (_tearingDown) return;
            if (Interlocked.CompareExchange(ref _sttBusy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { RunRealtimeSttAndAutoClip(); }
                catch { }
                finally { Interlocked.Exchange(ref _sttBusy, 0); }
            });
        }

        private RingBufferFloat GetRingForOrigin(string origin)
        {
            return string.Equals(origin, "mic", StringComparison.OrdinalIgnoreCase) ? _micRing : _loopbackRing;
        }

        // Merges spoken phrases from Discord teammates AND Zach's physical headset mic according to VoiceSourceMode ("both" | "discord" | "me")
        private List<Dictionary<string, object>> GetMergedPhrases(out List<Dictionary<string, object>> timelineOut)
        {
            string vm = (VoiceSourceMode ?? "both").ToLowerInvariant();
            bool useDiscord = (vm != "me");
            bool useMic = (vm != "discord");

            Dictionary<string, object> dSnap = useDiscord ? _loopbackRing.AnalyzePhrases(PauseGapMs) : null;
            Dictionary<string, object> mSnap = useMic ? _micRing.AnalyzePhrases(PauseGapMs) : null;

            var merged = new List<Dictionary<string, object>>();
            if (dSnap != null && dSnap.ContainsKey("phrases"))
            {
                var dl = dSnap["phrases"] as List<Dictionary<string, object>>;
                if (dl != null)
                {
                    foreach (var item in dl)
                    {
                        var clone = new Dictionary<string, object>(item);
                        clone["origin"] = "discord";
                        clone["id"] = "d_" + Convert.ToString(item["id"]);
                        merged.Add(clone);
                    }
                }
            }
            if (mSnap != null && mSnap.ContainsKey("phrases"))
            {
                var ml = mSnap["phrases"] as List<Dictionary<string, object>>;
                if (ml != null)
                {
                    foreach (var item in ml)
                    {
                        double dur = Convert.ToDouble(item["durSec"], CultureInfo.InvariantCulture);
                        float pk = Convert.ToSingle(item["peak"], CultureInfo.InvariantCulture);
                        // Filter out short mechanical keyboard clicks / desk bumps on physical headset mic
                        if (dur < 0.44 || pk < 0.022f) continue;
                        var clone = new Dictionary<string, object>(item);
                        clone["origin"] = "mic";
                        clone["id"] = "m_" + Convert.ToString(item["id"]);
                        merged.Add(clone);
                    }
                }
            }

            merged.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                double aAgo = Convert.ToDouble(a["agoSec"], CultureInfo.InvariantCulture);
                double bAgo = Convert.ToDouble(b["agoSec"], CultureInfo.InvariantCulture);
                return aAgo.CompareTo(bAgo);
            });
            if (merged.Count > 12) merged = merged.GetRange(0, 12);

            var dTl = (dSnap != null && dSnap.ContainsKey("timeline")) ? (dSnap["timeline"] as List<Dictionary<string, object>>) : null;
            var mTl = (mSnap != null && mSnap.ContainsKey("timeline")) ? (mSnap["timeline"] as List<Dictionary<string, object>>) : null;
            if (dTl != null && mTl != null && dTl.Count > 0 && mTl.Count > 0)
            {
                int n = Math.Min(dTl.Count, mTl.Count);
                timelineOut = new List<Dictionary<string, object>>(n);
                for (int i = 0; i < n; i++)
                {
                    float dv = Convert.ToSingle(dTl[dTl.Count - n + i]["v"], CultureInfo.InvariantCulture);
                    float mv = Convert.ToSingle(mTl[mTl.Count - n + i]["v"], CultureInfo.InvariantCulture);
                    if (mv > dv && mv > 0.05f)
                    {
                        var bar = new Dictionary<string, object>();
                        bar["v"] = mv;
                        bar["t"] = "high"; // Gold/amber highlight when YOUR mic is talking on the timeline!
                        timelineOut.Add(bar);
                    }
                    else timelineOut.Add(dTl[dTl.Count - n + i]);
                }
            }
            else
            {
                timelineOut = dTl ?? mTl ?? new List<Dictionary<string, object>>();
            }
            return merged;
        }

        private void RunRealtimeSttAndAutoClip()
        {
            if (_tearingDown || IsPlaying()) { LiveSpeaking = false; return; }
            List<Dictionary<string, object>> unusedTl;
            var list = GetMergedPhrases(out unusedTl);
            if (list == null || list.Count == 0) { LiveSpeaking = false; return; }

            bool gameIsLive;
            string gameSrc;
            LiveGameLoreEngine.GetActiveGame(GameLoreOverride, out gameIsLive, out gameSrc);
            bool uiVisible = (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastUiForegroundPollTicks)) < TimeSpan.FromSeconds(1.8).Ticks;

            // 1. LIVE STREAMING CAPTIONS:
            // Skip mid-sentence partial re-transcription whenever a game (CS2) is actively running or UI is in the background!
            // Completed phrases still transcribe immediately 350ms after speech ends, cutting background CPU usage by ~95%!
            var newest = list[0];
            string newestOrigin = newest.ContainsKey("origin") ? Convert.ToString(newest["origin"]) : "discord";
            bool newestIsMic = string.Equals(newestOrigin, "mic", StringComparison.OrdinalIgnoreCase);
            double newestAgo = Convert.ToDouble(newest["agoSec"]);
            double newestDur = Convert.ToDouble(newest["durSec"]);
            float newestPeak = Convert.ToSingle(newest["peak"]);
            long newestSf = Convert.ToInt64(newest["startFrame"]);
            long newestEf = Convert.ToInt64(newest["endFrame"]);

            if (newestAgo <= 0.65 && newestDur >= (newestIsMic ? 0.44 : 0.35) && newestPeak >= (newestIsMic ? 0.022f : 0.014f))
            {
                LiveSpeaking = (newestAgo <= 0.45);
                if (!gameIsLive && uiVisible)
                {
                    bool grewEnough = (newestOrigin != _lastLiveOrigin) || (newestSf != _lastLiveStartFrame) || ((newestEf - _lastLiveEndFrame) >= 64800); // >= 1.35s throttle
                    if (grewEnough)
                    {
                        _lastLiveOrigin = newestOrigin;
                        _lastLiveStartFrame = newestSf;
                        _lastLiveEndFrame = newestEf;
                        long winSf = Math.Max(newestSf, newestEf - 48000L * 4);
                        float[] liveStereo = GetRingForOrigin(newestOrigin).ReadFrameRange(winSf, newestEf);
                        if (liveStereo != null && liveStereo.Length >= 4800)
                        {
                            int ms;
                            List<Dictionary<string, object>> unusedW;
                            string partial = TranscribeStereoDetailed(liveStereo, out ms, out unusedW, true);
                            if (!string.IsNullOrWhiteSpace(partial))
                            {
                                LiveCaption = partial;
                                LiveCaptionOrigin = newestOrigin;
                                LiveCaptionMs = ms;
                                Interlocked.Exchange(ref _liveCaptionStartFrame, newestSf);
                                Interlocked.Exchange(ref _liveCaptionEndFrame, newestEf);
                                Interlocked.Exchange(ref _liveCaptionUtcTicks, DateTime.UtcNow.Ticks);
                            }
                        }
                    }
                }
            }
            else
            {
                LiveSpeaking = false;
            }

            // 2. INSTANT COMPLETED-PHRASE FINALIZATION + AUTO-CLIPPER (reacts at 0.35s pause across BOTH Discord & Your Mic!)
            ScanForGoldMoments(list);
        }

        private void LoadAutoClipsIndex()
        {
            lock (_autoClipLock)
            {
                _autoClips.Clear();
                if (!File.Exists(AutoClipsIndexPath)) return;
                try
                {
                    string raw = File.ReadAllText(AutoClipsIndexPath, Encoding.UTF8);
                    if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
                    var list = JsonHelper.Deserialize<List<Dictionary<string, object>>>(raw);
                    if (list != null)
                    {
                        foreach (var item in list)
                        {
                            string f = item.ContainsKey("file") ? Convert.ToString(item["file"]) : "";
                            if (!string.IsNullOrEmpty(f) && File.Exists(Path.Combine(AutoClipsDir, Path.GetFileName(f))))
                                _autoClips.Add(item);
                        }
                    }
                }
                catch { }
            }
        }

        private void SaveAutoClipsIndexLocked()
        {
            try { File.WriteAllText(AutoClipsIndexPath, JsonHelper.Serialize(_autoClips), new UTF8Encoding(false)); } catch { }
        }

        private static readonly string[] HighGoldPhrases = new string[]
        {
            "what the fuck", "holy shit", "oh my god", "no way", "no shot", "clip that", "are you serious",
            "what the hell", "bro what", "my eyes", "one hp", "team flash", "nice flash", "let's go", "shut up",
            "shut the fuck up", "what is he doing", "what are you doing", "how did", "you're trolling",
            "are you blind", "nice aim", "fuck off", "i'm dead", "you're cooked", "behind you", "he's one",
            "get out", "my bad", "be for real"
        };

        private static readonly string[] GoldKeywords = new string[]
        {
            "fuck", "shit", "damn", "wtf", "bitch", "stupid", "idiot", "whiff", "trash", "cheating",
            "hacking", "walling", "aimbot", "blind", "clutch", "tweaking", "tripping", "cooked", "fried", "bruh", "bro",
            "crazy", "insane", "screaming", "deadass", "pause", "sus", "cap", "hell", "ass", "uninstall",
            "silver", "bot", "mald", "crying", "laughing", "awful", "horrible", "terrible", "pathetic",
            "flashed", "flash", "smoke", "awp", "deagle", "knife", "headshot", "lag", "ping", "dude", "man",
            "baiting", "selling", "choking", "troll", "trolling", "toxic", "carry", "ace", "weird", "aim", "dead", "clip"
        };

        private static readonly string[] BoringFiller = new string[]
        {
            "okay", "ok", "yeah", "yes", "no", "uh", "um", "hmm", "wait", "thank you", "thanks", "you", "bye", "hello"
        };

        private bool OverlapsClippedRangeLocked(long sf, long ef, bool isMic)
        {
            var ranges = isMic ? _clippedRangesMic : _clippedRanges;
            long len = Math.Max(1L, ef - sf);
            for (int i = 0; i < ranges.Count; i++)
            {
                long a = Math.Max(sf, ranges[i][0]);
                long b = Math.Min(ef, ranges[i][1]);
                if (b > a && ((double)(b - a) / len) >= 0.45) return true;
            }
            return false;
        }

        private void ScanForGoldMoments(List<Dictionary<string, object>> list)
        {
            if (_tearingDown || IsPlaying() || list == null || list.Count == 0) return;

            bool gameIsLive;
            string gameSrc;
            GameLoreProfile activeGame = LiveGameLoreEngine.GetActiveGame(GameLoreOverride, out gameIsLive, out gameSrc);
            bool hasActiveGame = gameIsLive || (!string.IsNullOrEmpty(GameLoreOverride) && !string.Equals(GameLoreOverride, "auto", StringComparison.OrdinalIgnoreCase));

            int checkedThisTick = 0;
            for (int idx = 0; idx < list.Count; idx++)
            {
                if (checkedThisTick >= 2) break;
                var p = list[idx];
                string id = Convert.ToString(p["id"]);
                string origin = p.ContainsKey("origin") ? Convert.ToString(p["origin"]) : "discord";
                bool isMic = string.Equals(origin, "mic", StringComparison.OrdinalIgnoreCase);
                RingBufferFloat ring = GetRingForOrigin(origin);

                double ago = Convert.ToDouble(p["agoSec"]);
                double dur = Convert.ToDouble(p["durSec"]);
                float peak = Convert.ToSingle(p["peak"]);
                long sf = Convert.ToInt64(p["startFrame"]);
                long ef = Convert.ToInt64(p["endFrame"]);

                if (ago < 0.35 || ago > 16.0) continue;
                if (dur < 0.50 || dur > 8.0 || peak < (isMic ? 0.022f : 0.014f)) continue;

                lock (_autoClipLock)
                {
                    if (_autoClipChecked.Contains(id) || OverlapsClippedRangeLocked(sf, ef, isMic)) continue;
                    if (_autoClipChecked.Count > 240) _autoClipChecked.Clear();
                    _autoClipChecked.Add(id);
                }

                checkedThisTick++;

                // Transcribe immediately via Parakeet TDT (caches BOTH text and word timestamps in one single pass!)
                var tx = TranscribePhraseFrames(sf, ef, origin);
                string quote = (tx != null && tx.ContainsKey("text")) ? Convert.ToString(tx["text"]).Trim() : "";
                var cachedPhraseWords = (tx != null && tx.ContainsKey("words")) ? (tx["words"] as List<Dictionary<string, object>>) : null;

                // Identify WHO spoke this phrase (ground-truth spk_self on mic, fast ~25ms WeSpeaker CAM++ on Discord!)
                string phraseSpkId = isMic ? "spk_self" : "";
                if (!isMic && Speakers != null && !string.IsNullOrWhiteSpace(quote) && dur >= 0.70)
                {
                    float[] spkBuf = ring.ReadFrameRange(sf, ef);
                    if (spkBuf != null && spkBuf.Length >= 9600)
                    {
                        float[] tmpEmb; double tl, ts, tsg, tsn;
                        if (AnalyzeAudioBufferNeural(spkBuf, out tmpEmb, out tl, out ts, out tsg, out tsn, false) && tmpEmb != null)
                        {
                            phraseSpkId = Speakers.IdentifyLiveEmbedding(tmpEmb, false);
                        }
                    }
                }
                if (!string.IsNullOrEmpty(phraseSpkId))
                {
                    lock (_txLock)
                    {
                        if (_phraseSpeakerCache.Count > 100) _phraseSpeakerCache.Clear();
                        _phraseSpeakerCache[id] = phraseSpkId;
                    }
                }

                if (idx == 0 && !string.IsNullOrWhiteSpace(quote))
                {
                    LiveCaption = quote;
                    LiveCaptionOrigin = origin;
                    LiveCaptionSpeakerId = phraseSpkId;
                    LiveCaptionSpeaker = (!string.IsNullOrEmpty(phraseSpkId) && Speakers != null) ? Speakers.GetSpeakerLabel(phraseSpkId) : (isMic ? "You" : "");
                    LiveCaptionSpeakerColor = (!string.IsNullOrEmpty(phraseSpkId) && Speakers != null) ? Speakers.GetSpeakerColor(phraseSpkId) : (isMic ? 3 : 0);
                    Interlocked.Exchange(ref _liveCaptionStartFrame, sf);
                    Interlocked.Exchange(ref _liveCaptionEndFrame, ef);
                    Interlocked.Exchange(ref _liveCaptionUtcTicks, DateTime.UtcNow.Ticks);
                }

                // Live Voice-Activated Reactive Triggers (fires instantly on keyword match when Master switch is ON!)
                if (!string.IsNullOrWhiteSpace(quote) && Triggers != null && Triggers.MasterEnabled && !IsPlaying())
                {
                    string matchedKw;
                    var rule = Triggers.TryMatchQuote(quote, out matchedKw);
                    if (rule != null)
                    {
                        ExecuteReactiveRule(rule, quote, sf, ef, false, matchedKw, origin);
                    }
                }

                if (!AutoClipEnabled) continue;

                // Separate adaptive loudness baseline for Physical Mic vs Discord Loopback so neither skews the other!
                bool baselineReady;
                float relPeak;
                if (isMic)
                {
                    baselineReady = (_micBaselineSamples >= 3);
                    float basePk = Math.Max(0.04f, _micBaselinePeak);
                    relPeak = baselineReady ? (peak / basePk) : 1.0f;
                    if (_micBaselineSamples == 0) _micBaselinePeak = Math.Max(0.04f, Math.Min(0.55f, peak));
                    else if (_micBaselineSamples < 3) _micBaselinePeak = Math.Max(0.04f, Math.Min(0.55f, _micBaselinePeak * 0.50f + peak * 0.50f));
                    else _micBaselinePeak = Math.Max(0.04f, Math.Min(0.55f, _micBaselinePeak * 0.85f + peak * 0.15f));
                    _micBaselineSamples++;
                }
                else
                {
                    baselineReady = (_baselineSamples >= 3);
                    float basePk = Math.Max(0.03f, _baselinePeak);
                    relPeak = baselineReady ? (peak / basePk) : 1.0f;
                    if (_baselineSamples == 0) _baselinePeak = Math.Max(0.03f, Math.Min(0.50f, peak));
                    else if (_baselineSamples < 3) _baselinePeak = Math.Max(0.03f, Math.Min(0.50f, _baselinePeak * 0.50f + peak * 0.50f));
                    else _baselinePeak = Math.Max(0.03f, Math.Min(0.50f, _baselinePeak * 0.85f + peak * 0.15f));
                    _baselineSamples++;
                }

                string lower = quote.ToLowerInvariant();

                if (lower.Contains("[blank") || lower.Contains("(music") || lower.Contains("[music") || lower.Contains("thank you for watching") || lower.Contains("subtitles"))
                    quote = "";

                string cleanAlpha = new string(lower.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '\'').ToArray()).Trim();
                string[] words = string.IsNullOrEmpty(cleanAlpha) ? new string[0] : cleanAlpha.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                bool isBoring = (words.Length == 0) || (words.Length == 1 && BoringFiller.Contains(words[0]));

                int score = 0;
                var reasons = new List<string>();
                if (isMic) reasons.Add("Your Mic");

                if ((baselineReady && relPeak >= 1.90f && peak >= 0.14f) || peak >= 0.52f) { score += 34; reasons.Add("Loud Yell"); }
                else if ((baselineReady && relPeak >= 1.45f && peak >= 0.10f) || peak >= 0.34f) { score += 22; reasons.Add("Hype Energy"); }
                else if ((baselineReady && relPeak >= 1.18f && peak >= 0.08f) || peak >= 0.22f) { score += 8; reasons.Add("Energetic"); }

                var mp = p["miniPeaks"] as float[];
                if (mp != null && mp.Length >= 8)
                {
                    float mpMax = 0.015f;
                    for (int i = 0; i < mp.Length; i++) if (mp[i] > mpMax) mpMax = mp[i];
                    int spikes = 0;
                    for (int i = 1; i < mp.Length - 1; i++)
                    {
                        float curN = mp[i] / mpMax;
                        float prevN = mp[i - 1] / mpMax;
                        if (curN > 0.62f && curN > prevN + 0.22f) spikes++;
                    }
                    if (spikes >= 2) { score += 16; reasons.Add("Laugh / Burst"); }
                }

                if (dur >= 0.80 && dur <= 4.6) score += 10;
                else if (dur >= 0.55 && dur <= 6.2) score += 6;

                int loreBoost = 0;
                string matchedLoreTag = "";

                if (!isBoring && words.Length >= 2)
                {
                    if (words.Length <= 10) score += 8;

                    int phraseHits = 0;
                    foreach (var hp in HighGoldPhrases) if (lower.Contains(hp)) phraseHits++;
                    if (phraseHits > 0) { score += Math.Min(48, phraseHits * 36); reasons.Add("Gold Reaction"); }

                    int kwHits = 0;
                    foreach (var kw in GoldKeywords)
                    {
                        if (words.Contains(kw) || lower.Contains(" " + kw + " ")) kwHits++;
                    }
                    if (kwHits > 0)
                    {
                        score += Math.Min(40, kwHits * 20);
                        if (!reasons.Contains("Gold Reaction")) reasons.Add("Funny Quote");
                    }

                    // Distinct Active-Game Lore Keyword Boost (CS2, Deadlock, Halo, Division 2, Helldivers, Valorant, Tarkov, etc.)
                    if (hasActiveGame)
                    {
                        loreBoost = LiveGameLoreEngine.ScoreActiveGameLore(activeGame, lower, out matchedLoreTag);
                        if (loreBoost > 0)
                        {
                            score += loreBoost;
                            reasons.Add(matchedLoreTag);
                        }
                    }

                    if (quote.Contains("!") || quote.Contains("?")) score += 10;
                }

                string trigSnapshot = AutoClipTriggers;
                if (!string.IsNullOrWhiteSpace(trigSnapshot) && !string.IsNullOrEmpty(lower))
                {
                    string[] triggers = trigSnapshot.Split(new char[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var tr in triggers)
                    {
                        string t = tr.Trim().ToLowerInvariant();
                        if (t.Length >= 2 && lower.Contains(t))
                        {
                            score += 48;
                            reasons.Add("Trigger: " + tr.Trim());
                            break;
                        }
                    }
                }

                // Fast 8ms CED-Tiny acoustic event pre-check ONLY when phrase needs laugh/scream boost to cross threshold!
                // Never run WeSpeaker CAM++ on non-gold phrases!
                float[] rawCandidate = null;
                float[] neuralEmb = null;
                double nLaugh = 0, nScream = 0, nSigh = 0, nSing = 0;
                bool needsAcousticBoost = (score < AutoClipThreshold) && (peak >= 0.12f) && (score >= AutoClipThreshold - 36 || words.Length <= 2);
                if (needsAcousticBoost)
                {
                    rawCandidate = ring.ReadFrameRange(sf, ef);
                    if (rawCandidate != null && rawCandidate.Length >= 4800)
                    {
                        AnalyzeAudioBufferNeural(rawCandidate, out neuralEmb, out nLaugh, out nScream, out nSigh, out nSing, true);
                        if (nLaugh >= 0.12) { score += 36; if (!reasons.Contains("AI Laugh")) reasons.Add("AI Laugh"); }
                        if (nScream >= 0.16) { score += 30; if (!reasons.Contains("AI Scream")) reasons.Add("AI Scream"); }
                    }
                }

                score = Math.Min(100, score);

                // On physical headset mic, never clip wordless desk/keyboard bumps unless CED-Tiny confirms real human Laugh or Scream!
                if (isMic && words.Length == 0 && nLaugh < 0.14 && nScream < 0.18) continue;
                if (isBoring && nLaugh < 0.12 && nScream < 0.16 && (!baselineReady || relPeak < 1.90f) && peak < 0.45f) continue;

                if (score >= AutoClipThreshold)
                {
                    lock (_autoClipLock)
                    {
                        if ((DateTime.UtcNow - _lastAutoClipUtc).TotalSeconds < _autoClipCooldownSec) continue;
                        if (OverlapsClippedRangeLocked(sf, ef, isMic)) continue;
                    }

                    float[] raw = rawCandidate ?? ring.ReadFrameRange(sf, ef);
                    if (raw == null || raw.Length < 4800) continue;

                    float[] clean = TalkboyDsp.Process(raw, 0f, 1f, "normal", 1.0f, VoiceFocus && !isMic, VoiceBand);
                    if (clean.Length < 4800) continue;

                    string displayQuote = !string.IsNullOrWhiteSpace(quote)
                        ? quote
                        : (nLaugh >= 0.12 ? string.Format("Wheeze Laugh ({0:0.0}s)", dur) : string.Format("Loud Moment ({0:0.0}s)", dur));
                    string slug = new string((!string.IsNullOrWhiteSpace(quote) ? quote.ToLowerInvariant() : "loud_moment")
                        .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
                    while (slug.Contains("--")) slug = slug.Replace("--", "-");
                    slug = slug.Trim('-');
                    if (slug.Length > 34) slug = slug.Substring(0, 34).Trim('-');
                    if (string.IsNullOrEmpty(slug)) slug = "gold";
                    string fileName = slug + "_" + DateTime.Now.ToString("HHmmss") + ".wav";
                    string fullPath = Path.Combine(AutoClipsDir, fileName);

                    // Save compact, universally playable 16-bit PCM WAV
                    TalkboyDsp.WritePcm16Wav(fullPath, clean);

                    // Fingerprint speaker: ground-truth "You" (spk_self) skips CAM++ (~8ms CED-Tiny only); Discord clips run CAM++ (~28ms)!
                    if (neuralEmb == null)
                    {
                        AnalyzeAudioBufferNeural(clean, out neuralEmb, out nLaugh, out nScream, out nSigh, out nSing, isMic);
                    }
                    string assignedSpk = "";
                    if (Speakers != null)
                    {
                        assignedSpk = Speakers.AssignClip(fileName, neuralEmb, dur, nLaugh, nScream, nSigh, nSing, peak, displayQuote, isMic);
                    }

                    double clipDurSec = Math.Round((clean.Length / 2.0) / 48000.0, 2);

                    // Persist verbal clips into the long-term Real-Voice Word Vault (no more 25-clip amnesia wipe!)
                    if (VaultAutoArchive && Vault != null && cachedPhraseWords != null && cachedPhraseWords.Count > 0 && Cs2ChatBridge.IsSpokenVerbalQuote(quote))
                    {
                        string gBadge = hasActiveGame ? activeGame.ShortBadge : "";
                        Vault.ArchiveClip(fullPath, fileName, assignedSpk, origin, displayQuote, clipDurSec, peak, score, gBadge, cachedPhraseWords);
                    }
                    var entry = new Dictionary<string, object>();
                    entry["id"] = id;
                    entry["origin"] = origin;
                    entry["file"] = fileName;
                    entry["quote"] = displayQuote;
                    entry["score"] = score;
                    entry["reasons"] = reasons.Count > 0 ? string.Join(" • ", reasons.ToArray()) : "Punchy Moment";
                    entry["durSec"] = clipDurSec;
                    entry["peak"] = Math.Round(peak, 2);
                    entry["time"] = DateTime.Now.ToString("HH:mm:ss");
                    if (hasActiveGame) entry["game"] = activeGame.ShortBadge;

                    int echoThresh = (loreBoost > 0)
                        ? Math.Max(66, Math.Min(78, AutoClipThreshold + 8))
                        : Math.Max(72, Math.Min(82, AutoClipThreshold + 14));
                    bool willEcho = AutoEchoGold && score >= echoThresh && !IsPlaying();

                    lock (_autoClipLock)
                    {
                        var targetRanges = isMic ? _clippedRangesMic : _clippedRanges;
                        targetRanges.Add(new long[] { sf, ef });
                        if (targetRanges.Count > 40) targetRanges.RemoveAt(0);
                        _lastAutoClipUtc = DateTime.UtcNow;
                        _autoClipCooldownSec = willEcho ? Math.Max(7.0, clipDurSec + 3.5) : 4.5;
                        _autoClips.Insert(0, entry);
                        while (_autoClips.Count > 25)
                        {
                            var old = _autoClips[_autoClips.Count - 1];
                            _autoClips.RemoveAt(_autoClips.Count - 1);
                            try { File.Delete(Path.Combine(AutoClipsDir, Path.GetFileName(Convert.ToString(old["file"])))); } catch { }
                        }
                        SaveAutoClipsIndexLocked();
                    }

                    LastActionMsg = string.Format("AUTO-CLIPPED {0}({1} GOLD): \"{2}\"", isMic ? "[YOU] " : "", score, displayQuote);

                    // Auto-leak worthy quoted Discord Auto-Clips straight into CS2 in-game text chat (say / say_team)!
                    if (AutoCs2Chat && (!isMic || Cs2ChatIncludeSelf) && Cs2Chat != null && Cs2ChatBridge.IsSpokenVerbalQuote(quote))
                    {
                        string spkId = Speakers != null ? Speakers.GetClipSpeakerId(fileName) : "";
                        string spkLbl = (Speakers != null && !string.IsNullOrEmpty(spkId)) ? Speakers.GetSpeakerLabel(spkId) : "";
                        bool safeNow = (Cs2ChatTiming != "safe") || (Cs2Gsi == null) || Cs2Gsi.IsSafeToAutoChat();
                        string mapName = (Cs2Gsi != null) ? Cs2Gsi.GetActiveMapPretty() : "";
                        Cs2Chat.AutoSendCooldownSec = Cs2ChatCooldownSec;
                        string cs2Msg;
                        if (Cs2Chat.StageAndSendQuote(quote, spkLbl, Cs2ChatChannel, Cs2ChatStyle, true, true, Cs2ChatFilter, safeNow, mapName, out cs2Msg))
                        {
                            LastActionMsg = cs2Msg;
                        }
                        else if (!string.IsNullOrEmpty(cs2Msg))
                        {
                            LastActionMsg = cs2Msg;
                        }
                    }

                    if (willEcho)
                    {
                        ExecuteSmartAutoEchoGold(raw, clean, displayQuote, lower, clipDurSec, peak, nLaugh, nScream, isMic, activeGame, hasActiveGame, loreBoost > 0, cachedPhraseWords);
                    }
                    break;
                }
            }
        }

        // Dynamic Game-Lore & Multi-Style Auto-Echo Gold Director (reuses cached Parakeet word timestamps — 0ms extra STT!)
        private void ExecuteSmartAutoEchoGold(
            float[] rawStereo,
            float[] cleanStereo,
            string displayQuote,
            string lowerQuote,
            double durSec,
            float peak,
            double laughProb,
            double screamProb,
            bool isMic,
            GameLoreProfile activeGame,
            bool hasActiveGame,
            bool hitGameLore,
            List<Dictionary<string, object>> preWords)
        {
            try
            {
                List<Dictionary<string, object>> words = preWords;
                string mode = (AutoEchoMode ?? "smart").ToLowerInvariant();
                if ((words == null || words.Count == 0) && mode != "slow" && mode != "lore")
                {
                    int ms;
                    string tx = TranscribeStereoDetailed(cleanStereo, out ms, out words);
                    if (!string.IsNullOrWhiteSpace(tx) && string.IsNullOrWhiteSpace(displayQuote)) displayQuote = tx;
                }

                string style = LiveGameLoreEngine.PickSmartEchoStyle(
                    mode, hasActiveGame, hitGameLore, durSec, peak, laughProb, screamProb, lowerQuote, words);

                if (style == "game_sting")
                {
                    string stingId = LiveGameLoreEngine.PickContextualGameSting(activeGame, lowerQuote);
                    string stingLbl;
                    float[] stingEdit = GameAudioStings.RenderRealVoiceWithGameSting(cleanStereo, stingId, out stingLbl);
                    string shortQ = displayQuote.Length > 34 ? displayQuote.Substring(0, 34) + "..." : displayQuote;
                    LoadTape(stingEdit, stingLbl + ": " + shortQ, true);
                    PlayRawProcessed(stingEdit, false, false, string.Format("{0}: \"{1}\"", stingLbl, shortQ));
                }
                else if (style == "lore_line" || style == "lore_solo" || style == "lore_sting")
                {
                    RunActiveGameLoreEcho(displayQuote, isMic, cleanStereo, false, false);
                }
                else if (style == "metaglasses" || style == "slop" || style == "bleep" || style == "caught4k" || style == "reverbslam" || style == "whatchasay" || style == "mocking" || style == "brainrot")
                {
                    RunMemeCutCore(rawStereo, !isMic, displayQuote, words, style, false, false);
                }
                else
                {
                    LoadTape(rawStereo, "AUTO-GOLD: " + displayQuote, false);
                    PlayTape("talkboy", 0.78f, 0f, 1f, false, false);
                }
            }
            catch (Exception ex)
            {
                LastActionMsg = "Auto-Echo error: " + ex.Message;
            }
        }

        // Fires an Authentic In-Game Audio Sting (HEV Flatline / CS2 C4 Boom / Flashbang Tinnitus / Souls Bell)
        // OR an iconic 1.5s Game Culture / Radio Line — ZERO corny 8s "AI telemetry bot" essays!
        public Dictionary<string, object> RunActiveGameLoreEcho(string quoteOverride, bool isSelfHint, float[] liveVoiceStereo, bool monitorOnly, bool loadOnly)
        {
            try
            {
                bool isLive;
                string detSrc;
                GameLoreProfile game = LiveGameLoreEngine.GetActiveGame(GameLoreOverride, out isLive, out detSrc);

                string heard = !string.IsNullOrWhiteSpace(quoteOverride) ? quoteOverride.Trim() : GetFreshLiveCaption();
                float[] realVoice = liveVoiceStereo;
                if (realVoice == null || realVoice.Length < 4800)
                {
                    realVoice = ReadPhraseAudioByIndex(0);
                }
                if (string.IsNullOrWhiteSpace(heard))
                {
                    lock (_autoClipLock)
                    {
                        if (_autoClips.Count > 0)
                        {
                            heard = _autoClips[0].ContainsKey("quote") ? Convert.ToString(_autoClips[0]["quote"]) : "";
                        }
                    }
                }

                string lower = (heard ?? "").ToLowerInvariant();
                // If the live phrase explicitly hit a CS2/game audio moment AND we have their real voice clip,
                // hit their actual 1.0x voice with the authentic game audio sting (HEV Flatline / Flashbang / C4 / Vote-Kick / Defuse / AWP / Zeus)!
                bool preferPureGameSting = (realVoice != null && realVoice.Length >= 7200) &&
                    (lower.Contains("dead") || lower.Contains("died") || lower.Contains("flash") || lower.Contains("blind") || lower.Contains("my eyes") ||
                     lower.Contains("zeus") || lower.Contains("taser") || (game.Id == "cs2" && (lower.Contains("f1") || lower.Contains("vote kick") || lower.Contains("defuse") || lower.Contains("no kit"))));

                if (preferPureGameSting)
                {
                    string stingId = LiveGameLoreEngine.PickContextualGameSting(game, lower);
                    string stingLbl;
                    float[] stingBuf = GameAudioStings.RenderRealVoiceWithGameSting(realVoice, stingId, out stingLbl);
                    string sq = !string.IsNullOrWhiteSpace(heard) ? (heard.Length > 32 ? heard.Substring(0, 32) + "..." : heard) : game.ShortBadge;
                    string deckStingLbl = stingLbl + ": " + sq;
                    LoadTape(stingBuf, deckStingLbl, true);
                    if (loadOnly) LastActionMsg = "Loaded game audio cut -> " + deckStingLbl;
                    else PlayRawProcessed(stingBuf, false, monitorOnly, (monitorOnly ? "PREVIEW " : "") + deckStingLbl);
                    return GetStatusSnapshot();
                }

                GameLoreLine line = LiveGameLoreEngine.PickAuthenticLoreLine(game, heard);
                LastActionMsg = string.Format("Dropping [{0}]...", line.Tag);

                float[] loreVoice = SynthesizeVoiceSmart(line.Text, line.Voice, line.Persona, null, line.Style);
                if (loreVoice == null || loreVoice.Length < 480)
                {
                    LastActionMsg = "Lore voice returned empty audio.";
                    return GetStatusSnapshot();
                }

                float[] finalBuf = loreVoice;
                if (!string.IsNullOrEmpty(line.PostSting))
                {
                    finalBuf = TalkboySynth.Concat(loreVoice, TalkboySynth.Silence(0.04), GameAudioStings.GenerateById(line.PostSting));
                }

                string shortTxt = line.Text.Length > 36 ? line.Text.Substring(0, 36) + "..." : line.Text;
                string deckLbl = string.Format("{0}: {1}", line.Tag.ToUpperInvariant(), shortTxt);
                LoadTape(finalBuf, deckLbl, true);

                if (loadOnly)
                {
                    LastActionMsg = "Loaded -> " + deckLbl;
                }
                else
                {
                    PlayRawProcessed(finalBuf, false, monitorOnly, string.Format("{0}[{1}] \"{2}\"", monitorOnly ? "PREVIEW " : "", line.Tag, line.Text));
                }
            }
            catch (Exception ex) { LastActionMsg = "Game lore error: " + ex.Message; }
            return GetStatusSnapshot();
        }

        public Dictionary<string, object> GetGameLoreSnapshot()
        {
            bool isLive;
            string src;
            GameLoreProfile g = LiveGameLoreEngine.GetActiveGame(GameLoreOverride, out isLive, out src);
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["override"] = GameLoreOverride ?? "auto";
            res["activeId"] = g.Id;
            res["activeTitle"] = g.Title;
            res["activeBadge"] = g.ShortBadge;
            res["isLiveDetected"] = isLive;
            res["detectedSource"] = src;
            res["games"] = LiveGameLoreEngine.GetSupportedGamesList();
            return res;
        }

        private void PreStageLatestClipForCs2Chat()
        {
            if (Cs2Chat == null) return;
            try
            {
                string bestQuote = "";
                string bestSpk = "";
                lock (_autoClipLock)
                {
                    for (int i = 0; i < _autoClips.Count; i++)
                    {
                        var c = _autoClips[i];
                        bool isMic = c.ContainsKey("origin") && string.Equals(Convert.ToString(c["origin"]), "mic", StringComparison.OrdinalIgnoreCase);
                        if (isMic && !Cs2ChatIncludeSelf) continue;
                        string q = c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "";
                        string skipWhy;
                        bool worthy = Cs2ChatFilter ? Cs2ChatBridge.IsWorthyAutoLeakQuote(q, out skipWhy) : Cs2ChatBridge.IsSpokenVerbalQuote(q);
                        if (worthy)
                        {
                            bestQuote = q;
                            string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                            if (Speakers != null && !string.IsNullOrEmpty(fn))
                                bestSpk = Speakers.GetSpeakerLabel(Speakers.GetClipSpeakerId(fn));
                            break;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(bestQuote))
                {
                    string unused;
                    Cs2Chat.StageAndSendQuote(bestQuote, bestSpk, Cs2ChatChannel, Cs2ChatStyle, false, false, false, true, "", out unused);
                }
            }
            catch { }
        }

        private void HandleCs2SafeChatWindow()
        {
            if (Cs2Chat == null || !AutoCs2Chat) return;
            try
            {
                string msg;
                if (Cs2Chat.FlushPendingSafeQuote(out msg) && !string.IsNullOrEmpty(msg))
                    LastActionMsg = msg;
            }
            catch { }
        }

        private void HandleCs2GsiMatchEvent(Cs2GsiEventArgs ev)
        {
            if (ev == null || !Cs2GsiTrolls) return;
            try
            {
                if (!string.IsNullOrEmpty(ev.StingId) && !IsPlaying())
                {
                    float[] sfx = GameAudioStings.GenerateById(ev.StingId);
                    if (sfx != null && sfx.Length > 480)
                    {
                        PlayRawProcessed(sfx, false, false, "CS2 GSI [" + ev.Description + "] -> " + ev.StingId.ToUpperInvariant());
                    }
                }
                if (Cs2GsiChat && Cs2Chat != null && !string.IsNullOrEmpty(ev.SuggestedTeamChat))
                {
                    string mapName = Cs2Gsi != null ? Cs2Gsi.GetActiveMapPretty() : "";
                    string cs2Msg;
                    Cs2Chat.StageAndSendQuote(ev.SuggestedTeamChat, "", "team", "raw", true, false, false, true, mapName, out cs2Msg);
                }
            }
            catch { }
        }

        // ULTRA META GLASSES HYPE SLOP MODE:
        // Activates Meta Glasses POV Phonk Hype Slop auto-edits, viral POV CS2 chat leaks, fast 62+ sensitivity,
        // and optional live Meta Glasses POV temple-mic mode!
        public Dictionary<string, object> EnableUltraMetaSlopMode(bool enableLiveMic)
        {
            AutoClipEnabled = true;
            AutoClipThreshold = 62;
            AutoEchoGold = true;
            AutoEchoMode = "slop";
            AutoCs2Chat = true;
            Cs2ChatStyle = "metaglasses";
            Cs2ChatFilter = true;
            Cs2ChatCooldownSec = 10;
            if (Cs2Chat != null) Cs2Chat.AutoSendCooldownSec = 10;
            if (enableLiveMic) SetLiveMicFx("metaglasses");
            SaveSettings();
            PlayRawProcessed(StudioMemeEdits.GenMetaGlassesChime(), false, true, "ULTRA META GLASSES HYPE SLOP MODE ARMED — POV Phonk Slop + Meta Chat Active!");
            return GetStatusSnapshot();
        }

        // One-click CS2-Only Troll Mode: activates CS2 chat leaker + CS2-only audio stings/lore + curated CS2 voice triggers
        // + CS2 GSI event trolls while keeping ALL non-CS2 effects (mic voice changer, ambience, gaslight, auto-punctuate) OFF!
        public Dictionary<string, object> EnableCs2TrollsOnly()
        {
            // Turn OFF non-CS2 live trolls
            SetLiveMicFx("off");
            SetAmbience("off", null);
            SetStealthGaslight("off");
            SetAutoPunctuate("off");

            // Pin Auto-Clip + Auto-Echo + Lore strictly to CS2
            GameLoreOverride = "cs2";
            AutoClipEnabled = true;
            AutoEchoGold = true;
            AutoEchoMode = "lore"; // Strict game-lore + authentic game stings (NO random brainrot/spongebob/choir/slow-mo!)
            AutoCs2Chat = true;
            Cs2ChatFilter = true;
            Cs2GsiTrolls = true;
            if (Cs2Chat != null)
            {
                Cs2Chat.AutoSendCooldownSec = Cs2ChatCooldownSec;
                Cs2Chat.EnsureAutoexecBindsInstalled();
                string cfgDir = Cs2Chat.ResolveCs2CfgDir();
                if (Cs2Gsi != null && !string.IsNullOrEmpty(cfgDir)) Cs2Gsi.EnsureGsiConfigInstalled(cfgDir);
            }

            // Install curated CS2-only voice-activated rules & arm Triggers master switch
            if (Triggers != null)
            {
                var existing = Triggers.GetSnapshot();
                var arr = existing.ContainsKey("rules") ? (existing["rules"] as List<Dictionary<string, object>>) : null;
                if (arr != null)
                {
                    foreach (var r in arr)
                    {
                        string rid = r.ContainsKey("id") ? Convert.ToString(r["id"]) : "";
                        if (!string.IsNullOrEmpty(rid)) Triggers.DeleteRule(rid);
                    }
                }
                var cs2Rules = new[]
                {
                    new Dictionary<string, object> { { "id", "r_cs2_lag" },    { "name", "CS2 Lag / Subtick -> Fake Disconnect" },   { "keywords", "lag, lagging, my ping, high ping, packet loss, subtick, 64 tick, sixty four tick, hit reg" }, { "action", "sfx" }, { "target", "dc" },        { "line", "" }, { "cooldownSec", 22 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_flash" },  { "name", "CS2 Team Flash -> Flashbang Tinnitus" },   { "keywords", "team flash, nice flash, flashed me, full blind, i'm blind, im blind, my eyes" },                  { "action", "sfx" }, { "target", "flashbang" }, { "line", "" }, { "cooldownSec", 20 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_kick" },   { "name", "CS2 Vote Kick -> F1 Ballot Chime" },       { "keywords", "vote kick, kick him, kick me, press f1, f1 please, f1 bro, he's throwing, trolling" },              { "action", "sfx" }, { "target", "votekick" },  { "line", "" }, { "cooldownSec", 24 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_dead" },   { "name", "CS2 Death / 1HP Lie -> HEV Flatline" },    { "keywords", "i'm dead, im dead, i just died, one hp, he's low, hes low, one shot" },                           { "action", "sfx" }, { "target", "hev" },       { "line", "" }, { "cooldownSec", 20 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_bomb" },   { "name", "CS2 Bomb / Rush B -> C4 Detonation" },     { "keywords", "plant the bomb, bomb is down, rush b, going b, b site, a site" },                                 { "action", "sfx" }, { "target", "c4" },        { "line", "" }, { "cooldownSec", 24 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_defuse" }, { "name", "CS2 Defuse / No Kit -> Kit Chime" },       { "keywords", "defuse, no kit, fake defuse, ninja defuse, stick it" },                                             { "action", "sfx" }, { "target", "defuse" },    { "line", "" }, { "cooldownSec", 24 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_whiff" },  { "name", "CS2 AWP Whiff -> AWP Boom + Bolt" },       { "keywords", "i whiffed, nice whiff, missed him, how did i miss, my awp, i missed" },                             { "action", "sfx" }, { "target", "awp" },       { "line", "" }, { "cooldownSec", 22 }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "r_cs2_door" },   { "name", "CS2 Door Stuck -> Classic CS Lore" },      { "keywords", "door stuck, body block, blocking me, get out of the way, move bro" },                               { "action", "lore" }, { "target", "cs2" },      { "line", "" }, { "cooldownSec", 30 }, { "enabled", true } }
                };
                for (int i = cs2Rules.Length - 1; i >= 0; i--) Triggers.AddOrUpdateRule(cs2Rules[i]);
                Triggers.SetMasterEnabled(true);
            }

            SaveSettings();
            LastActionMsg = "CS2-ONLY TROLL MODE ACTIVE — Chat Leaker + CS2 Audio Stings + CS2 Triggers + GSI Ready! (Non-CS2 FX OFF)";
            return GetStatusSnapshot();
        }

        public Dictionary<string, object> SendLiveStatRoastToCs2Chat(string channelOverride)
        {
            if (Cs2Gsi == null || !Cs2Gsi.IsLive())
            {
                LastActionMsg = "Waiting for CS2 GSI data — restart CS2 once so gamestate_integration_talkboy.cfg loads!";
                return GetStatusSnapshot();
            }
            string roast = Cs2Gsi.BuildStatRoast(GetFreshLiveCaption());
            if (string.IsNullOrEmpty(roast)) { LastActionMsg = "No active match stats yet."; return GetStatusSnapshot(); }
            return SendQuoteToCs2Chat(roast, "", channelOverride ?? Cs2ChatChannel, "raw");
        }

        public Dictionary<string, object> SendNextQueuedCs2Quote()
        {
            if (Cs2Chat == null) { LastActionMsg = "CS2 chat bridge unavailable."; return GetStatusSnapshot(); }
            string mapName = Cs2Gsi != null ? Cs2Gsi.GetActiveMapPretty() : "";
            string msg;
            Cs2Chat.SendNextQueuedQuote(Cs2ChatChannel, Cs2ChatStyle, mapName, out msg);
            LastActionMsg = msg;
            return GetStatusSnapshot();
        }

        public Dictionary<string, object> SendQuoteToCs2Chat(string quote, string speakerLabel, string channelOverride, string styleOverride)
        {
            if (Cs2Chat == null) { LastActionMsg = "CS2 chat bridge unavailable."; return GetStatusSnapshot(); }
            string ch = !string.IsNullOrEmpty(channelOverride) ? channelOverride : Cs2ChatChannel;
            string st = !string.IsNullOrEmpty(styleOverride) ? styleOverride : Cs2ChatStyle;
            string mapName = Cs2Gsi != null ? Cs2Gsi.GetActiveMapPretty() : "";
            string msg;
            Cs2Chat.StageAndSendQuote(quote, speakerLabel, ch, st, true, false, false, true, mapName, out msg);
            LastActionMsg = msg;
            return GetStatusSnapshot();
        }

        public Dictionary<string, object> SendLiveOrLatestQuoteToCs2Chat()
        {
            string q = GetFreshLiveCaption();
            string spk = "";
            if (!string.IsNullOrEmpty(LiveCaptionSpeakerId) && Speakers != null)
                spk = Speakers.GetSpeakerLabel(LiveCaptionSpeakerId);
            if (string.IsNullOrEmpty(spk))
                spk = string.Equals(LiveCaptionOrigin, "mic", StringComparison.OrdinalIgnoreCase) ? "You" : "";

            if (!Cs2ChatBridge.IsSpokenVerbalQuote(q))
            {
                lock (_autoClipLock)
                {
                    for (int i = 0; i < _autoClips.Count; i++)
                    {
                        string cand = _autoClips[i].ContainsKey("quote") ? Convert.ToString(_autoClips[i]["quote"]) : "";
                        if (Cs2ChatBridge.IsSpokenVerbalQuote(cand))
                        {
                            q = cand;
                            string fn = _autoClips[i].ContainsKey("file") ? Convert.ToString(_autoClips[i]["file"]) : "";
                            if (Speakers != null && !string.IsNullOrEmpty(fn))
                                spk = Speakers.GetSpeakerLabel(Speakers.GetClipSpeakerId(fn));
                            break;
                        }
                    }
                }
            }
            return SendQuoteToCs2Chat(q, spk, null, null);
        }

        public Dictionary<string, object> RenameSpeakerAndSync(string speakerId, string newName)
        {
            var snap = Speakers != null ? Speakers.RenameSpeaker(speakerId, newName) : new Dictionary<string, object> { { "ok", false } };
            if (!string.IsNullOrEmpty(speakerId) && string.Equals(LiveCaptionSpeakerId, speakerId, StringComparison.OrdinalIgnoreCase) && Speakers != null)
            {
                LiveCaptionSpeaker = Speakers.GetSpeakerLabel(speakerId);
            }
            LastActionMsg = "Renamed voice profile -> " + (newName ?? "").Trim();
            return EnrichSpeakersSnapshot(snap);
        }

        public Dictionary<string, object> MergeSpeakers(string fromId, string intoId)
        {
            if (Speakers == null) return new Dictionary<string, object> { { "ok", false } };
            List<string> moved;
            bool ok = Speakers.MergeSpeakers(fromId, intoId, out moved);
            if (ok && Vault != null && moved != null)
            {
                foreach (var fn in moved) Vault.UpdateSpeakerId(fn, intoId);
            }
            if (ok && string.Equals(LiveCaptionSpeakerId, fromId, StringComparison.OrdinalIgnoreCase))
            {
                LiveCaptionSpeakerId = intoId;
                LiveCaptionSpeaker = Speakers.GetSpeakerLabel(intoId);
                LiveCaptionSpeakerColor = Speakers.GetSpeakerColor(intoId);
            }
            LastActionMsg = ok ? ("Merged duplicate voice into " + Speakers.GetSpeakerLabel(intoId) + "!") : "Could not merge speakers.";
            return EnrichSpeakersSnapshot(Speakers.GetSnapshot());
        }

        public Dictionary<string, object> ConsolidateSpeakers()
        {
            if (Speakers == null) return new Dictionary<string, object> { { "ok", false } };
            var liveFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_autoClipLock)
            {
                foreach (var c in _autoClips)
                {
                    string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                    if (!string.IsNullOrEmpty(fn)) liveFiles.Add(fn);
                }
            }
            if (Vault != null)
            {
                foreach (var vc in Vault.GetAnalyzedClips(300, "all"))
                {
                    string fn = vc.ContainsKey("file") ? Convert.ToString(vc["file"]) : "";
                    if (!string.IsNullOrEmpty(fn)) liveFiles.Add(fn);
                }
            }

            Dictionary<string, string> finalMap;
            var snap = Speakers.ConsolidateAndPrune(liveFiles, 0.48f, out finalMap);
            if (Vault != null && finalMap != null)
            {
                foreach (var kv in finalMap) Vault.UpdateSpeakerId(kv.Key, kv.Value);
            }
            int merged = snap.ContainsKey("merged") ? Convert.ToInt32(snap["merged"]) : 0;
            int pruned = snap.ContainsKey("pruned") ? Convert.ToInt32(snap["pruned"]) : 0;
            if (merged > 0 || pruned > 0)
            {
                LastActionMsg = string.Format("Cleaned Squad Roster: merged {0} duplicate(s), pruned {1} ghost(s)!", merged, pruned);
            }
            return EnrichSpeakersSnapshot(snap);
        }

        public Dictionary<string, object> PreviewSpeakerVoice(string speakerId)
        {
            if (string.IsNullOrEmpty(speakerId) || Speakers == null) { LastActionMsg = "Unknown speaker."; return GetStatusSnapshot(); }
            string bestFile = "";
            string bestSrc = "autoclip";
            string bestQuote = "";
            double bestScore = -1.0;

            lock (_autoClipLock)
            {
                foreach (var c in _autoClips)
                {
                    string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                    if (string.IsNullOrEmpty(fn)) continue;
                    if (!string.Equals(Speakers.GetClipSpeakerId(fn), speakerId, StringComparison.OrdinalIgnoreCase)) continue;
                    string q = c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "";
                    double dur = c.ContainsKey("durSec") ? Convert.ToDouble(c["durSec"], CultureInfo.InvariantCulture) : 1.0;
                    double sc = (Cs2ChatBridge.IsSpokenVerbalQuote(q) ? 50.0 : 0.0) + (dur >= 1.2 && dur <= 4.5 ? 25.0 : 5.0) + Math.Min(20.0, q.Length * 0.4);
                    if (sc > bestScore) { bestScore = sc; bestFile = fn; bestSrc = "autoclip"; bestQuote = q; }
                }
            }
            if (string.IsNullOrEmpty(bestFile) && Vault != null)
            {
                foreach (var vc in Vault.GetAnalyzedClips(30, speakerId))
                {
                    string fn = vc.ContainsKey("file") ? Convert.ToString(vc["file"]) : "";
                    string q = vc.ContainsKey("text") ? Convert.ToString(vc["text"]) : "";
                    double dur = vc.ContainsKey("durSec") ? Convert.ToDouble(vc["durSec"], CultureInfo.InvariantCulture) : 1.0;
                    double sc = 40.0 + (dur >= 1.2 && dur <= 4.5 ? 25.0 : 5.0) + Math.Min(20.0, q.Length * 0.4);
                    if (sc > bestScore) { bestScore = sc; bestFile = fn; bestSrc = "vault"; bestQuote = q; }
                }
            }

            if (string.IsNullOrEmpty(bestFile))
            {
                LastActionMsg = "No audio clip on disk yet for " + Speakers.GetSpeakerLabel(speakerId);
                return GetStatusSnapshot();
            }

            string full = ResolveClipPath(bestSrc, bestFile);
            if (full == null) { LastActionMsg = "Sample clip missing."; return GetStatusSnapshot(); }
            try
            {
                float[] samples = DecodeAudioFileToStereo48k(full);
                if (samples != null && samples.Length > 480)
                {
                    string lbl = Speakers.GetSpeakerLabel(speakerId);
                    PlayRawProcessed(samples, false, true, string.Format("HEARING [{0}] IN EARS: \"{1}\"", lbl, bestQuote));
                }
            }
            catch (Exception ex) { LastActionMsg = "Voice preview error: " + ex.Message; }
            return GetStatusSnapshot();
        }

        public Dictionary<string, object> GetEnrichedSpeakersSnapshot()
        {
            return Speakers != null ? EnrichSpeakersSnapshot(Speakers.GetSnapshot()) : new Dictionary<string, object> { { "ok", false } };
        }

        private Dictionary<string, object> EnrichSpeakersSnapshot(Dictionary<string, object> snap)
        {
            if (snap == null || !snap.ContainsKey("speakers")) return snap;
            var list = snap["speakers"] as List<Dictionary<string, object>>;
            if (list == null) return snap;

            var vaultWordsBySpk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var sampleQuoteBySpk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (Vault != null)
            {
                var vs = Vault.GetStatsSnapshot(Speakers);
                var vsList = vs.ContainsKey("speakers") ? (vs["speakers"] as List<Dictionary<string, object>>) : null;
                if (vsList != null)
                {
                    foreach (var row in vsList)
                    {
                        string sid = Convert.ToString(row["speakerId"]);
                        vaultWordsBySpk[sid] = Convert.ToInt32(row["words"]);
                    }
                }
            }
            lock (_autoClipLock)
            {
                foreach (var c in _autoClips)
                {
                    string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                    string sid = Speakers != null ? Speakers.GetClipSpeakerId(fn) : "";
                    string q = c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "";
                    if (!string.IsNullOrEmpty(sid) && !sampleQuoteBySpk.ContainsKey(sid) && Cs2ChatBridge.IsSpokenVerbalQuote(q))
                        sampleQuoteBySpk[sid] = q;
                }
            }

            foreach (var sp in list)
            {
                string sid = Convert.ToString(sp["id"]);
                sp["vaultWords"] = vaultWordsBySpk.ContainsKey(sid) ? vaultWordsBySpk[sid] : 0;
                sp["sampleQuote"] = sampleQuoteBySpk.ContainsKey(sid) ? sampleQuoteBySpk[sid] : "";
            }
            return snap;
        }

        public Dictionary<string, object> GetAutoClipsSnapshot()
        {
            var res = new Dictionary<string, object>();
            res["enabled"] = AutoClipEnabled;
            res["threshold"] = AutoClipThreshold;
            res["autoEcho"] = AutoEchoGold;
            res["autoEchoMode"] = AutoEchoMode ?? "smart";
            res["voiceSourceMode"] = VoiceSourceMode ?? "both";
            res["autoCs2Chat"] = AutoCs2Chat;
            res["cs2ChatChannel"] = Cs2ChatChannel ?? "all";
            res["cs2ChatStyle"] = Cs2ChatStyle ?? "discord";
            res["cs2ChatIncludeSelf"] = Cs2ChatIncludeSelf;
            res["cs2ChatFilter"] = Cs2ChatFilter;
            res["cs2ChatCooldownSec"] = Cs2ChatCooldownSec;
            res["cs2ChatTiming"] = Cs2ChatTiming ?? "instant";
            res["cs2GsiTrolls"] = Cs2GsiTrolls;
            res["cs2GsiChat"] = Cs2GsiChat;
            if (Cs2Chat != null) res["cs2Chat"] = Cs2Chat.GetSnapshot();
            if (Cs2Gsi != null) res["cs2Gsi"] = Cs2Gsi.GetSnapshot();
            res["gameLore"] = GetGameLoreSnapshot();
            res["triggers"] = AutoClipTriggers ?? "";
            var enriched = new List<Dictionary<string, object>>();
            lock (_autoClipLock)
            {
                foreach (var c in _autoClips)
                {
                    var d = new Dictionary<string, object>(c);
                    string fn = d.ContainsKey("file") ? Convert.ToString(d["file"]) : "";
                    if (Speakers != null && !string.IsNullOrEmpty(fn))
                    {
                        string sid = Speakers.GetClipSpeakerId(fn);
                        d["speakerId"] = sid;
                        d["speakerLabel"] = Speakers.GetSpeakerLabel(sid);
                        d["speakerColor"] = Speakers.GetSpeakerColor(sid);
                        d["vibeTag"] = Speakers.GetClipVibeTag(fn);
                        d["tiltScore"] = Speakers.GetClipTilt(fn);
                    }
                    enriched.Add(d);
                }
            }
            res["items"] = enriched;
            if (Speakers != null) res["speakers"] = EnrichSpeakersSnapshot(Speakers.GetSnapshot())["speakers"];
            return res;
        }

        public void PlayAutoClip(string fileName, string fx, float speed, bool monitorOnly)
        {
            string safe = Path.GetFileName(fileName ?? "");
            string full = Path.Combine(AutoClipsDir, safe);
            if (!File.Exists(full)) { LastActionMsg = "Auto-clip not found: " + safe; return; }
            try
            {
                float[] samples = DecodeAudioFileToStereo48k(full);
                if (samples.Length < 480) return;
                LoadTape(samples, "AUTO-CLIP: " + Path.GetFileNameWithoutExtension(safe), true);
                float[] proc = TalkboyDsp.Process(samples, 0f, 1f, fx ?? "normal", speed, false, "all");
                PlayRawProcessed(proc, false, monitorOnly, (monitorOnly ? "PREVIEW AUTO-CLIP: " : "BLASTING AUTO-CLIP: ") + safe);
            }
            catch (Exception ex) { LastActionMsg = "Auto-clip play error: " + ex.Message; }
        }

        public void LoadAutoClipToDeck(string fileName)
        {
            string safe = Path.GetFileName(fileName ?? "");
            string full = Path.Combine(AutoClipsDir, safe);
            if (!File.Exists(full)) { LastActionMsg = "Auto-clip not found: " + safe; return; }
            try
            {
                float[] samples = DecodeAudioFileToStereo48k(full);
                if (samples.Length < 480) return;
                LoadTape(samples, "AUTO-CLIP: " + Path.GetFileNameWithoutExtension(safe), true);
                LastActionMsg = "Loaded auto-clip onto waveform trimmer: " + safe;
            }
            catch (Exception ex) { LastActionMsg = "Auto-clip load error: " + ex.Message; }
        }

        public void RemixAutoClip(string fileName, bool monitorOnly)
        {
            string safe = Path.GetFileName(fileName ?? "");
            string full = Path.Combine(AutoClipsDir, safe);
            if (!File.Exists(full)) { LastActionMsg = "Auto-clip not found: " + safe; return; }
            try
            {
                float[] samples = DecodeAudioFileToStereo48k(full);
                if (samples.Length < 480) return;
                float[] remixed = TalkboyDsp.Process(samples, 0f, 1f, "dying", 1.0f, false, "all");
                float[] chain = TalkboySynth.Concat(TalkboySynth.GenRecordScratch(), TalkboySynth.Silence(0.03), remixed, TalkboySynth.Silence(0.03), TalkboySynth.GenVineBoom());
                LoadTape(chain, "REMIX: " + Path.GetFileNameWithoutExtension(safe), true);
                PlayRawProcessed(chain, false, monitorOnly, (monitorOnly ? "PREVIEW REMIX: " : "DJ REMIX BLAST: ") + safe);
            }
            catch (Exception ex) { LastActionMsg = "Auto-clip remix error: " + ex.Message; }
        }

        public void RemixLastPhrase(bool monitorOnly)
        {
            RunChaosCombo("sfx:scratch|lastphrase:dying:1.0|sfx:boom", monitorOnly, true);
        }

        public void RunLiveCharacterRoast(string charId, string quoteOverride, bool monitorOnly)
        {
            try
            {
                string heard = !string.IsNullOrWhiteSpace(quoteOverride) ? quoteOverride.Trim() : GetFreshLiveCaption();
                CharacterComeback cb = LiveCharacterRoaster.BuildComeback(charId, heard);
                LastActionMsg = string.Format("Generating {0} comeback...", cb.CharLabel);
                float[] samples = SynthesizeVoiceSmart(cb.Text, cb.Voice, cb.Persona, null, cb.Style);
                if (samples == null || samples.Length < 480) { LastActionMsg = "Roast synthesis returned empty audio."; return; }
                LoadTape(samples, string.Format("ROAST [{0}]: {1}", cb.CharLabel.ToUpperInvariant(), cb.Text.Length > 28 ? cb.Text.Substring(0, 28) + "..." : cb.Text), true);
                PlayRawProcessed(samples, false, monitorOnly, string.Format("{0} ({1}): \"{2}\"", monitorOnly ? "PREVIEW ROAST" : "LIVE ROAST", cb.CharLabel.ToUpperInvariant(), cb.Text));
            }
            catch (Exception ex) { LastActionMsg = "Live roast error: " + ex.Message; }
        }

        public void ExecuteReactiveRule(ReactiveRule rule, string heardQuote, long sf, long ef, bool monitorOnly, string matchedWord, string origin = "discord")
        {
            if (rule == null) return;
            string act = (rule.Action ?? "sfx").ToLowerInvariant();
            string tag = string.IsNullOrEmpty(matchedWord) ? ("TEST [" + rule.Name + "]") : ("AUTO-TRIGGER \"" + matchedWord + "\" -> " + rule.Name);
            RingBufferFloat ring = GetRingForOrigin(origin);
            bool isMic = string.Equals(origin, "mic", StringComparison.OrdinalIgnoreCase);

            try
            {
                if (act == "songify")
                {
                    string st = string.IsNullOrEmpty(rule.Target) ? "tpain" : rule.Target;
                    SongifyLivePhrase(st, false, monitorOnly, false);
                }
                else if (act == "lore")
                {
                    RunActiveGameLoreEcho(heardQuote, isMic, null, monitorOnly, false);
                }
                else if (act == "clapback")
                {
                    string cm = string.IsNullOrEmpty(rule.Target) ? "fight" : rule.Target;
                    RunRealVoiceClapback(cm, heardQuote, monitorOnly, false);
                }
                else if (act == "metaglasses" || act == "slop" || act == "bleep" || act == "mocking" || act == "reverbslam" || act == "caught4k" || act == "brainrot" || act == "whatchasay" || act == "talkbox")
                {
                    float[] clip = (ef > sf) ? ring.ReadFrameRange(sf, ef) : ReadPhraseAudioByIndex(0);
                    if (clip != null && clip.Length >= 2400)
                    {
                        RunMemeCutCore(clip, !isMic, heardQuote, null, act, monitorOnly, false);
                    }
                }
                else if (act == "sfx")
                {
                    float[] sfx = TalkboySynth.GenerateSfx(rule.Target);
                    PlayRawProcessed(sfx, false, monitorOnly, (monitorOnly ? "PREVIEW " : "") + tag);
                }
                else if (act == "sound")
                {
                    LoadOrPlaySoundFile(rule.Target, true, "normal", 1.0f, false, monitorOnly);
                }
                else if (act == "echo")
                {
                    float[] clip = (ef > sf) ? ring.ReadFrameRange(sf, ef) : ReadPhraseAudioByIndex(0);
                    if (clip != null && clip.Length >= 2400)
                    {
                        string fx = string.IsNullOrEmpty(rule.Target) ? "talkboy" : rule.Target;
                        float spd = DefaultSpeedForFx(fx);
                        float[] proc = TalkboyDsp.Process(clip, 0f, 1f, fx, spd, VoiceFocus && !isMic, VoiceBand);
                        PlayRawProcessed(proc, false, monitorOnly, (monitorOnly ? "PREVIEW " : "") + tag);
                    }
                }
                else if (act == "roast")
                {
                    RunLiveCharacterRoast(string.IsNullOrEmpty(rule.Target) ? "random" : rule.Target, heardQuote, monitorOnly);
                }
                else if (act == "character")
                {
                    GameCharacterSpec spec = LiveCharacterRoaster.ResolveCharacter(rule.Target);
                    string line = !string.IsNullOrWhiteSpace(rule.Line) ? rule.Line : LiveCharacterRoaster.BuildComeback(spec.Id, heardQuote).Text;
                    string cacheKey = spec.Id + "|" + line;
                    float[] audio = null;
                    lock (_reactionCacheLock)
                    {
                        if (_reactionAudioCache.ContainsKey(cacheKey)) audio = _reactionAudioCache[cacheKey];
                    }
                    if (audio == null)
                    {
                        audio = SynthesizeVoiceSmart(line, spec.Voice, spec.Persona, null, spec.Style);
                        if (audio != null && audio.Length >= 480)
                        {
                            lock (_reactionCacheLock)
                            {
                                if (_reactionAudioCache.Count >= 32) _reactionAudioCache.Clear();
                                _reactionAudioCache[cacheKey] = audio;
                            }
                        }
                    }
                    if (audio != null && audio.Length >= 480)
                    {
                        PlayRawProcessed(audio, false, monitorOnly, string.Format("{0}{1} ({2}): \"{3}\"", monitorOnly ? "PREVIEW " : "", tag, spec.Label, line));
                    }
                }
            }
            catch (Exception ex) { LastActionMsg = "Reactive rule error: " + ex.Message; }
        }

        public void TestReactiveRule(string id, bool monitorOnly)
        {
            if (Triggers == null) return;
            var r = Triggers.GetById(id);
            if (r == null) { LastActionMsg = "Trigger rule not found."; return; }
            ExecuteReactiveRule(r, GetFreshLiveCaption(), 0, 0, monitorOnly, "");
        }

        // Character Parody Dub (re-voices what someone just said in a fictional game character's style!)
        public void RunCharacterParodyDub(string charId, string quoteOverride, bool monitorOnly)
        {
            try
            {
                string q = !string.IsNullOrWhiteSpace(quoteOverride) ? quoteOverride.Trim() : GetFreshLiveCaption();
                CharacterComeback dub = LiveCharacterRoaster.BuildParodyDub(charId, q);
                LastActionMsg = string.Format("Dubbing parody in {0}'s voice...", dub.CharLabel);
                float[] samples = SynthesizeVoiceSmart(dub.Text, dub.Voice, dub.Persona, null, dub.Style);
                if (samples == null || samples.Length < 480) { LastActionMsg = "Parody dub returned empty audio."; return; }
                LoadTape(samples, string.Format("PARODY [{0}]: {1}", dub.CharLabel.ToUpperInvariant(), dub.Text.Length > 28 ? dub.Text.Substring(0, 28) + "..." : dub.Text), true);
                PlayRawProcessed(samples, false, monitorOnly, string.Format("{0} ({1}): \"{2}\"", monitorOnly ? "PREVIEW PARODY" : "PARODY DUB", dub.CharLabel.ToUpperInvariant(), dub.Text));
            }
            catch (Exception ex) { LastActionMsg = "Parody dub error: " + ex.Message; }
        }

        // Live 2-Character Drama / Accidental Hot-Mic Background Prank!
        public void RunParodyDuoSkit(string duoKey, string quoteOverride, bool monitorOnly)
        {
            RunHotMicPrank(duoKey, monitorOnly, false);
        }

        public Dictionary<string, object> RunHotMicPrank(string prankId, bool monitorOnly, bool loadOnly)
        {
            try
            {
                HotMicPrankSpec spec = HotMicPrankBuilder.Build(prankId);
                LastActionMsg = "Staging open hot-mic prank: " + spec.Title + "...";
                string subLbl;
                float[] dialogue = SynthesizeTwoPersonBuffer(spec.ConvoPayload, out subLbl);
                if (dialogue == null || dialogue.Length < 480)
                {
                    LastActionMsg = "Could not synthesize hot-mic prank audio.";
                    return GetStatusSnapshot();
                }

                float[] full = dialogue;
                if (!string.IsNullOrEmpty(spec.PreSfx))
                {
                    full = TalkboySynth.Concat(TalkboySynth.GenerateSfx(spec.PreSfx), TalkboySynth.Silence(0.28), dialogue);
                }

                string deckLbl = "HOT-MIC: " + spec.Title;
                LoadTape(full, deckLbl, true);
                if (loadOnly)
                {
                    LastActionMsg = "Loaded hot-mic prank onto deck: " + spec.Title;
                }
                else
                {
                    PlayRawProcessed(full, false, monitorOnly, (monitorOnly ? "PREVIEW HOT-MIC: " : "OPEN HOT-MIC PRANK: ") + spec.Title);
                }
            }
            catch (Exception ex) { LastActionMsg = "Hot-mic prank error: " + ex.Message; }
            return GetStatusSnapshot();
        }

        // Surgical Real-Voice Meme Cuts on Live Discord Audio or Any Saved Clip:
        //   - "bleep"      : Broadcast Unnecessary Censorship (keeps first ~38ms consonant + 1kHz TV bleep on innocent action word!)
        //   - "mocking"    : Mocking SpongeBob singsong pitch-wobble on their actual voice
        //   - "reverbslam" : Cuts dead air after final word and throws massive 1.85s stadium reverb + sub drop onto ONLY the last word
        //   - "caught4k"   : Hard-cuts mid-sentence right after the weirdest word -> Record Scratch -> dead pause -> Vine Boom
        public Dictionary<string, object> MemeCutLivePhrase(string style, bool monitorOnly, bool loadOnly)
        {
            string orig;
            float[] raw = ReadPhraseAudioByIndex(0, out orig);
            if (raw == null || raw.Length < 3600)
            {
                LastActionMsg = "Speak into your mic or wait for someone in Discord first!";
                return GetStatusSnapshot();
            }
            bool isMic = string.Equals(orig, "mic", StringComparison.OrdinalIgnoreCase);
            return RunMemeCutCore(raw, !isMic, GetFreshLiveCaption(), null, style, monitorOnly, loadOnly);
        }

        public Dictionary<string, object> MemeCutClip(string source, string fileName, string style, bool monitorOnly, bool loadOnly)
        {
            string src = string.Equals(source, "sound", StringComparison.OrdinalIgnoreCase) ? "sound" : "autoclip";
            string safe = Path.GetFileName(fileName ?? "");
            string full = ResolveClipPath(src, safe);
            if (full == null)
            {
                LastActionMsg = "Clip not found: " + safe;
                return GetStatusSnapshot();
            }

            try
            {
                float[] stereo = DecodeAudioFileToStereo48k(full);
                if (stereo == null || stereo.Length < 2400) { LastActionMsg = "Clip too short."; return GetStatusSnapshot(); }

                List<Dictionary<string, object>> cachedWords = null;
                string cachedText = "";
                string key = src + "|" + safe;
                lock (_chopLock)
                {
                    if (_chopWordCache.ContainsKey(key))
                    {
                        var entry = _chopWordCache[key];
                        cachedWords = entry.ContainsKey("words") ? (entry["words"] as List<Dictionary<string, object>>) : null;
                        cachedText = entry.ContainsKey("text") ? Convert.ToString(entry["text"]) : "";
                    }
                }

                // If style needs word timestamps ("bleep", "reverbslam", "caught4k") and not cached yet, analyze & cache once!
                string mode = (style ?? "bleep").Trim().ToLowerInvariant();
                if (cachedWords == null && (mode == "bleep" || mode == "reverbslam" || mode == "caught4k"))
                {
                    var analyzed = AnalyzeClipWords(src, safe);
                    if (analyzed != null && analyzed.ContainsKey("words"))
                    {
                        cachedWords = analyzed["words"] as List<Dictionary<string, object>>;
                        cachedText = analyzed.ContainsKey("text") ? Convert.ToString(analyzed["text"]) : "";
                    }
                }
                if (string.IsNullOrEmpty(cachedText)) cachedText = Path.GetFileNameWithoutExtension(safe).Replace("-", " ").Replace("_", " ");
                return RunMemeCutCore(stereo, false, cachedText, cachedWords, mode, monitorOnly, loadOnly);
            }
            catch (Exception ex)
            {
                LastActionMsg = "Meme cut error: " + ex.Message;
                return GetStatusSnapshot();
            }
        }

        private Dictionary<string, object> RunMemeCutCore(float[] rawStereo, bool applyVoiceFocus, string quoteHint, List<Dictionary<string, object>> preWords, string style, bool monitorOnly, bool loadOnly)
        {
            string mode = (style ?? "bleep").Trim().ToLowerInvariant();
            float[] baseAudio = (mode == "mocking")
                ? rawStereo
                : TalkboyDsp.Process(rawStereo, 0f, 1f, "normal", 1.0f, applyVoiceFocus && VoiceFocus, VoiceBand);
            if (baseAudio == null || baseAudio.Length < 2400)
            {
                LastActionMsg = "Audio phrase too short for meme cut.";
                return GetStatusSnapshot();
            }

            double durSec = (baseAudio.Length / 2.0) / 48000.0;
            List<Dictionary<string, object>> words = preWords;
            string quote = quoteHint ?? "";

            if (words == null && (mode == "bleep" || mode == "reverbslam" || mode == "caught4k"))
            {
                int inferMs;
                string tx = TranscribeStereoDetailed(baseAudio, out inferMs, out words);
                if (!string.IsNullOrWhiteSpace(tx)) quote = tx;
            }

            float[] outAudio;
            string deckTag;
            string statusLine;

            if (mode == "metaglasses" || mode == "slop")
            {
                outAudio = StudioMemeEdits.RenderMetaGlassesHypeSlop(baseAudio);
                string shortQ = !string.IsNullOrWhiteSpace(quote) ? quote : "Meta Glasses POV Slop";
                if (shortQ.Length > 38) shortQ = shortQ.Substring(0, 38) + "...";
                deckTag = "META GLASSES SLOP: " + shortQ;
                statusLine = (monitorOnly ? "PREVIEW META SLOP: \"" : "ULTRA META GLASSES HYPE SLOP: \"") + shortQ + "\"";
            }
            else if (mode == "whatchasay" || mode == "prismizer")
            {
                outAudio = StudioMemeEdits.RenderWhatchaSayTragedy(baseAudio);
                string shortQ = !string.IsNullOrWhiteSpace(quote) ? quote : "Tragedy Choir";
                if (shortQ.Length > 40) shortQ = shortQ.Substring(0, 40) + "...";
                deckTag = "WHATCHA SAY CHOIR: " + shortQ;
                statusLine = (monitorOnly ? "PREVIEW CHOIR: \"" : "WHATCHA SAY CHOIR: \"") + shortQ + "\"";
            }
            else if (mode == "brainrot")
            {
                outAudio = StudioMemeEdits.RenderBrainrotHyperEdit(baseAudio);
                string shortQ = !string.IsNullOrWhiteSpace(quote) ? quote : "Brainrot Hyper-Edit";
                if (shortQ.Length > 40) shortQ = shortQ.Substring(0, 40) + "...";
                deckTag = "BRAINROT EDIT: " + shortQ;
                statusLine = (monitorOnly ? "PREVIEW BRAINROT: \"" : "BRAINROT HYPER-EDIT: \"") + shortQ + "\"";
            }
            else if (mode == "talkbox")
            {
                outAudio = StudioMemeEdits.RenderDaftTalkbox(baseAudio);
                string shortQ = !string.IsNullOrWhiteSpace(quote) ? quote : "West Coast Talkbox";
                if (shortQ.Length > 40) shortQ = shortQ.Substring(0, 40) + "...";
                deckTag = "TALKBOX FUNK: " + shortQ;
                statusLine = (monitorOnly ? "PREVIEW TALKBOX: \"" : "TALKBOX FUNK: \"") + shortQ + "\"";
            }
            else if (mode == "mocking")
            {
                outAudio = TalkboyDsp.Process(rawStereo, 0f, 1f, "mocking", 1.0f, applyVoiceFocus && VoiceFocus, VoiceBand);
                string mockedTxt = DirtyBleepSelector.ToMockingSpongeBobCase(!string.IsNullOrWhiteSpace(quote) ? quote : "what they just said");
                if (mockedTxt.Length > 48) mockedTxt = mockedTxt.Substring(0, 48) + "...";
                deckTag = "MOCKING: " + mockedTxt;
                statusLine = (monitorOnly ? "PREVIEW MOCK: \"" : "MOCKING VOICE: \"") + mockedTxt + "\"";
            }
            else if (mode == "reverbslam")
            {
                float[] trimmed = baseAudio;
                if (words != null && words.Count > 0)
                {
                    var lastW = words[words.Count - 1];
                    double lastEnd = lastW.ContainsKey("end") ? Convert.ToDouble(lastW["end"], CultureInfo.InvariantCulture) : durSec;
                    int keepF = Math.Min(baseAudio.Length / 2, Math.Max(4800, (int)((lastEnd + 0.045) * 48000.0)));
                    if (keepF < (baseAudio.Length / 2) - 1200)
                    {
                        trimmed = new float[keepF * 2];
                        Array.Copy(baseAudio, 0, trimmed, 0, keepF * 2);
                    }
                }
                outAudio = TalkboyDsp.Process(trimmed, 0f, 1f, "reverbslam", 1.0f, false, "all");
                string shortQ = !string.IsNullOrWhiteSpace(quote) ? quote : "Final Word Slam";
                if (shortQ.Length > 42) shortQ = shortQ.Substring(0, 42) + "...";
                deckTag = "REVERB SLAM: " + shortQ;
                statusLine = (monitorOnly ? "PREVIEW SLAM: \"" : "REVERB SLAM: \"") + shortQ + "\"";
            }
            else if (mode == "caught4k")
            {
                string cutPreview;
                double cutSec = DirtyBleepSelector.SelectCaught4kCutSec(words, durSec, out cutPreview);
                int cutF = Math.Min(baseAudio.Length / 2, Math.Max(3600, (int)(cutSec * 48000.0)));
                float[] cutVoice = new float[cutF * 2];
                Array.Copy(baseAudio, 0, cutVoice, 0, cutF * 2);
                // Crisp 4ms micro-fade at hard cut before record scratch
                for (int f = 0; f < Math.Min(192, cutF / 4); f++)
                {
                    int ef = cutF - 1 - f;
                    float k = f / 192f;
                    cutVoice[ef * 2] *= k; cutVoice[ef * 2 + 1] *= k;
                }
                outAudio = TalkboySynth.Concat(cutVoice, TalkboySynth.GenRecordScratch(), TalkboySynth.Silence(0.14), TalkboySynth.GenVineBoom());
                string disp = !string.IsNullOrWhiteSpace(cutPreview) ? cutPreview : (!string.IsNullOrWhiteSpace(quote) ? quote : "Caught in 4K");
                if (disp.Length > 44) disp = disp.Substring(0, 44) + "...";
                deckTag = "CAUGHT 4K: " + disp;
                statusLine = (monitorOnly ? "PREVIEW 4K CUT: \"" : "CAUGHT IN 4K: \"") + disp + "\"";
            }
            else // "bleep" — Broadcast Unnecessary Censorship!
            {
                outAudio = (float[])baseAudio.Clone();
                var targets = DirtyBleepSelector.SelectTargets(words);
                string previewQuote;
                if (targets.Count > 0)
                {
                    foreach (var t in targets)
                    {
                        TalkboyDsp.ApplySurgicalWordBleep(outAudio, t.StartSec, t.EndSec, true);
                    }
                    previewQuote = DirtyBleepSelector.FormatBleepedPreview(words, targets);
                }
                else
                {
                    // Fallback if pure yell/unintelligible clip: bleep 0.34s right around loudest energy peak!
                    int totalF = outAudio.Length / 2;
                    int bestF = totalF / 3;
                    float maxP = 0f;
                    for (int f = Math.Min(2400, totalF / 4); f < Math.Max(2401, totalF - 4800); f += 240)
                    {
                        float a = Math.Max(Math.Abs(outAudio[f * 2]), Math.Abs(outAudio[f * 2 + 1]));
                        if (a > maxP) { maxP = a; bestF = f; }
                    }
                    double bStart = bestF / 48000.0;
                    TalkboyDsp.ApplySurgicalWordBleep(outAudio, bStart, Math.Min(durSec, bStart + 0.34), false);
                    previewQuote = !string.IsNullOrWhiteSpace(quote) ? (quote + " [BLEEP]") : "Loud Yell [BLEEP]";
                }
                if (previewQuote.Length > 52) previewQuote = previewQuote.Substring(0, 52) + "...";
                deckTag = "DIRTY BLEEP: " + previewQuote;
                statusLine = (monitorOnly ? "PREVIEW BLEEP: \"" : "DIRTY BLEEP: \"") + previewQuote + "\"";
            }

            LoadTape(outAudio, deckTag, true);
            if (loadOnly)
            {
                LastActionMsg = "Loaded onto deck -> " + deckTag;
            }
            else
            {
                PlayRawProcessed(outAudio, false, monitorOnly, statusLine);
            }
            var snap = GetStatusSnapshot();
            snap["memeCaption"] = deckTag;
            return snap;
        }

        private string ResolveClipPath(string source, string fileName)
        {
            string safe = Path.GetFileName(fileName ?? "");
            if (string.IsNullOrEmpty(safe)) return null;
            string dir = string.Equals(source, "sound", StringComparison.OrdinalIgnoreCase) ? SoundsDir
                       : (string.Equals(source, "vault", StringComparison.OrdinalIgnoreCase) && Vault != null) ? Vault.VaultDir
                       : AutoClipsDir;
            string full = Path.Combine(dir, safe);
            return File.Exists(full) ? full : null;
        }

        // Slices a real captured clip into exact word-level timestamps using Parakeet TDT (for Word-Chop Mixer!)
        public Dictionary<string, object> AnalyzeClipWords(string source, string fileName)
        {
            var res = new Dictionary<string, object>();
            string src = string.Equals(source, "sound", StringComparison.OrdinalIgnoreCase) ? "sound"
                       : (string.Equals(source, "vault", StringComparison.OrdinalIgnoreCase) ? "vault" : "autoclip");
            string safe = Path.GetFileName(fileName ?? "");
            if (src == "vault" && Vault != null)
            {
                var vc = Vault.GetAnalyzedClips(300, "all").FirstOrDefault(x => string.Equals(Convert.ToString(x["file"]), safe, StringComparison.OrdinalIgnoreCase));
                if (vc != null) return vc;
            }
            string full = ResolveClipPath(src, safe);
            if (full == null) { res["ok"] = false; res["error"] = "Clip not found: " + safe; return res; }

            string key = src + "|" + safe;
            lock (_chopLock)
            {
                if (_chopWordCache.ContainsKey(key)) return _chopWordCache[key];
            }

            try
            {
                float[] stereo = DecodeAudioFileToStereo48k(full);
                if (stereo.Length < 2400) { res["ok"] = false; res["error"] = "Clip too short"; return res; }
                double durSec = Math.Round((stereo.Length / 2.0) / 48000.0, 2);

                int ms;
                List<Dictionary<string, object>> words;
                string text = TranscribeStereoDetailed(stereo, out ms, out words);

                res["ok"] = true;
                res["source"] = src;
                res["file"] = safe;
                res["label"] = !string.IsNullOrWhiteSpace(text) ? text : Path.GetFileNameWithoutExtension(safe);
                res["text"] = text;
                res["durSec"] = durSec;
                res["ms"] = ms;
                res["words"] = words;

                lock (_chopLock)
                {
                    if (_chopWordCache.Count > 140) _chopWordCache.Clear();
                    _chopWordCache[key] = res;
                }
                return res;
            }
            catch (Exception ex) { res["ok"] = false; res["error"] = ex.Message; return res; }
        }

        // Indexes ALL words across the PERSISTENT Word Vault (up to 300 clips, <5ms cached load!) plus recent Auto-Clips
        // enriched with WeSpeaker CAM++ Squad Speaker IDs so Type-to-Assemble locks to ONE homie's real voice with rich vocabulary!
        public Dictionary<string, object> GetGlobalWordVault(int maxClips, string speakerFilter = "all")
        {
            string spkFilt = (speakerFilter ?? "all").Trim();
            var allWords = new List<Dictionary<string, object>>();
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int indexedClips = 0;

            Action<Dictionary<string, object>, string, string> appendClipWords = delegate(Dictionary<string, object> analyzed, string src, string spkIdOverride)
            {
                if (analyzed == null || !analyzed.ContainsKey("ok") || !Convert.ToBoolean(analyzed["ok"])) return;
                string fn = analyzed.ContainsKey("file") ? Convert.ToString(analyzed["file"]) : "";
                if (string.IsNullOrEmpty(fn) || seenFiles.Contains(fn)) return;
                var wList = analyzed.ContainsKey("words") ? (analyzed["words"] as List<Dictionary<string, object>>) : null;
                if (wList == null || wList.Count == 0) return;

                string spkId = !string.IsNullOrEmpty(spkIdOverride) ? spkIdOverride : (Speakers != null ? Speakers.GetClipSpeakerId(fn) : "");
                if (!string.IsNullOrEmpty(spkFilt) && !string.Equals(spkFilt, "all", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(spkId, spkFilt, StringComparison.OrdinalIgnoreCase)) return;
                }

                seenFiles.Add(fn);
                indexedClips++;
                string spkLbl = (Speakers != null && !string.IsNullOrEmpty(spkId)) ? Speakers.GetSpeakerLabel(spkId) : "";
                int spkCol = (Speakers != null && !string.IsNullOrEmpty(spkId)) ? Speakers.GetSpeakerColor(spkId) : 0;
                string clipQuote = analyzed.ContainsKey("text") && !string.IsNullOrWhiteSpace(Convert.ToString(analyzed["text"]))
                    ? Convert.ToString(analyzed["text"])
                    : (analyzed.ContainsKey("label") ? Convert.ToString(analyzed["label"]) : fn);

                for (int k = 0; k < wList.Count; k++)
                {
                    var wd = wList[k];
                    string rawW = wd.ContainsKey("word") ? Convert.ToString(wd["word"]) : "";
                    string clean = DirtyBleepSelector.CleanAlphaWord(rawW);
                    if (string.IsNullOrEmpty(clean)) continue;

                    var entry = new Dictionary<string, object>();
                    entry["word"] = rawW;
                    entry["clean"] = clean;
                    entry["source"] = src;
                    entry["file"] = fn;
                    entry["start"] = wd["start"];
                    entry["end"] = wd["end"];
                    entry["wordIdx"] = k;
                    entry["speakerId"] = spkId;
                    entry["speakerLabel"] = spkLbl;
                    entry["speakerColor"] = spkCol;
                    entry["quote"] = clipQuote;
                    allWords.Add(entry);
                }
            };

            // 1. Instant persisted Word Vault clips (zero re-transcription!)
            if (Vault != null)
            {
                var persisted = Vault.GetAnalyzedClips(Math.Max(maxClips, 120), spkFilt);
                for (int i = 0; i < persisted.Count; i++)
                {
                    string spkId = persisted[i].ContainsKey("speakerId") ? Convert.ToString(persisted[i]["speakerId"]) : "";
                    appendClipWords(persisted[i], "vault", spkId);
                }
            }

            // 2. Any brand-new Auto-Clips not yet archived into Vault
            var targets = new List<string[]>();
            lock (_autoClipLock)
            {
                for (int i = 0; i < _autoClips.Count && targets.Count < Math.Max(4, maxClips); i++)
                {
                    string f = _autoClips[i].ContainsKey("file") ? Convert.ToString(_autoClips[i]["file"]) : "";
                    if (!string.IsNullOrEmpty(f) && !seenFiles.Contains(f)) targets.Add(new string[] { "autoclip", f });
                }
            }
            for (int i = 0; i < targets.Count; i++)
            {
                var analyzed = AnalyzeClipWords(targets[i][0], targets[i][1]);
                appendClipWords(analyzed, targets[i][0], "");
            }

            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["clipCount"] = indexedClips;
            res["totalWords"] = allWords.Count;
            res["words"] = allWords;
            if (Vault != null) res["vault"] = Vault.GetStatsSnapshot(Speakers);
            if (Speakers != null) res["speakers"] = Speakers.GetSnapshot()["speakers"];
            return res;
        }

        // Backfills existing Auto-Clips into the persistent Word Vault so nothing vanishes on the next 25-clip roll!
        public Dictionary<string, object> BackfillAutoClipsIntoVault()
        {
            if (Vault == null) return new Dictionary<string, object> { { "ok", false } };
            List<Dictionary<string, object>> snap;
            lock (_autoClipLock) { snap = new List<Dictionary<string, object>>(_autoClips); }
            int added = 0;
            foreach (var c in snap)
            {
                string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                if (string.IsNullOrEmpty(fn)) continue;
                string spkId = Speakers != null ? Speakers.GetClipSpeakerId(fn) : "";
                if (Vault.ContainsFile(fn))
                {
                    if (!string.IsNullOrEmpty(spkId)) Vault.UpdateSpeakerId(fn, spkId);
                    continue;
                }
                string full = Path.Combine(AutoClipsDir, Path.GetFileName(fn));
                if (!File.Exists(full)) continue;
                var an = AnalyzeClipWords("autoclip", fn);
                if (an == null || !an.ContainsKey("ok") || !Convert.ToBoolean(an["ok"])) continue;
                var wl = an.ContainsKey("words") ? (an["words"] as List<Dictionary<string, object>>) : null;
                if (wl == null || wl.Count == 0) continue;
                string txt = an.ContainsKey("text") && !string.IsNullOrWhiteSpace(Convert.ToString(an["text"]))
                    ? Convert.ToString(an["text"])
                    : (c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "");
                if (!Cs2ChatBridge.IsSpokenVerbalQuote(txt)) continue;
                double dur = c.ContainsKey("durSec") ? Convert.ToDouble(c["durSec"], CultureInfo.InvariantCulture) : 1.0;
                double pk = c.ContainsKey("peak") ? Convert.ToDouble(c["peak"], CultureInfo.InvariantCulture) : 0.2;
                int sc = c.ContainsKey("score") ? Convert.ToInt32(c["score"]) : 70;
                string orig = c.ContainsKey("origin") ? Convert.ToString(c["origin"]) : "discord";
                string gBadge = c.ContainsKey("game") ? Convert.ToString(c["game"]) : "";
                if (Vault.ArchiveClip(full, fn, spkId, orig, txt, dur, pk, sc, gBadge, wl)) added++;
            }
            var stats = Vault.GetStatsSnapshot(Speakers);
            stats["added"] = added;
            return stats;
        }

        // Smooth-Speak Real-Voice Fluency Polisher: cuts hesitation fillers ("uh", "um"), repeated stutters,
        // and long awkward dead-air gaps while keeping 100% of the speaker's real voice!
        public Dictionary<string, object> SmoothSpeakLivePhrase(bool studioClean, bool monitorOnly, bool loadOnly)
        {
            string orig;
            float[] raw = ReadPhraseAudioByIndex(0, out orig);
            if (raw == null || raw.Length < 4800)
            {
                LastActionMsg = "Speak into your mic or wait for someone in Discord first!";
                return GetStatusSnapshot();
            }
            bool isMic = string.Equals(orig, "mic", StringComparison.OrdinalIgnoreCase);
            float[] baseBuf = studioClean ? DenoiseStereo48kNeural(raw) : TalkboyDsp.Process(raw, 0f, 1f, "normal", 1.0f, !isMic && VoiceFocus, VoiceBand);
            int inferMs;
            List<Dictionary<string, object>> words;
            string tx = TranscribeStereoDetailed(baseBuf, out inferMs, out words);
            return ExecuteSmoothSpeak(baseBuf, words, tx, monitorOnly, loadOnly);
        }

        public Dictionary<string, object> SmoothSpeakClip(string source, string fileName, bool studioClean, bool monitorOnly, bool loadOnly)
        {
            string src = string.Equals(source, "sound", StringComparison.OrdinalIgnoreCase) ? "sound"
                       : (string.Equals(source, "vault", StringComparison.OrdinalIgnoreCase) ? "vault" : "autoclip");
            string safe = Path.GetFileName(fileName ?? "");
            string full = ResolveClipPath(src, safe);
            if (full == null) { LastActionMsg = "Clip not found: " + safe; return GetStatusSnapshot(); }
            try
            {
                float[] stereo = DecodeAudioFileToStereo48k(full);
                if (studioClean) stereo = DenoiseStereo48kNeural(stereo);
                var an = AnalyzeClipWords(src, safe);
                var words = (an != null && an.ContainsKey("words")) ? (an["words"] as List<Dictionary<string, object>>) : null;
                string txt = (an != null && an.ContainsKey("text")) ? Convert.ToString(an["text"]) : Path.GetFileNameWithoutExtension(safe);
                return ExecuteSmoothSpeak(stereo, words, txt, monitorOnly, loadOnly);
            }
            catch (Exception ex) { LastActionMsg = "Smooth-Speak error: " + ex.Message; return GetStatusSnapshot(); }
        }

        private Dictionary<string, object> ExecuteSmoothSpeak(float[] stereo, List<Dictionary<string, object>> words, string text, bool monitorOnly, bool loadOnly)
        {
            SmoothSpeakResult sr = SmoothSpeakProcessor.Process(stereo, words, text);
            string summary = string.Format("SMOOTHED ({0:0.0}s->{1:0.0}s, -{2} fillers, -{3} stutters, -{4} pauses)",
                sr.OriginalSec, sr.CleanSec, sr.RemovedFillers, sr.RemovedStutters, sr.TightenedGaps);
            string qShort = !string.IsNullOrWhiteSpace(sr.CleanText) ? sr.CleanText : "Clean Phrase";
            if (qShort.Length > 34) qShort = qShort.Substring(0, 34) + "...";
            LoadTape(sr.Audio, "SMOOTH: " + qShort, true);
            if (loadOnly) LastActionMsg = summary;
            else PlayRawProcessed(sr.Audio, false, monitorOnly, (monitorOnly ? "PREVIEW " : "") + summary + ": \"" + qShort + "\"");
            var snap = GetStatusSnapshot();
            snap["smoothSummary"] = summary;
            snap["cleanText"] = sr.CleanText;
            return snap;
        }

        // Instant zero-stutter CS2 Quick-Callout Assist (uses clean preset radio voice so callouts land crisp mid-round!)
        public Dictionary<string, object> PlayQuickCs2Callout(string calloutText, bool monitorOnly)
        {
            string txt = (calloutText ?? "").Trim();
            if (string.IsNullOrEmpty(txt)) { LastActionMsg = "Callout text empty."; return GetStatusSnapshot(); }
            if (txt.Length > 80) txt = txt.Substring(0, 80).Trim();
            try
            {
                float[] audio = SynthesizeVoiceSmart(txt, "k_michael", "radio", "+6%", "natural");
                if (audio == null || audio.Length < 480) { LastActionMsg = "Callout synthesis returned empty audio."; return GetStatusSnapshot(); }
                LoadTape(audio, "CALLOUT: " + txt, true);
                PlayRawProcessed(audio, false, monitorOnly, (monitorOnly ? "PREVIEW CALLOUT: " : "CS2 CALLOUT: ") + txt);
            }
            catch (Exception ex) { LastActionMsg = "Callout error: " + ex.Message; }
            return GetStatusSnapshot();
        }

        // Stitches rearranged real word slices with contiguous phrase coalescing, optional 48kHz neural vocal isolation,
        // and optional 1-click Songify Auto-Tune beat production!
        public Dictionary<string, object> StitchAndPlayWordChop(string jsonBody)
        {
            var payload = JsonHelper.Deserialize<Dictionary<string, object>>(jsonBody);
            if (payload == null || !payload.ContainsKey("pieces")) { LastActionMsg = "Add words to the remix strip first!"; return GetStatusSnapshot(); }
            var rawPieces = payload["pieces"] as System.Collections.ArrayList;
            if (rawPieces == null || rawPieces.Count == 0) { LastActionMsg = "Add words to the remix strip first!"; return GetStatusSnapshot(); }

            int gapMs = payload.ContainsKey("gapMs") ? Math.Max(-55, Math.Min(250, Convert.ToInt32(payload["gapMs"]))) : 12;
            string fx = payload.ContainsKey("fx") ? Convert.ToString(payload["fx"]) : "normal";
            float speed = payload.ContainsKey("speed") ? Convert.ToSingle(payload["speed"], CultureInfo.InvariantCulture) : 1.0f;
            bool monitorOnly = payload.ContainsKey("monitorOnly") && Convert.ToBoolean(payload["monitorOnly"]);
            bool loadOnly = payload.ContainsKey("loadOnly") && Convert.ToBoolean(payload["loadOnly"]);
            // Default to 48kHz DPDFNet2 Neural Vocal Isolation ON unless caller explicitly sets false (eliminates noisy splice jumps!)
            bool studioClean = !payload.ContainsKey("studioClean") || Convert.ToBoolean(payload["studioClean"]);
            string songifyStyle = payload.ContainsKey("songifyStyle") ? (Convert.ToString(payload["songifyStyle"]) ?? "").Trim().ToLowerInvariant() : "";
            string saveName = payload.ContainsKey("saveName") ? Convert.ToString(payload["saveName"]) : "";

            // Coalesce adjacent words from the SAME source clip into natural continuous human phrases!
            var coalescedPieces = ContiguousPhraseCoalescer.Coalesce(rawPieces);

            var fileAudioCache = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            var slices = new List<float[]>();
            var sliceIsSpeech = new List<bool>();
            var wordLabels = new List<string>();
            var syntheticWordTimings = new List<Dictionary<string, object>>();
            float anchorPitchHz = 0f;
            string anchorFile = "";

            foreach (var p in coalescedPieces)
            {
                if (p == null) continue;
                string src = p.ContainsKey("source") ? Convert.ToString(p["source"]) : "autoclip";

                // Support inline comedy timing SFX tiles ([BLEEP], [VINE BOOM], [SCRATCH], [PAUSE], [JOIN], [LEAVE])
                if (string.Equals(src, "sfx", StringComparison.OrdinalIgnoreCase))
                {
                    string sfxName = (p.ContainsKey("sfx") ? Convert.ToString(p["sfx"]) : "beep").ToLowerInvariant();
                    float[] sfxBuf = (sfxName == "pause") ? TalkboySynth.Silence(0.28)
                                   : (sfxName == "beep")  ? TalkboySynth.GenCensorBeep(0.36)
                                                          : TalkboySynth.GenerateSfx(sfxName);
                    if (sfxBuf != null && sfxBuf.Length >= 480)
                    {
                        slices.Add(sfxBuf);
                        sliceIsSpeech.Add(false);
                        wordLabels.Add("[" + sfxName.ToUpperInvariant() + "]");
                        // Reset pitch anchor across conversational pauses/SFX so 2-homie convos keep each person's natural pitch!
                        if (sfxName == "pause") { anchorPitchHz = 0f; anchorFile = ""; }
                    }
                    continue;
                }

                string file = p.ContainsKey("file") ? Path.GetFileName(Convert.ToString(p["file"])) : "";
                double startSec = p.ContainsKey("start") ? Convert.ToDouble(p["start"], CultureInfo.InvariantCulture) : 0;
                double endSec = p.ContainsKey("end") ? Convert.ToDouble(p["end"], CultureInfo.InvariantCulture) : 0;
                string wordTxt = p.ContainsKey("word") ? Convert.ToString(p["word"]) : "";
                string pieceFx = p.ContainsKey("fx") ? Convert.ToString(p["fx"]).ToLowerInvariant() : "normal";
                if (string.IsNullOrEmpty(file) || endSec <= startSec) continue;

                string full = ResolveClipPath(src, file);
                if (full == null) continue;

                float[] fullAudio;
                if (!fileAudioCache.TryGetValue(full, out fullAudio))
                {
                    fullAudio = DecodeAudioFileToStereo48k(full);
                    if (studioClean) fullAudio = DenoiseStereo48kNeural(fullAudio);
                    fileAudioCache[full] = fullAudio;
                }
                int totalF = fullAudio.Length / 2;
                int sF = Math.Max(0, (int)((startSec - 0.018) * 48000.0));
                int eF = Math.Min(totalF, (int)((endSec + 0.028) * 48000.0));
                int lenF = eF - sF;
                if (lenF < 960) continue;

                float[] seg = new float[lenF * 2];
                Array.Copy(fullAudio, sF * 2, seg, 0, lenF * 2);

                // Trim dead edge silence so splice spacing is tight & natural without cutting plosives
                float[] trimmedSeg = TalkboyDsp.AutoTrimSilence(seg, 0.011f);
                if (trimmedSeg != null && trimmedSeg.Length >= 960) seg = trimmedSeg;

                // TD-PSOLA Pitch Continuity Matching: gently pull cross-clip segments toward the first phrase's
                // natural median pitch (max +/-3 semitones, preserving formants!) so intonation sounds seamless!
                if (pieceFx == "normal")
                {
                    float segF0 = SongifyEngine.EstimateMedianPitchHz(seg);
                    if (anchorPitchHz <= 0f && segF0 > 0f)
                    {
                        anchorPitchHz = segF0;
                        anchorFile = file;
                    }
                    else if (anchorPitchHz > 0f && segF0 > 0f && !string.Equals(file, anchorFile, StringComparison.OrdinalIgnoreCase))
                    {
                        float rawRatio = anchorPitchHz / segF0;
                        // Pull 65% of the way toward anchor pitch (retains natural inflection while killing jarring jumps!)
                        float gentleRatio = 1.0f + (rawRatio - 1.0f) * 0.65f;
                        seg = SongifyEngine.PitchMatchSegment(seg, gentleRatio);
                    }
                }

                // Match loudness smoothly across words from different clips using RMS leveling + tanh ceiling!
                SmoothSpeakProcessor.LevelRms(seg, 0.17f);

                // Per-word comedy FX: surgical leading-consonant bleep ("b-[BLEEP]"), SpongeBob wobble, or Reverb Slam!
                if (pieceFx == "bleep")
                {
                    double segDur = (seg.Length / 2.0) / 48000.0;
                    TalkboyDsp.ApplySurgicalWordBleep(seg, 0.018, Math.Max(0.08, segDur - 0.012), true);
                    string cl = DirtyBleepSelector.CleanAlphaWord(wordTxt);
                    wordTxt = (cl.Length > 0 ? cl.Substring(0, 1) : "") + "—[BLEEP]";
                }
                else if (pieceFx == "mocking")
                {
                    seg = TalkboyDsp.Process(seg, 0f, 1f, "mocking", 1.0f, false, "all");
                    wordTxt = DirtyBleepSelector.ToMockingSpongeBobCase(wordTxt);
                }
                else if (pieceFx == "reverbslam")
                {
                    seg = TalkboyDsp.Process(seg, 0f, 1f, "reverbslam", 1.0f, false, "all");
                    wordTxt = wordTxt.ToUpperInvariant() + "((ECHO))";
                }

                int segFrames = seg.Length / 2;
                int fadeF = Math.Min(segFrames / 3, 1056); // 22ms equal-power smooth edge (zero clicks!)
                for (int f = 0; f < fadeF; f++)
                {
                    float w = (float)Math.Sin((Math.PI * 0.5) * f / fadeF);
                    seg[f * 2] *= w; seg[f * 2 + 1] *= w;
                    int efIdx = segFrames - 1 - f;
                    seg[efIdx * 2] *= w; seg[efIdx * 2 + 1] *= w;
                }
                slices.Add(seg);
                sliceIsSpeech.Add(true);
                if (!string.IsNullOrWhiteSpace(wordTxt)) wordLabels.Add(wordTxt);
            }

            if (slices.Count == 0) { LastActionMsg = "Those source Auto-Clips were cleared — wait for new clips or click Hunt Receipts!"; return GetStatusSnapshot(); }

            // Overlap/gap stitch into one seamless buffer (use gentle 14ms crossfade or user gapMs)
            int gapFrames = (int)(48000.0 * gapMs / 1000.0);
            var offsets = new List<int>();
            int totalOutFrames = 0;
            for (int i = 0; i < slices.Count; i++)
            {
                int sfLen = slices[i].Length / 2;
                int effGap = (i > 0 && sliceIsSpeech[i] && sliceIsSpeech[i - 1]) ? Math.Min(gapFrames, 2400) : Math.Max(0, gapFrames);
                int startPos = (i == 0) ? 0 : Math.Max(0, totalOutFrames + effGap);
                offsets.Add(startPos);
                totalOutFrames = Math.Max(totalOutFrames, startPos + sfLen);
                if (i < wordLabels.Count)
                {
                    syntheticWordTimings.Add(new Dictionary<string, object>
                    {
                        { "word", wordLabels[i] },
                        { "start", startPos / 48000.0 },
                        { "end", (startPos + sfLen) / 48000.0 }
                    });
                }
            }

            float[] stitched = new float[totalOutFrames * 2];
            for (int i = 0; i < slices.Count; i++)
            {
                float[] seg = slices[i];
                int baseFloat = offsets[i] * 2;
                for (int k = 0; k < seg.Length; k++)
                {
                    int idx = baseFloat + k;
                    if (idx < stitched.Length)
                    {
                        float v = stitched[idx] + seg[k];
                        stitched[idx] = v > 0.96f ? 0.96f : (v < -0.96f ? -0.96f : v);
                    }
                }
            }

            // Unified Discord headset acoustic glue EQ across the entire stitched sentence so all pieces share identical timbre!
            if (slices.Count >= 2 && string.IsNullOrEmpty(songifyStyle))
            {
                ApplyDiscordHeadsetRealism(stitched);
            }

            float[] finalAudio;
            string tagPrefix = "WORD-CHOP: ";
            if (!string.IsNullOrEmpty(songifyStyle))
            {
                finalAudio = SongifyEngine.RenderSong(stitched, syntheticWordTimings, songifyStyle);
                tagPrefix = "SONGIFIED CHOP (" + songifyStyle.ToUpperInvariant() + "): ";
            }
            else
            {
                finalAudio = (fx == "normal" && Math.Abs(speed - 1.0f) < 0.01f)
                    ? stitched
                    : TalkboyDsp.Process(stitched, 0f, 1f, fx, speed, false, "all");
            }

            string summary = string.Join(" ", wordLabels.ToArray());
            if (summary.Length > 38) summary = summary.Substring(0, 38) + "...";
            LoadTape(finalAudio, tagPrefix + summary, true);

            if (!string.IsNullOrWhiteSpace(saveName))
            {
                string saved = SaveCurrentTape(saveName);
                var sr = GetStatusSnapshot();
                sr["savedFile"] = saved;
                sr["sounds"] = GetSoundList();
                return sr;
            }

            if (loadOnly)
            {
                LastActionMsg = "Assembled Word-Chop onto deck: \"" + summary + "\"";
                return GetStatusSnapshot();
            }

            PlayRawProcessed(finalAudio, false, monitorOnly, (monitorOnly ? "PREVIEW CHOP: \"" : "BLASTING CHOP: \"") + summary + "\"");
            return GetStatusSnapshot();
        }

        public Dictionary<string, object> KeepAutoClipToSoundboard(string fileName)
        {
            string safe = Path.GetFileName(fileName ?? "");
            string src = Path.Combine(AutoClipsDir, safe);
            if (File.Exists(src))
            {
                string dst = Path.Combine(SoundsDir, safe);
                File.Copy(src, dst, true);
                LastActionMsg = "Saved auto-clip permanently to Soundboard: " + safe;
            }
            var r = GetAutoClipsSnapshot();
            r["sounds"] = GetSoundList();
            return r;
        }

        public Dictionary<string, object> DeleteAutoClip(string fileName)
        {
            string safe = Path.GetFileName(fileName ?? "");
            lock (_autoClipLock)
            {
                _autoClips.RemoveAll(x => string.Equals(Convert.ToString(x["file"]), safe, StringComparison.OrdinalIgnoreCase));
                try { File.Delete(Path.Combine(AutoClipsDir, safe)); } catch { }
                SaveAutoClipsIndexLocked();
            }
            return GetAutoClipsSnapshot();
        }

        public Dictionary<string, object> ClearAutoClips()
        {
            lock (_autoClipLock)
            {
                foreach (var x in _autoClips) { try { File.Delete(Path.Combine(AutoClipsDir, Path.GetFileName(Convert.ToString(x["file"])))); } catch { } }
                _autoClips.Clear();
                SaveAutoClipsIndexLocked();
            }
            lock (_chopLock) { _chopWordCache.Clear(); }
            if (Speakers != null) Speakers.ResetSpeakers();
            LastActionMsg = "Cleared Auto-Clips inbox & reset Word Vault.";
            return GetAutoClipsSnapshot();
        }

        private static void DisposeUnusedDevices(IEnumerable<MMDevice> devices, params MMDevice[] keep)
        {
            if (devices == null) return;
            foreach (var d in devices)
            {
                if (d == null) continue;
                bool isKept = false;
                if (keep != null)
                {
                    for (int i = 0; i < keep.Length; i++) if (ReferenceEquals(d, keep[i])) { isKept = true; break; }
                }
                if (!isKept) { try { d.Dispose(); } catch { } }
            }
        }

        private static bool IsDiscordFamilyProcessName(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            return procName.Equals("Discord", StringComparison.OrdinalIgnoreCase) ||
                   procName.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase) ||
                   procName.Equals("DiscordCanary", StringComparison.OrdinalIgnoreCase) ||
                   procName.Equals("Vesktop", StringComparison.OrdinalIgnoreCase) ||
                   procName.Equals("Equibop", StringComparison.OrdinalIgnoreCase) ||
                   procName.Equals("Legcord", StringComparison.OrdinalIgnoreCase);
        }

        // True for full-mix capture buses on hardware/software mixers (Broadcast Stream Mix, Wave Link Stream, Stereo Mix)
        // which carry Discord+Game+Music together and MUST NOT be auto-selected as the user's Microphone (prevents echo!)
        private static bool IsBroadcastMixCaptureDevice(string friendlyName)
        {
            if (string.IsNullOrEmpty(friendlyName)) return false;
            return friendlyName.IndexOf("Broadcast Stream Mix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Stream Mix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Wave Link Stream", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Wave Link Monitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Monitor Mix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Stereo Mix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("What U Hear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // True for dedicated Discord/Voice Chat playback buses on gaming & studio mixers (GoXLR, Fifine SC3, Wave Link, Voicemeeter, Sonar, Rodecaster, MixAmp, Razer, Bridge Cast)
        private static bool IsMixerChatRenderDevice(string friendlyName)
        {
            if (string.IsNullOrEmpty(friendlyName)) return false;
            if (friendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return friendlyName.StartsWith("Chat (", StringComparison.OrdinalIgnoreCase) ||
                   friendlyName.IndexOf("Voice Chat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Headset Earphone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Sonar - Chat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("AUX VAIO", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("VoiceMeeter Aux", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("MixAmp Pro Voice", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("GameDAC Chat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Bridge Cast Chat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (friendlyName.IndexOf("Rodecaster", StringComparison.OrdinalIgnoreCase) >= 0 && friendlyName.IndexOf("Chat", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // True for main headphone/system/game output buses on hardware & software mixers (preferred over HDMI monitor speakers!)
        private static bool IsMixerMainRenderDevice(string friendlyName)
        {
            if (string.IsNullOrEmpty(friendlyName)) return false;
            if (friendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (IsMixerChatRenderDevice(friendlyName)) return false;
            return friendlyName.IndexOf("GoXLR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("FIFINE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Rodecaster", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("RODECaster", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Wave Link Monitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Elgato Wave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Focusrite", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Scarlett", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Maono", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Bridge Cast", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Razer Audio Mixer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("MixAmp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Sonar - Gaming", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("VoiceMeeter Input", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Yamaha", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Steinberg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("Behringer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendlyName.IndexOf("USB Audio CODEC", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Scans Windows WASAPI AudioSessionManager across active Render endpoints to find the EXACT speaker/chat channel
        // where Discord is outputting voice (solves SteelSeries Sonar / Arctis / Astro / HyperX Game-vs-Chat split headsets!)
        private static bool TryFindDiscordAudioSessionEndpoint(out string deviceIdOut, out string friendlyNameOut, out float maxPeakOut)
        {
            deviceIdOut = "";
            friendlyNameOut = "";
            maxPeakOut = 0f;
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    {
                        using (dev)
                        {
                            if (dev.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            try
                            {
                                var sessions = dev.AudioSessionManager.Sessions;
                                for (int i = 0; i < sessions.Count; i++)
                                {
                                    var s = sessions[i];
                                    uint spid = s.GetProcessID;
                                    if (spid == 0) continue;
                                    string pName = "";
                                    try { using (var p = Process.GetProcessById((int)spid)) pName = p.ProcessName; } catch { }
                                    if (IsDiscordFamilyProcessName(pName))
                                    {
                                        float pk = 0f;
                                        try { pk = s.AudioMeterInformation.MasterPeakValue; } catch { }
                                        if (string.IsNullOrEmpty(deviceIdOut) || pk > maxPeakOut)
                                        {
                                            deviceIdOut = dev.ID;
                                            friendlyNameOut = dev.FriendlyName;
                                            maxPeakOut = pk;
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
            return !string.IsNullOrEmpty(deviceIdOut);
        }

        public List<Dictionary<string, object>> GetDevices(DataFlow flow)
        {
            var list = new List<Dictionary<string, object>>();
            using (var enumerator = new MMDeviceEnumerator())
            {
                foreach (var dev in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    using (dev)
                    {
                        var d = new Dictionary<string, object>();
                        d["id"] = dev.ID; d["name"] = dev.FriendlyName;
                        list.Add(d);
                    }
                }
            }
            return list;
        }

        public void RefreshAndStartAudio(bool autoDetect)
        {
            lock (_deviceLock)
            {
                StopPlayback();
                TearDownDevicesLocked();

                using (var enumerator = new MMDeviceEnumerator())
                {
                    var renders = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
                    var captures = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
                    MMDevice defRender = null, defCap = null;
                    MMDevice monDev = null, discDev = null, lbDev = null, micDev = null;

                    try
                    {
                        MMDevice cableRender = renders.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE Input", StringComparison.OrdinalIgnoreCase) >= 0 && d.FriendlyName.IndexOf("16ch", StringComparison.OrdinalIgnoreCase) < 0);
                        HasVBCable = (cableRender != null);

                        if (autoDetect || string.IsNullOrEmpty(SelectedDiscordOutId) || !renders.Any(d => d.ID == SelectedDiscordOutId))
                            SelectedDiscordOutId = cableRender != null ? cableRender.ID : "";

                        if (autoDetect || string.IsNullOrEmpty(SelectedMonitorOutId) || !renders.Any(d => d.ID == SelectedMonitorOutId))
                        {
                            try { defRender = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); } catch { }
                            MMDevice realSpk = (defRender != null && defRender.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0 ? renders.FirstOrDefault(d => d.ID == defRender.ID) : null)
                                ?? renders.FirstOrDefault(d => IsMixerMainRenderDevice(d.FriendlyName))
                                ?? renders.FirstOrDefault(d => d.FriendlyName.IndexOf("PRO X", StringComparison.OrdinalIgnoreCase) >= 0)
                                ?? renders.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0 && d.FriendlyName.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0 && d.FriendlyName.IndexOf("AMD High Definition", StringComparison.OrdinalIgnoreCase) < 0)
                                ?? renders.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0);
                            SelectedMonitorOutId = realSpk != null ? realSpk.ID : (defRender != null ? defRender.ID : "");
                        }
                        if (autoDetect || string.IsNullOrEmpty(SelectedLoopbackId) || !renders.Any(d => d.ID == SelectedLoopbackId))
                        {
                            // 1st priority: exact Render endpoint hosting Discord's active WASAPI audio session (e.g. Mixer Chat fader!)
                            // 2nd priority: dedicated Mixer Chat Render bus (GoXLR Chat, Fifine Headset Earphone, Wave Link Voice Chat, Voicemeeter Aux, Sonar Chat)
                            // 3rd priority: Windows Default Communications Render endpoint (non-CABLE)
                            // 4th priority: Headphone Monitor endpoint
                            string discSessId, discSessName;
                            float discSessPeak;
                            MMDevice commRender = null;
                            MMDevice mixerChat = renders.FirstOrDefault(d => IsMixerChatRenderDevice(d.FriendlyName));
                            try { commRender = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications); } catch { }
                            try
                            {
                                if (TryFindDiscordAudioSessionEndpoint(out discSessId, out discSessName, out discSessPeak) && renders.Any(d => d.ID == discSessId))
                                    SelectedLoopbackId = discSessId;
                                else if (mixerChat != null)
                                    SelectedLoopbackId = mixerChat.ID;
                                else if (commRender != null && commRender.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0 && renders.Any(d => d.ID == commRender.ID))
                                    SelectedLoopbackId = commRender.ID;
                                else
                                    SelectedLoopbackId = SelectedMonitorOutId;
                            }
                            finally
                            {
                                if (commRender != null) { try { commRender.Dispose(); } catch { } }
                            }
                        }

                        if (autoDetect || string.IsNullOrEmpty(SelectedMicId) || !captures.Any(d => d.ID == SelectedMicId))
                        {
                            try { defCap = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); } catch { }
                            MMDevice realMic = (defCap != null && defCap.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0 && !IsBroadcastMixCaptureDevice(defCap.FriendlyName)
                                    ? captures.FirstOrDefault(d => d.ID == defCap.ID) : null)
                                ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("Chat Mic", StringComparison.OrdinalIgnoreCase) >= 0 || d.FriendlyName.IndexOf("MicrophoneFX", StringComparison.OrdinalIgnoreCase) >= 0 || d.FriendlyName.IndexOf("Out B1", StringComparison.OrdinalIgnoreCase) >= 0)
                                ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("PRO X", StringComparison.OrdinalIgnoreCase) >= 0)
                                ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0 && !IsBroadcastMixCaptureDevice(d.FriendlyName))
                                ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0);
                            SelectedMicId = realMic != null ? realMic.ID : (defCap != null ? defCap.ID : "");
                        }

                        try
                        {
                            monDev = renders.FirstOrDefault(d => d.ID == SelectedMonitorOutId);
                            if (monDev != null)
                            {
                                var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
                                mixer.ReadFully = true;
                                _monitorBeep.Volume = 0.25f;
                                _sidetone.Enabled = HearMyself;
                                _monitorAmbience.Mode = AmbienceMode;
                                _monitorAmbience.Volume = AmbienceVolume * 0.40f;
                                mixer.AddMixerInput(_monitorBeep);
                                mixer.AddMixerInput(_monitorOverlay);
                                mixer.AddMixerInput(_sidetone);
                                mixer.AddMixerInput(_monitorAmbience);
                                var monOut = new WasapiOut(monDev, AudioClientShareMode.Shared, true, 40);
                                monOut.Init(mixer);
                                monOut.Play();
                                lock (_playLock) { _monitorMixer = mixer; _monitorOut = monOut; }
                            }
                        }
                        catch (Exception ex) { LastActionMsg = "Monitor init warning: " + ex.Message; }

                        try
                        {
                            discDev = renders.FirstOrDefault(d => d.ID == SelectedDiscordOutId);
                            if (discDev != null)
                            {
                                var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
                                mixer.ReadFully = true;
                                _micProvider.Enabled = MicPassthrough;
                                _micProvider.Gain = MicGain;
                                _micProvider.LiveFx = LiveMicFx;
                                _discordBeep.Volume = 0.58f;
                                _discordAmbience.Mode = AmbienceMode;
                                _discordAmbience.Volume = AmbienceVolume;
                                mixer.AddMixerInput(_micProvider);
                                mixer.AddMixerInput(_discordBeep);
                                mixer.AddMixerInput(_discordOverlay);
                                mixer.AddMixerInput(_discordAmbience);
                                var discOut = new WasapiOut(discDev, AudioClientShareMode.Shared, true, 30);
                                discOut.Init(mixer);
                                discOut.Play();
                                lock (_playLock) { _discordMixer = mixer; _discordOut = discOut; }
                            }
                        }
                        catch (Exception ex) { LastActionMsg = "Discord cable init warning: " + ex.Message; }

                        lbDev = StartLoopbackLocked(renders);
                        micDev = StartMicLocked(captures);
                    }
                    finally
                    {
                        if (defRender != null) { try { defRender.Dispose(); } catch { } }
                        if (defCap != null) { try { defCap.Dispose(); } catch { } }
                        DisposeUnusedDevices(renders, monDev, discDev, lbDev);
                        DisposeUnusedDevices(captures, micDev);
                    }
                }
            }
        }

        public void SetLiveMicFx(string fx)
        {
            string mode = (fx ?? "off").ToLowerInvariant();
            LiveMicFx = mode;
            _micProvider.LiveFx = mode;
            LastActionMsg = (mode == "off") ? "Live Mic FX: OFF (clean voice)" : ("LIVE VOICE CHANGER: " + mode.ToUpperInvariant() + "!");
            // Play radio cue in monitor ears ONLY so switching modes never blasts Discord unexpectedly
            if (mode == "radio") PlayRawProcessed(TalkboySynth.GenRadioPttStart(), false, true, "LIVE VOICE CHANGER: CS2 RADIO ON!");
        }

        public void SetHearMyself(bool on)
        {
            HearMyself = on;
            _sidetone.Enabled = on;
            LastActionMsg = on ? "Hear Myself (Sidetone): ON — test your live voice FX!" : "Hear Myself (Sidetone): OFF";
        }

        public void CycleLiveMicFx()
        {
            string[] order = new string[] { "off", "metaglasses", "prismizer", "talkbox", "tvbleep", "auxshort", "radio", "xbox360", "demon", "boss", "chipmunk", "choir", "bass", "fakelag", "robot", "cave", "custom" };
            int idx = Array.IndexOf(order, LiveMicFx);
            SetLiveMicFx(order[(idx + 1) % order.Length]);
        }

        // Hands-Free Live Mic Sentence-End Auto-Punctuation (Vine Boom / DUN-DUN / Crickets / Rimshot / Real Squad Laughs!)
        public void SetAutoPunctuate(string mode)
        {
            string m = (mode ?? "off").Trim().ToLowerInvariant();
            if (m == "off")
            {
                AutoPunctuateMode = "off";
                _micProvider.SetPunctuationClip("off", null);
                LastActionMsg = "Hands-Free Mic Auto-Punctuation: OFF";
                return;
            }

            float[] clip = null;
            if (m == "boom") clip = TalkboySynth.GenVineBoom();
            else if (m == "dundun") clip = GaslightSynth.GenLawAndOrderDunDun();
            else if (m == "crickets") clip = GaslightSynth.GenCrickets();
            else if (m == "rimshot") clip = GaslightSynth.GenSitcomChuckle();
            else if (m == "beep") clip = TalkboySynth.GenCensorBeep(0.32);
            else if (m == "squadlaugh")
            {
                clip = BuildRealSquadLaughTrack() ?? GaslightSynth.GenSitcomChuckle();
            }
            else { m = "boom"; clip = TalkboySynth.GenVineBoom(); }

            AutoPunctuateMode = m;
            _micProvider.SetPunctuationClip(m, clip);
            LastActionMsg = "HANDS-FREE MIC PUNCTUATION: " + m.ToUpperInvariant() + " (auto-fires 280ms after every sentence you say!)";
        }

        private float[] BuildRealSquadLaughTrack()
        {
            List<Dictionary<string, object>> snap;
            lock (_autoClipLock) { snap = new List<Dictionary<string, object>>(_autoClips); }
            var laughBuffers = new List<float[]>();
            foreach (var c in snap)
            {
                string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                string reasons = c.ContainsKey("reasons") ? Convert.ToString(c["reasons"]) : "";
                string vibe = Speakers != null ? Speakers.GetClipVibeTag(fn) : "";
                if (vibe.IndexOf("Laugh", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    reasons.IndexOf("Laugh", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string full = Path.Combine(AutoClipsDir, Path.GetFileName(fn));
                    if (!File.Exists(full)) continue;
                    try
                    {
                        float[] dec = DecodeAudioFileToStereo48k(full);
                        if (dec.Length >= 9600)
                        {
                            int capLen = Math.Min(dec.Length, 48000 * 2 * 2); // max 2.0s burst
                            float[] trimmed = new float[capLen];
                            Array.Copy(dec, 0, trimmed, 0, capLen);
                            laughBuffers.Add(trimmed);
                            if (laughBuffers.Count >= 2) break;
                        }
                    }
                    catch { }
                }
            }
            if (laughBuffers.Count == 0) return null;
            if (laughBuffers.Count == 1) return laughBuffers[0];

            int maxLen = Math.Max(laughBuffers[0].Length, laughBuffers[1].Length);
            float[] layered = new float[maxLen];
            for (int i = 0; i < maxLen; i += 2)
            {
                float l = 0f, r = 0f;
                if (i + 1 < laughBuffers[0].Length) { l += laughBuffers[0][i] * 0.72f; r += laughBuffers[0][i + 1] * 0.55f; }
                if (i + 1 < laughBuffers[1].Length) { l += laughBuffers[1][i] * 0.55f; r += laughBuffers[1][i + 1] * 0.72f; }
                layered[i] = Math.Max(-0.94f, Math.Min(0.94f, l));
                layered[i + 1] = Math.Max(-0.94f, Math.Min(0.94f, r));
            }
            return layered;
        }

        // Stealth Psychological Gaslight Overlay: mixes UNDERNEATH open mic so your voice never cuts out!
        public void FireGaslightCue(string kind, bool monitorOnly)
        {
            string k = (kind ?? "smoke").Trim().ToLowerInvariant();
            float[] cue = null;
            float discGain = 0.78f;

            if (k == "ping")
            {
                string realPing = Path.Combine(SoundsDir, "discord-notification.mp3");
                if (File.Exists(realPing)) { try { cue = DecodeAudioFileToStereo48k(realPing); } catch { } }
                if (cue == null || cue.Length < 480) cue = TalkboySynth.GenDiscordJoin();
                discGain = 0.85f;
            }
            else if (k == "knock")
            {
                string realKnock = Path.Combine(SoundsDir, "crazy-realistic-knocking-sound-troll-twitch-streamers_small.mp3");
                if (File.Exists(realKnock)) { try { cue = DecodeAudioFileToStereo48k(realKnock); } catch { } }
                if (cue == null || cue.Length < 480) cue = TalkboySynth.GenDoorKnock();
                discGain = 0.90f;
            }
            else
            {
                cue = GaslightSynth.Generate(k);
                discGain = (k == "smoke" || k == "chirp") ? 0.56f : 0.82f;
            }

            if (cue == null || cue.Length < 480) return;
            _monitorOverlay.Trigger(cue, Math.Max(0.35f, MonitorVolume * 0.75f));
            if (!monitorOnly)
            {
                SetIgnoreLoopbackMs(550);
                _discordOverlay.Trigger(cue, discGain * DiscordVolume);
            }
            LastActionMsg = (monitorOnly ? "PREVIEW GASLIGHT: " : "STEALTH GASLIGHT FIRED (mic stays live!): ") + k.ToUpperInvariant();
        }

        public void SetStealthGaslight(string mode)
        {
            string m = (mode ?? "off").Trim().ToLowerInvariant();
            StealthGaslightMode = m;
            lock (_gaslightLock)
            {
                if (m == "off")
                {
                    _nextGaslightUtc = DateTime.MaxValue;
                    _discordOverlay.Clear();
                    _monitorOverlay.Clear();
                    LastActionMsg = "Stealth Gaslight Timer: OFF";
                }
                else
                {
                    // First stealth chirp/ping fires 8..14s after enabling so user has time to start talking casually!
                    _nextGaslightUtc = DateTime.UtcNow.AddSeconds(_gaslightRng.Next(8, 15));
                    LastActionMsg = "STEALTH GASLIGHT ARMED (" + m.ToUpperInvariant() + ") — fires randomly every 25-45s behind your open mic!";
                }
            }
        }

        // Ghost Discord Crossed-VC Stranger Invader (Ctrl+Alt+J):
        // Authentic Discord Join Chime -> Realistic HyperX/Blue-Yeti Discord headset voice quoting what your teammate
        // JUST yelled 2 seconds ago -> confused awkward pause -> "wrong VC" -> Authentic Discord Leave Chime!
        public Dictionary<string, object> RunGhostDiscordInvader(string scenario, bool monitorOnly, bool loadOnly)
        {
            try
            {
                string sc = (scenario ?? "crossed").Trim().ToLowerInvariant();
                string rawLive = GetFreshLiveCaption();
                if (string.IsNullOrWhiteSpace(rawLive))
                {
                    lock (_autoClipLock)
                    {
                        if (_autoClips.Count > 0 && _autoClips[0].ContainsKey("quote"))
                            rawLive = Convert.ToString(_autoClips[0]["quote"]);
                    }
                }
                string cleanQ = (rawLive ?? "").Replace("\"", "").Trim().TrimEnd('.', ',', '!', '?');
                if (cleanQ.Length > 54) cleanQ = cleanQ.Substring(0, 54).Trim();

                string voice = "k_fenrir";
                string line1, line2;

                if (sc == "admin")
                {
                    voice = "k_michael";
                    line1 = !string.IsNullOrWhiteSpace(cleanQ)
                        ? string.Format("Hey guys quick heads up, Discord Trust and Safety just got an automated voice flag for someone yelling {0}.", cleanQ)
                        : "Hey guys quick heads up, Discord Trust and Safety just got an automated voice report on this channel.";
                    line2 = "Just keep the comms chill for the next ten minutes so the server doesn't get muted, thanks.";
                }
                else if (sc == "study")
                {
                    voice = "k_puck";
                    line1 = "Hey Professor Miller, sorry I'm five minutes late to the organic chemistry review— wait why are people yelling in here?";
                    line2 = "Wait how did Discord put me in someone's gaming call, my bad guys.";
                }
                else
                {
                    voice = "brian";
                    line1 = !string.IsNullOrWhiteSpace(cleanQ)
                        ? string.Format("Yo sorry I'm late boys— wait, who just yelled {0}? Who are you guys?", cleanQ)
                        : "Yo sorry I'm late boys— wait, who the hell are you guys? Is this not Tyler's server?";
                    line2 = "Wait I'm not even in your server, why did Discord bug me into a random voice call? Hold on.";
                }

                LastActionMsg = "Staging Ghost Discord Crossed-VC Stranger...";
                float[] v1 = SynthesizeVoiceSmart(line1, voice, "clean", "+6%", "natural");
                float[] v2 = SynthesizeVoiceSmart(line2, voice, "clean", "+8%", "natural");
                ApplyDiscordHeadsetRealism(v1);
                ApplyDiscordHeadsetRealism(v2);

                float[] full = TalkboySynth.Concat(
                    TalkboySynth.GenDiscordJoin(),
                    TalkboySynth.Silence(0.48),
                    v1,
                    TalkboySynth.Silence(1.12),
                    v2,
                    TalkboySynth.Silence(0.26),
                    TalkboySynth.GenDiscordLeave()
                );

                string lbl = "GHOST VC INVADER (" + sc.ToUpperInvariant() + ")";
                LoadTape(full, lbl, true);
                if (loadOnly)
                {
                    LastActionMsg = "Loaded Ghost Discord VC Invader onto deck!";
                }
                else
                {
                    PlayRawProcessed(full, false, monitorOnly, (monitorOnly ? "PREVIEW " : "LIVE ") + lbl);
                }
            }
            catch (Exception ex) { LastActionMsg = "Ghost VC error: " + ex.Message; }
            return GetStatusSnapshot();
        }

        private static void ApplyDiscordHeadsetRealism(float[] stereo)
        {
            if (stereo == null || stereo.Length < 480) return;
            // Authentic HyperX / Logitech Discord Opus voice-channel frequency response (NOT robot/radio, 100% believable headset!)
            TalkboyDsp.ApplyHighPass(stereo, 118.0, 0.75);
            TalkboyDsp.ApplyLowPass(stereo, 6900.0, 0.75);
            TalkboyDsp.ApplyPeakingEq(stereo, 1850.0, 1.1, 2.2);
            TalkboyDsp.ApplyPeakingEq(stereo, 320.0, 1.0, -1.5);
            float pk = 0f;
            for (int i = 0; i < stereo.Length; i++) { float a = Math.Abs(stereo[i]); if (a > pk) pk = a; }
            float g = (pk > 0.01f) ? Math.Min(3.0f, 0.78f / pk) : 1f;
            for (int i = 0; i < stereo.Length; i++) stereo[i] = (float)Math.Tanh(stereo[i] * g * 1.15f) * 0.84f;
        }

        public void SetAmbience(string mode, float? vol)
        {
            if (mode != null) AmbienceMode = mode.ToLowerInvariant();
            if (vol.HasValue) AmbienceVolume = Math.Max(0f, Math.Min(1f, vol.Value));
            _discordAmbience.Mode = AmbienceMode;
            _discordAmbience.Volume = AmbienceVolume;
            _monitorAmbience.Mode = AmbienceMode;
            _monitorAmbience.Volume = AmbienceVolume * 0.42f;
            if (vol.HasValue) SaveSettings();
            LastActionMsg = (AmbienceMode == "off") ? "Background Ambience: OFF" : ("LIVE AMBIENCE: " + AmbienceMode.ToUpperInvariant());
        }

        public void UpdateVoicelab(float? pitch, float? crunch, float? radio, float? echo, float? robot, float? bass, float? lag)
        {
            if (pitch.HasValue) _micProvider.LabPitch = Math.Max(-12f, Math.Min(12f, pitch.Value));
            if (crunch.HasValue) _micProvider.LabCrunch = Math.Max(0f, Math.Min(1f, crunch.Value));
            if (radio.HasValue) _micProvider.LabRadio = Math.Max(0f, Math.Min(1f, radio.Value));
            if (echo.HasValue) _micProvider.LabEcho = Math.Max(0f, Math.Min(1f, echo.Value));
            if (robot.HasValue) _micProvider.LabRobot = Math.Max(0f, Math.Min(1f, robot.Value));
            if (bass.HasValue) _micProvider.LabBass = Math.Max(0f, Math.Min(1f, bass.Value));
            if (lag.HasValue) _micProvider.LabLag = Math.Max(0f, Math.Min(1f, lag.Value));
            if (LiveMicFx != "custom") SetLiveMicFx("custom");
            SaveSettings();
        }

        public string GetLocalAiDaemonStatusJson()
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:42070/status");
                req.Timeout = 3800;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    if (!string.IsNullOrEmpty(json) && json.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) >= 0)
                        _lastGoodAiStatusJson = json;
                    return json;
                }
            }
            catch
            {
                // If ai-daemon.mjs's TCP port 42070 IS open, it's simply mid-inference crunching a voice clip on ONNX —
                // return cached status instead of falsely flickering "offline" every time someone speaks!
                string cached = _lastGoodAiStatusJson;
                if (!string.IsNullOrEmpty(cached) && IsLocalTcpPortOpen(42070))
                    return cached;
                _lastGoodAiStatusJson = "";
                return "{\"ok\":false,\"kokoro\":\"offline\",\"whisper\":\"offline\"}";
            }
        }

        // Neural WeSpeaker CAM++ 512-D Speaker Embedding + CED-Tiny 527-Class Audio Event Tagging
        private bool AnalyzeAudioBufferNeural(float[] stereo48k, out float[] embOut, out double laughProb, out double screamProb, out double sighProb, out double singProb, bool tagOnly = false)
        {
            embOut = null; laughProb = 0; screamProb = 0; sighProb = 0; singProb = 0;
            if (stereo48k == null || stereo48k.Length < 4800) return false;
            try
            {
                int frames16 = (stereo48k.Length / 2) / 3;
                if (frames16 < 1600) return false;
                float[] mono16 = new float[frames16];
                for (int i = 0; i < frames16; i++)
                {
                    int f = i * 3;
                    mono16[i] = (stereo48k[f * 2] + stereo48k[f * 2 + 1]) * 0.5f;
                }
                byte[] rawBytes = new byte[mono16.Length * 4];
                Buffer.BlockCopy(mono16, 0, rawBytes, 0, rawBytes.Length);

                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:42070/analyze-audio" + (tagOnly ? "?tagOnly=1" : ""));
                req.Method = "POST"; req.Timeout = 12000; req.ContentType = "application/octet-stream"; req.ContentLength = rawBytes.Length;
                using (var s = req.GetRequestStream()) s.Write(rawBytes, 0, rawBytes.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    var obj = JsonHelper.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                    if (obj == null || !obj.ContainsKey("ok") || !Convert.ToBoolean(obj["ok"])) return false;
                    if (obj.ContainsKey("laughProb")) laughProb = Convert.ToDouble(obj["laughProb"], CultureInfo.InvariantCulture);
                    if (obj.ContainsKey("screamProb")) screamProb = Convert.ToDouble(obj["screamProb"], CultureInfo.InvariantCulture);
                    if (obj.ContainsKey("sighProb")) sighProb = Convert.ToDouble(obj["sighProb"], CultureInfo.InvariantCulture);
                    if (obj.ContainsKey("singProb")) singProb = Convert.ToDouble(obj["singProb"], CultureInfo.InvariantCulture);
                    var embArr = obj.ContainsKey("emb") ? (obj["emb"] as System.Collections.ArrayList) : null;
                    if (embArr != null && embArr.Count >= 64)
                    {
                        embOut = new float[embArr.Count];
                        for (int i = 0; i < embArr.Count; i++) embOut[i] = Convert.ToSingle(embArr[i], CultureInfo.InvariantCulture);
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        // Neural DPDFNet2 48kHz Studio Vocal Booth Isolation (strips game/fan/keyboard noise before Songify or Word-Chop!)
        public float[] DenoiseStereo48kNeural(float[] stereo48k)
        {
            if (stereo48k == null || stereo48k.Length < 4800) return stereo48k;
            try
            {
                int frames = Math.Min(stereo48k.Length / 2, 48000 * 12);
                float[] mono48 = new float[frames];
                for (int i = 0; i < frames; i++) mono48[i] = (stereo48k[i * 2] + stereo48k[i * 2 + 1]) * 0.5f;
                byte[] rawBytes = new byte[frames * 4];
                Buffer.BlockCopy(mono48, 0, rawBytes, 0, rawBytes.Length);

                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:42070/denoise48");
                req.Method = "POST"; req.Timeout = 16000; req.ContentType = "application/octet-stream"; req.ContentLength = rawBytes.Length;
                using (var s = req.GetRequestStream()) s.Write(rawBytes, 0, rawBytes.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var ms = new MemoryStream())
                {
                    resp.GetResponseStream().CopyTo(ms);
                    byte[] cleanBytes = ms.ToArray();
                    int outFrames = cleanBytes.Length / 4;
                    if (outFrames < 2400) return stereo48k;
                    float[] cleanMono = new float[outFrames];
                    Buffer.BlockCopy(cleanBytes, 0, cleanMono, 0, outFrames * 4);
                    float[] cleanStereo = new float[outFrames * 2];
                    for (int i = 0; i < outFrames; i++) { cleanStereo[i * 2] = cleanMono[i]; cleanStereo[i * 2 + 1] = cleanMono[i]; }
                    return cleanStereo;
                }
            }
            catch { return stereo48k; }
        }

        // Fingerprints any existing Auto-Clips not yet assigned in config/speakers.json using WeSpeaker CAM++ & CED-Tiny
        // Uses Two-Pass Anchor Clustering (>=1.8s clean clips first, then short exclamations) + thread-safe _backfillLock!
        public Dictionary<string, object> BackfillAutoClipSpeakers(bool forceReset)
        {
            if (Speakers == null) return new Dictionary<string, object> { { "ok", false } };
            lock (_backfillLock)
            {
                if (forceReset) Speakers.ResetSpeakers();

                List<Dictionary<string, object>> snap;
                lock (_autoClipLock) { snap = new List<Dictionary<string, object>>(_autoClips); }

                // Pass 1: Longer clips (>= 1.8s) build rock-solid 512-D speaker anchor centroids; Pass 2: short exclamations
                var ordered = snap.OrderByDescending(c =>
                {
                    double d = c.ContainsKey("durSec") ? Convert.ToDouble(c["durSec"], CultureInfo.InvariantCulture) : 1.0;
                    return d >= 1.8 ? 1 : 0;
                }).ThenBy(c => c.ContainsKey("time") ? Convert.ToString(c["time"]) : "").ToList();

                foreach (var c in ordered)
                {
                    string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                    if (string.IsNullOrEmpty(fn) || (!forceReset && Speakers.HasClipAssigned(fn))) continue;

                    string full = Path.Combine(AutoClipsDir, Path.GetFileName(fn));
                    if (!File.Exists(full)) continue;
                    try
                    {
                        float[] stereo = DecodeAudioFileToStereo48k(full);
                        double dur = (stereo.Length / 2.0) / 48000.0;
                        float[] emb; double lp, sp, sgp, snp;
                        if (AnalyzeAudioBufferNeural(stereo, out emb, out lp, out sp, out sgp, out snp))
                        {
                            double pk = c.ContainsKey("peak") ? Convert.ToDouble(c["peak"], CultureInfo.InvariantCulture) : 0.25;
                            string q = c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "";
                            bool isSelf = c.ContainsKey("origin") && string.Equals(Convert.ToString(c["origin"]), "mic", StringComparison.OrdinalIgnoreCase);
                            Speakers.AssignClip(fn, emb, dur, lp, sp, sgp, snp, pk, q, isSelf);
                        }
                    }
                    catch { }
                }
                return Speakers.GetSnapshot();
            }
        }

        // T-Pain / Schmoyoho Songifier on Live Discord Phrase or Any Saved Clip!
        public Dictionary<string, object> SongifyLivePhrase(string style, bool studioClean, bool monitorOnly, bool loadOnly)
        {
            float[] raw = ReadPhraseAudioByIndex(0);
            if (raw == null || raw.Length < 4800)
            {
                LastActionMsg = "Speak into your mic or wait for someone in Discord first!";
                return GetStatusSnapshot();
            }
            if (studioClean) raw = DenoiseStereo48kNeural(raw);
            int inferMs;
            List<Dictionary<string, object>> words;
            string tx = TranscribeStereoDetailed(raw, out inferMs, out words);
            string quote = !string.IsNullOrWhiteSpace(tx) ? tx : GetFreshLiveCaption();
            return RunSongifyCore(raw, words, quote, style, monitorOnly, loadOnly);
        }

        public Dictionary<string, object> SongifyClip(string source, string fileName, string style, bool studioClean, bool monitorOnly, bool loadOnly)
        {
            string src = string.Equals(source, "sound", StringComparison.OrdinalIgnoreCase) ? "sound" : "autoclip";
            string safe = Path.GetFileName(fileName ?? "");
            string full = ResolveClipPath(src, safe);
            if (full == null) { LastActionMsg = "Clip not found: " + safe; return GetStatusSnapshot(); }

            try
            {
                float[] stereo = DecodeAudioFileToStereo48k(full);
                if (studioClean) stereo = DenoiseStereo48kNeural(stereo);
                var analyzed = AnalyzeClipWords(src, safe);
                var words = (analyzed != null && analyzed.ContainsKey("words")) ? (analyzed["words"] as List<Dictionary<string, object>>) : null;
                string quote = (analyzed != null && analyzed.ContainsKey("text")) ? Convert.ToString(analyzed["text"]) : Path.GetFileNameWithoutExtension(safe);
                return RunSongifyCore(stereo, words, quote, style, monitorOnly, loadOnly);
            }
            catch (Exception ex)
            {
                LastActionMsg = "Songify error: " + ex.Message;
                return GetStatusSnapshot();
            }
        }

        private Dictionary<string, object> RunSongifyCore(float[] stereo48k, List<Dictionary<string, object>> words, string quote, string style, bool monitorOnly, bool loadOnly)
        {
            string mode = (style ?? "whatchasay").Trim().ToLowerInvariant();
            string genreLbl = (mode == "whatchasay" || mode == "prismizer") ? "WHATCHA SAY CHOIR"
                            : (mode == "talkbox") ? "WEST COAST TALKBOX"
                            : (mode == "brainrot") ? "BRAINROT HYPER-EDIT"
                            : (mode == "trap") ? "808 TRAP"
                            : (mode == "ballad") ? "SAD BALLAD"
                            : (mode == "edm") ? "EDM DROP"
                            : "T-PAIN R&B";
            LastActionMsg = "Producing " + genreLbl + "...";

            float[] song = SongifyEngine.RenderSong(stereo48k, words, mode);
            string shortQ = !string.IsNullOrWhiteSpace(quote) ? quote : "Discord Rage Hit";
            if (shortQ.Length > 38) shortQ = shortQ.Substring(0, 38) + "...";
            string deckLbl = "SONG [" + genreLbl + "]: " + shortQ;

            LoadTape(song, deckLbl, true);
            if (loadOnly)
            {
                LastActionMsg = "Loaded song onto deck -> " + deckLbl;
            }
            else
            {
                PlayRawProcessed(song, false, monitorOnly, (monitorOnly ? "PREVIEW " : "SINGING LIVE ") + deckLbl);
            }
            var snap = GetStatusSnapshot();
            snap["songLabel"] = deckLbl;
            return snap;
        }

        // Mines top Out-of-Context Real-Voice Receipts (incl. CS2-native templates!) & Fake 2-Homie Squad Fights from the PERSISTENT Word Vault!
        public Dictionary<string, object> MineComedyReceipts(string speakerId, string category)
        {
            BackfillAutoClipSpeakers(false);
            var analyzedList = new List<Dictionary<string, object>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (Vault != null)
            {
                var vaulted = Vault.GetAnalyzedClips(60, speakerId);
                for (int i = 0; i < vaulted.Count; i++)
                {
                    string fn = vaulted[i].ContainsKey("file") ? Convert.ToString(vaulted[i]["file"]) : "";
                    if (!string.IsNullOrEmpty(fn) && seen.Add(fn)) analyzedList.Add(vaulted[i]);
                }
            }

            List<Dictionary<string, object>> clipsSnap;
            lock (_autoClipLock) { clipsSnap = new List<Dictionary<string, object>>(_autoClips); }

            for (int i = 0; i < Math.Min(25, clipsSnap.Count); i++)
            {
                string fn = clipsSnap[i].ContainsKey("file") ? Convert.ToString(clipsSnap[i]["file"]) : "";
                if (string.IsNullOrEmpty(fn) || seen.Contains(fn)) continue;
                var an = AnalyzeClipWords("autoclip", fn);
                if (an != null && an.ContainsKey("ok") && Convert.ToBoolean(an["ok"]))
                {
                    seen.Add(fn);
                    analyzedList.Add(an);
                }
            }
            var mined = ComedyReceiptMiner.MineReceipts(analyzedList, Speakers, speakerId, category);
            if (Vault != null) mined["vault"] = Vault.GetStatsSnapshot(Speakers);
            if (Speakers != null) mined["speakers"] = Speakers.GetSnapshot()["speakers"];
            return mined;
        }

        // HuggingFace Xenova/all-MiniLM-L6-v2 + WeSpeaker CAM++ Real-Voice Squad Clapback:
        // Replies to what was JUST said in Discord using an ACTUAL past recorded voice clip from another homie (or themselves)!
        public Dictionary<string, object> RunRealVoiceClapback(string mode, string quoteOverride, bool monitorOnly, bool loadOnly)
        {
            string m = (mode ?? "fight").Trim().ToLowerInvariant();
            string heard = !string.IsNullOrWhiteSpace(quoteOverride) ? quoteOverride.Trim() : GetFreshLiveCaption();

            // Identify which homie just spoke live (if live buffer has speech) so "fight" picks a DIFFERENT homie's voice!
            string liveSpkId = "";
            if (string.IsNullOrWhiteSpace(quoteOverride))
            {
                string liveOrig;
                float[] liveAudio = ReadPhraseAudioByIndex(0, out liveOrig);
                if (liveAudio != null && liveAudio.Length >= 6400)
                {
                    if (string.IsNullOrWhiteSpace(heard))
                    {
                        int ms;
                        heard = TranscribeStereoBuffer(liveAudio, out ms);
                    }
                    bool isSelfLive = string.Equals(liveOrig, "mic", StringComparison.OrdinalIgnoreCase);
                    if (isSelfLive)
                    {
                        liveSpkId = "spk_self";
                    }
                    else
                    {
                        float[] liveEmb; double lp, sp, sgp, snp;
                        if (Speakers != null && AnalyzeAudioBufferNeural(liveAudio, out liveEmb, out lp, out sp, out sgp, out snp))
                        {
                            liveSpkId = Speakers.IdentifyLiveEmbedding(liveEmb, false);
                        }
                    }
                }
            }

            var pool = new List<Dictionary<string, object>>();
            var seenPool = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_autoClipLock)
            {
                for (int i = 0; i < _autoClips.Count; i++)
                {
                    var d = new Dictionary<string, object>(_autoClips[i]);
                    d["source"] = "autoclip";
                    string fn = d.ContainsKey("file") ? Convert.ToString(d["file"]) : "";
                    if (!string.IsNullOrEmpty(fn) && seenPool.Add(fn)) pool.Add(d);
                }
            }
            if (Vault != null)
            {
                foreach (var vc in Vault.GetClapbackCandidates(65))
                {
                    string fn = vc.ContainsKey("file") ? Convert.ToString(vc["file"]) : "";
                    if (!string.IsNullOrEmpty(fn) && seenPool.Add(fn)) pool.Add(vc);
                }
            }
            if (pool.Count == 0)
            {
                LastActionMsg = "No Auto-Clips or Vault clips captured yet for Real-Voice Clapback!";
                return GetStatusSnapshot();
            }

            // Query HuggingFace MiniLM-L6-v2 (3ms/quote) for semantic topic relevance
            var simMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(heard))
            {
                var cands = new List<Dictionary<string, object>>();
                foreach (var c in pool)
                {
                    string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                    string q = c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "";
                    if (!string.IsNullOrEmpty(fn) && !string.IsNullOrWhiteSpace(q))
                        cands.Add(new Dictionary<string, object> { { "key", fn }, { "text", q } });
                }
                if (cands.Count > 0)
                {
                    var reqObj = new Dictionary<string, object> { { "query", heard }, { "candidates", cands } };
                    string respTxt = PostJsonToAiDaemonText("/semantic-match", JsonHelper.Serialize(reqObj), 5000);
                    if (!string.IsNullOrEmpty(respTxt))
                    {
                        var parsed = JsonHelper.Deserialize<Dictionary<string, object>>(respTxt);
                        var scoresArr = (parsed != null && parsed.ContainsKey("scores")) ? (parsed["scores"] as System.Collections.ArrayList) : null;
                        if (scoresArr != null)
                        {
                            foreach (var so in scoresArr)
                            {
                                var sd = so as Dictionary<string, object>;
                                if (sd != null && sd.ContainsKey("key") && sd.ContainsKey("sim"))
                                    simMap[Convert.ToString(sd["key"])] = Convert.ToDouble(sd["sim"], CultureInfo.InvariantCulture);
                            }
                        }
                    }
                }
            }

            string heardLow = (heard ?? "").ToLowerInvariant();
            bool heardQuestion = heardLow.Contains("?") || heardLow.StartsWith("what") || heardLow.StartsWith("who") || heardLow.StartsWith("why") || heardLow.StartsWith("how") || heardLow.StartsWith("did ");
            bool heardCallout = heardLow.Contains("low") || heardLow.Contains("hp") || heardLow.Contains("smoke") || heardLow.Contains("flash") || heardLow.Contains("blind") || heardLow.Contains("site") || heardLow.Contains("rush");
            bool heardRage = heardLow.Contains("fuck") || heardLow.Contains("shit") || heardLow.Contains("shut") || heardLow.Contains("stupid") || heardLow.Contains("troll");

            Dictionary<string, object> bestClip = null;
            double bestTotal = -999.0;

            lock (_clapbackLock)
            {
                foreach (var c in pool)
                {
                    string fn = c.ContainsKey("file") ? Convert.ToString(c["file"]) : "";
                    string q = c.ContainsKey("quote") ? Convert.ToString(c["quote"]) : "";
                    double dur = c.ContainsKey("durSec") ? Convert.ToDouble(c["durSec"], CultureInfo.InvariantCulture) : 2.0;
                    int gold = c.ContainsKey("score") ? Convert.ToInt32(c["score"]) : 70;
                    if (string.IsNullOrEmpty(fn) || dur > 5.8) continue;
                    // Don't echo the exact identical sentence that was just spoken 1 second ago
                    if (!string.IsNullOrEmpty(heardLow) && string.Equals(q.Trim(), heard.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                    double sc = gold * 0.25;
                    double sem = simMap.ContainsKey(fn) ? simMap[fn] : 0.0;
                    sc += sem * 46.0;

                    string cLow = q.ToLowerInvariant();
                    if (heardQuestion && (cLow.Contains("no") || cLow.Contains("shut") || cLow.Contains("crazy") || cLow.Contains("trolling") || cLow.Contains("what do you mean")))
                        sc += 28.0;
                    if (heardCallout && (cLow.Contains("blew it") || cLow.Contains("no way") || cLow.Contains("blind") || cLow.Contains("what are you doing") || cLow.Contains("kill")))
                        sc += 24.0;
                    if (heardRage && (cLow.Contains("shut the fuck up") || cLow.Contains("gym") || cLow.Contains("weird") || cLow.Contains("who's trolling")))
                        sc += 26.0;
                    if (dur >= 0.9 && dur <= 3.8) sc += 10.0;

                    string cSpk = Speakers != null ? Speakers.GetClipSpeakerId(fn) : "";
                    if (!string.IsNullOrEmpty(liveSpkId) && !string.IsNullOrEmpty(cSpk))
                    {
                        if (m == "fight" && cSpk != liveSpkId) sc += 30.0;       // Different homie snaps back!
                        else if (m == "selfown" && cSpk == liveSpkId) sc += 35.0; // Same homie contradicts himself!
                    }

                    if (_recentClapbackFiles.Contains(fn)) sc -= 55.0;

                    if (sc > bestTotal) { bestTotal = sc; bestClip = c; }
                }

                if (bestClip != null)
                {
                    string chosenFn = Convert.ToString(bestClip["file"]);
                    _recentClapbackFiles.Add(chosenFn);
                    while (_recentClapbackFiles.Count > 5) _recentClapbackFiles.RemoveAt(0);
                }
            }

            if (bestClip == null) { LastActionMsg = "No matching clapback clip found."; return GetStatusSnapshot(); }

            string winFile = Convert.ToString(bestClip["file"]);
            string winQuote = Convert.ToString(bestClip["quote"]);
            string winSpk = Speakers != null ? Speakers.GetSpeakerLabel(Speakers.GetClipSpeakerId(winFile)) : "";
            string spkTag = !string.IsNullOrEmpty(winSpk) ? ("[" + winSpk + "] ") : "";
            string winSource = bestClip.ContainsKey("source") ? Convert.ToString(bestClip["source"]) : "autoclip";
            string fullPath = ResolveClipPath(winSource, winFile) ?? Path.Combine(AutoClipsDir, Path.GetFileName(winFile));

            float[] samples = DecodeAudioFileToStereo48k(fullPath);
            string deckTag = "CLAPBACK " + spkTag + "\"" + (winQuote.Length > 34 ? winQuote.Substring(0, 34) + "..." : winQuote) + "\"";
            LoadTape(samples, deckTag, true);
            if (loadOnly)
            {
                LastActionMsg = "Matched real-voice clapback -> " + deckTag;
            }
            else
            {
                PlayRawProcessed(samples, false, monitorOnly, (monitorOnly ? "PREVIEW " : "REAL-VOICE ") + deckTag);
            }
            var snap = GetStatusSnapshot();
            snap["clapbackQuote"] = winQuote;
            snap["clapbackSpeaker"] = winSpk;
            return snap;
        }

        private string TranscribeStereoBuffer(float[] stereo, out int inferMs)
        {
            List<Dictionary<string, object>> unusedWords;
            return TranscribeStereoDetailed(stereo, out inferMs, out unusedWords);
        }

        private string TranscribeStereoDetailed(float[] stereo, out int inferMs, out List<Dictionary<string, object>> wordsOut, bool isPartial = false)
        {
            inferMs = 0;
            wordsOut = new List<Dictionary<string, object>>();
            if (stereo == null || stereo.Length < 2400) return "";

            // Condition 48kHz stereo -> properly anti-aliased 16kHz mono Float32 (3-tap box decimation + linear RMS leveling, ZERO tanh consonant distortion!)
            float[] filtered = (float[])stereo.Clone();
            TalkboyDsp.ApplyHighPass(filtered, 75.0, 0.707);
            TalkboyDsp.ApplyLowPass(filtered, 7000.0, 0.707);

            int frames48 = filtered.Length / 2;
            int frames16 = frames48 / 3;
            const int padLead = 2400;  // 150ms leading silence
            const int padTrail = 3200; // 200ms trailing silence
            double padLeadSec = padLead / 16000.0;
            double clipDurSec = frames48 / 48000.0;

            float[] mono16 = new float[padLead + frames16 + padTrail];
            double sumSq = 0.0;
            for (int i = 0; i < frames16; i++)
            {
                int f0 = i * 3;
                float m0 = (filtered[f0 * 2] + filtered[f0 * 2 + 1]) * 0.5f;
                float m1 = (filtered[(f0 + 1) * 2] + filtered[(f0 + 1) * 2 + 1]) * 0.5f;
                float m2 = (filtered[(f0 + 2) * 2] + filtered[(f0 + 2) * 2 + 1]) * 0.5f;
                float m = (m0 + m1 + m2) * (1.0f / 3.0f);
                mono16[padLead + i] = m;
                sumSq += (double)m * m;
            }
            double rms = Math.Sqrt(sumSq / Math.Max(1, frames16));
            if (rms > 0.002)
            {
                float g = (float)Math.Min(12.0, 0.095 / rms);
                float maxScaled = 0f;
                for (int i = padLead; i < padLead + frames16; i++)
                {
                    float a = Math.Abs(mono16[i] * g);
                    if (a > maxScaled) maxScaled = a;
                }
                float scale = (maxScaled > 0.92f) ? (g * (0.92f / maxScaled)) : g;
                for (int i = padLead; i < padLead + frames16; i++)
                    mono16[i] *= scale;
            }
            byte[] rawBytes = new byte[mono16.Length * 4];
            Buffer.BlockCopy(mono16, 0, rawBytes, 0, rawBytes.Length);

            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:42070/transcribe" + (isPartial ? "?partial=1" : ""));
            req.Method = "POST"; req.Timeout = 15000; req.ContentType = "application/octet-stream"; req.ContentLength = rawBytes.Length;
            using (var s = req.GetRequestStream()) s.Write(rawBytes, 0, rawBytes.Length);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                var obj = JsonHelper.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                if (obj != null && obj.ContainsKey("ms")) { try { inferMs = Convert.ToInt32(obj["ms"]); } catch { } }
                if (obj != null && obj.ContainsKey("words"))
                {
                    var arr = obj["words"] as System.Collections.ArrayList;
                    if (arr != null)
                    {
                        foreach (var wObj in arr)
                        {
                            var wd = wObj as Dictionary<string, object>;
                            if (wd == null) continue;
                            string wTxt = wd.ContainsKey("word") ? Convert.ToString(wd["word"]).Trim() : "";
                            double sSec = Math.Max(0.0, (wd.ContainsKey("start") ? Convert.ToDouble(wd["start"], CultureInfo.InvariantCulture) : 0.0) - padLeadSec);
                            double eSec = Math.Min(clipDurSec, (wd.ContainsKey("end") ? Convert.ToDouble(wd["end"], CultureInfo.InvariantCulture) : sSec + 0.12) - padLeadSec);
                            if (!string.IsNullOrEmpty(wTxt) && eSec > sSec + 0.02)
                            {
                                var clean = new Dictionary<string, object>();
                                clean["word"] = wTxt;
                                clean["start"] = Math.Round(sSec, 3);
                                clean["end"] = Math.Round(eSec, 3);
                                wordsOut.Add(clean);
                            }
                        }
                    }
                }
                return (obj != null && obj.ContainsKey("text")) ? Convert.ToString(obj["text"]).Trim() : "";
            }
        }

        // Single-flight local CPU Parakeet TDT / Whisper STT across both Discord & Physical Mic buffers
        public Dictionary<string, object> TranscribePhraseFrames(long startFrame, long endFrame, string origin = "discord")
        {
            var res = new Dictionary<string, object>();
            bool isMic = string.Equals(origin, "mic", StringComparison.OrdinalIgnoreCase);
            string id = (isMic ? "m_" : "d_") + startFrame.ToString(CultureInfo.InvariantCulture) + "_" + endFrame.ToString(CultureInfo.InvariantCulture);
            res["id"] = id;
            res["origin"] = isMic ? "mic" : "discord";

            ManualResetEvent waitEvt = null;
            ManualResetEvent myEvt = null;

            lock (_txLock)
            {
                if (_transcriptCache.ContainsKey(id))
                {
                    res["ok"] = true;
                    res["text"] = _transcriptCache[id];
                    if (_phraseWordsCache.ContainsKey(id)) res["words"] = _phraseWordsCache[id];
                    return res;
                }
                if (_txInFlight.ContainsKey(id))
                {
                    waitEvt = _txInFlight[id];
                }
                else
                {
                    myEvt = new ManualResetEvent(false);
                    _txInFlight[id] = myEvt;
                }
            }

            if (waitEvt != null)
            {
                try { waitEvt.WaitOne(15000); } catch { }
                lock (_txLock)
                {
                    if (_transcriptCache.ContainsKey(id))
                    {
                        res["ok"] = true;
                        res["text"] = _transcriptCache[id];
                        if (_phraseWordsCache.ContainsKey(id)) res["words"] = _phraseWordsCache[id];
                        return res;
                    }
                }
                res["ok"] = false; res["error"] = "Transcript unavailable"; return res;
            }

            try
            {
                float[] stereo = GetRingForOrigin(origin).ReadFrameRange(startFrame, endFrame);
                if (stereo == null || stereo.Length < 2400) { res["ok"] = false; res["error"] = "Phrase expired"; return res; }

                int ms;
                List<Dictionary<string, object>> words;
                string txt = TranscribeStereoDetailed(stereo, out ms, out words, false);
                if (ms > 0) LiveCaptionMs = ms;
                lock (_txLock)
                {
                    if (_transcriptCache.Count > 80) { _transcriptCache.Clear(); _phraseWordsCache.Clear(); }
                    _transcriptCache[id] = txt;
                    _phraseWordsCache[id] = words;
                }
                res["ok"] = true; res["text"] = txt; res["words"] = words; res["ms"] = ms; return res;
            }
            catch (Exception ex) { res["ok"] = false; res["error"] = ex.Message; return res; }
            finally
            {
                lock (_txLock) { _txInFlight.Remove(id); }
                try { myEvt.Set(); } catch { }
                ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(500); try { myEvt.Dispose(); } catch { } });
            }
        }

        private static byte[] PostJsonToAiDaemonBytes(string endpoint, string jsonBody, int timeoutMs)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:42070" + endpoint);
                req.Method = "POST"; req.Timeout = timeoutMs; req.ContentType = "application/json"; req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if (resp.StatusCode != HttpStatusCode.OK) return null;
                    using (var ms = new MemoryStream())
                    {
                        resp.GetResponseStream().CopyTo(ms);
                        return ms.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        private static string PostJsonToAiDaemonText(string endpoint, string jsonBody, int timeoutMs)
        {
            byte[] raw = PostJsonToAiDaemonBytes(endpoint, jsonBody, timeoutMs);
            return raw != null ? Encoding.UTF8.GetString(raw) : null;
        }

        // Deadlock-free, injection-free Node runner (JSON file args + async pipe drain + Kill on timeout)
        private string RunNodeJsonScript(string scriptPath, string flag, object payloadObj, int timeoutMs, out int exitCode)
        {
            exitCode = -1;
            string reqPath = Path.Combine(Path.GetTempPath(), "talkboy_req_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(reqPath, JsonHelper.Serialize(payloadObj), new UTF8Encoding(false));
                var psi = new ProcessStartInfo
                {
                    FileName = NodeExe,
                    Arguments = string.Format("\"{0}\" {1} \"{2}\"", scriptPath, flag, reqPath),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                var stdout = new StringBuilder();
                var stderr = new StringBuilder();
                using (var proc = new Process())
                {
                    proc.StartInfo = psi;
                    proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) stdout.AppendLine(e.Data); };
                    proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) stderr.AppendLine(e.Data); };
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(timeoutMs))
                    {
                        try { proc.Kill(); } catch { }
                        return "";
                    }
                    proc.WaitForExit(); // flush async output buffers
                    exitCode = proc.ExitCode;
                    return stdout.ToString().Trim();
                }
            }
            catch { return ""; }
            finally { try { if (File.Exists(reqPath)) File.Delete(reqPath); } catch { } }
        }

        public void SetBeepHold(bool active)
        {
            if (BeepHolding == active) return;
            BeepHolding = active;
            _discordBeep.Active = active;
            _monitorBeep.Active = active;
            _micProvider.Ducked = active || (IsPlaying() && !IsPreviewing && DuckMicWhilePlaying);
            LastActionMsg = active ? "CENSOR BEEP LIVE!" : "Censor beep released.";
        }

        public void PlaySynthSfx(string name, bool monitorOnly)
        {
            float[] samples = TalkboySynth.GenerateSfx(name);
            PlayRawProcessed(samples, false, monitorOnly, (monitorOnly ? "PREVIEW SFX: " : "BLASTING SFX: ") + (name ?? "beep").ToUpperInvariant());
        }

        // 100% Free Local AI Synthesis (Warm Kokoro-82M / Edge Daemon -> Node Edge Fallback -> Offline SAPI)
        public float[] SynthesizeVoiceSmart(string text, string voiceKey, string persona, string rateOpt, string styleOpt)
        {
            if (string.IsNullOrWhiteSpace(text)) return new float[0];
            string vk = (voiceKey ?? "brian").ToLowerInvariant();
            bool useOfflineSapi = (vk == "david" || vk == "zira" || !NeuralTtsAvailable);

            if (!useOfflineSapi)
            {
                string tmpFile = Path.Combine(Path.GetTempPath(), "talkboy_tts_" + Guid.NewGuid().ToString("N") + ".audio");
                try
                {
                    // Warm local AI daemon returns raw audio bytes directly (never touches filesystem from daemon!)
                    var dReq = new Dictionary<string, object> { { "text", text }, { "voice", vk }, { "style", styleOpt ?? "" } };
                    byte[] audioBytes = PostJsonToAiDaemonBytes("/tts", JsonHelper.Serialize(dReq), 25000);
                    if (audioBytes != null && audioBytes.Length > 128)
                    {
                        File.WriteAllBytes(tmpFile, audioBytes);
                        float[] dec = DecodeAudioFileToStereo48k(tmpFile);
                        dec = TalkboyDsp.AutoTrimSilence(dec, 0.008f);
                        return TalkboySynth.ApplyPersonaDsp(dec, persona);
                    }

                    // Fallback to standalone speak.mjs via safe JSON file (zero CLI arg injection!)
                    string rate = !string.IsNullOrEmpty(rateOpt) ? rateOpt : (persona == "chipmunk" ? "+22%" : (persona == "radio" ? "+6%" : "+4%"));
                    var job = new Dictionary<string, object>
                    {
                        { "text", text }, { "voice", vk }, { "rate", rate }, { "pitch", "+0Hz" },
                        { "style", styleOpt ?? "" }, { "outFile", tmpFile }
                    };
                    int code;
                    RunNodeJsonScript(AiSpeakScript, "--req", job, 18000, out code);
                    if (code == 0 && File.Exists(tmpFile) && new FileInfo(tmpFile).Length > 128)
                    {
                        float[] dec = DecodeAudioFileToStereo48k(tmpFile);
                        dec = TalkboyDsp.AutoTrimSilence(dec, 0.008f);
                        return TalkboySynth.ApplyPersonaDsp(dec, persona);
                    }
                }
                catch { }
                finally { try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { } }
            }
            return TalkboySynth.SynthesizeOfflineSapi(text, vk, persona);
        }

        public void RunCharacterTts(string text, string voice, string persona, string style, bool monitorOnly, bool loadOnly)
        {
            if (string.IsNullOrWhiteSpace(text)) { LastActionMsg = "Type something in the AI Voice Box first!"; return; }
            try
            {
                LastActionMsg = "Generating AI voice (" + voice + " / " + persona + ")...";
                float[] samples = SynthesizeVoiceSmart(text, voice, persona, null, style);
                if (samples.Length < 480) { LastActionMsg = "TTS produced empty audio."; return; }
                string shortTxt = text.Length > 26 ? text.Substring(0, 26) + "..." : text;
                LoadTape(samples, "AI [" + (voice ?? "brian").ToUpperInvariant() + "/" + (persona ?? "clean").ToUpperInvariant() + "]: " + shortTxt, true);
                if (loadOnly) { LastActionMsg = "Loaded AI voice onto deck: \"" + shortTxt + "\""; return; }
                PlayRawProcessed(samples, false, monitorOnly, (monitorOnly ? "PREVIEW AI: " : "BLASTING AI: ") + "\"" + shortTxt + "\"");
            }
            catch (Exception ex) { LastActionMsg = "TTS error: " + ex.Message; }
        }

        // Two-Person Character Dialogue Engine (Warm Kokoro-82M + Parallel Edge Neural!)
        public void RunTwoPersonConvo(string jsonBody, bool monitorOnly)
        {
            try
            {
                var payload = JsonHelper.Deserialize<Dictionary<string, object>>(jsonBody);
                if (payload == null || !payload.ContainsKey("lines")) { LastActionMsg = "No conversation lines provided."; return; }
                string lbl;
                float[] mixed = SynthesizeTwoPersonBuffer(payload, out lbl);
                if (mixed == null || mixed.Length < 480) return;
                LoadTape(mixed, lbl, true);
                PlayRawProcessed(mixed, false, monitorOnly, (monitorOnly ? "PREVIEW " : "BLASTING ") + lbl);
            }
            catch (Exception ex) { LastActionMsg = "Convo error: " + ex.Message; }
        }

        private float[] SynthesizeTwoPersonBuffer(Dictionary<string, object> payload, out string labelOut)
        {
            labelOut = "CONVO";
            if (payload == null || !payload.ContainsKey("lines")) { LastActionMsg = "No conversation lines provided."; return null; }

            string voiceA = payload.ContainsKey("voiceA") ? Convert.ToString(payload["voiceA"]) : "k_adam";
            string personaA = payload.ContainsKey("personaA") ? Convert.ToString(payload["personaA"]) : "spartan";
            string voiceB = payload.ContainsKey("voiceB") ? Convert.ToString(payload["voiceB"]) : "k_puck";
            string personaB = payload.ContainsKey("personaB") ? Convert.ToString(payload["personaB"]) : "clean";
            string style = payload.ContainsKey("style") ? Convert.ToString(payload["style"]) : "";
            int gapMs = payload.ContainsKey("gapMs") ? Convert.ToInt32(payload["gapMs"]) : -40;

            var rawLines = payload["lines"] as System.Collections.ArrayList;
            if (rawLines == null || rawLines.Count == 0) { LastActionMsg = "Add at least 1 line to the conversation!"; return null; }

            LastActionMsg = "Synthesizing 2-voice dialogue (" + rawLines.Count + " lines)...";

            var parsedLines = new List<Dictionary<string, string>>();
            var daemonJobs = new List<Dictionary<string, object>>();
            var daemonJobIndices = new List<int>();
            var tempFiles = new List<string>();

            for (int i = 0; i < rawLines.Count; i++)
            {
                var lineObj = rawLines[i] as Dictionary<string, object>;
                if (lineObj == null) continue;
                string spk = (lineObj.ContainsKey("speaker") ? Convert.ToString(lineObj["speaker"]) : "A").ToUpperInvariant();
                string txt = (lineObj.ContainsKey("text") ? Convert.ToString(lineObj["text"]) : "").Trim();
                if (string.IsNullOrEmpty(txt)) continue;

                string v = (spk == "B") ? voiceB : voiceA;
                string p = (spk == "B") ? personaB : personaA;
                string outAudio = Path.Combine(Path.GetTempPath(), "talkboy_line_" + Guid.NewGuid().ToString("N") + ".audio");
                tempFiles.Add(outAudio);

                var item = new Dictionary<string, string>();
                item["speaker"] = spk; item["text"] = txt; item["voice"] = v; item["persona"] = p; item["file"] = outAudio;
                int parsedIdx = parsedLines.Count;
                parsedLines.Add(item);

                if (NeuralTtsAvailable && v != "david" && v != "zira")
                {
                    var job = new Dictionary<string, object>();
                    job["text"] = txt; job["voice"] = v; job["style"] = style;
                    job["rate"] = (p == "chipmunk") ? "+22%" : "+6%";
                    job["pitch"] = "+0Hz";
                    daemonJobs.Add(job);
                    daemonJobIndices.Add(parsedIdx);
                }
            }

            if (parsedLines.Count == 0) { LastActionMsg = "Conversation has no text!"; return null; }

            try
            {
                if (daemonJobs.Count > 0)
                {
                    bool daemonOk = false;
                    string respJson = PostJsonToAiDaemonText("/batch", JsonHelper.Serialize(daemonJobs), 35000);
                    if (!string.IsNullOrEmpty(respJson))
                    {
                        try
                        {
                            var respObj = JsonHelper.Deserialize<Dictionary<string, object>>(respJson);
                            var results = (respObj != null && respObj.ContainsKey("results")) ? (respObj["results"] as System.Collections.ArrayList) : null;
                            if (results != null && results.Count == daemonJobs.Count)
                            {
                                for (int j = 0; j < results.Count; j++)
                                {
                                    var rItem = results[j] as Dictionary<string, object>;
                                    if (rItem != null && rItem.ContainsKey("audioBase64"))
                                    {
                                        byte[] audio = Convert.FromBase64String(Convert.ToString(rItem["audioBase64"]));
                                        if (audio.Length > 128)
                                            File.WriteAllBytes(parsedLines[daemonJobIndices[j]]["file"], audio);
                                    }
                                }
                                daemonOk = true;
                            }
                        }
                        catch { }
                    }

                    if (!daemonOk)
                    {
                        var fallbackJobs = new List<Dictionary<string, object>>();
                        for (int j = 0; j < daemonJobs.Count; j++)
                        {
                            var fj = new Dictionary<string, object>(daemonJobs[j]);
                            fj["outFile"] = parsedLines[daemonJobIndices[j]]["file"];
                            fallbackJobs.Add(fj);
                        }
                        int code;
                        RunNodeJsonScript(AiSpeakScript, "--batch", fallbackJobs, 22000, out code);
                    }
                }

                var processedSegments = new List<float[]>();
                foreach (var item in parsedLines)
                {
                    float[] seg = null;
                    if (File.Exists(item["file"]) && new FileInfo(item["file"]).Length > 128)
                    {
                        float[] dec = DecodeAudioFileToStereo48k(item["file"]);
                        dec = TalkboyDsp.AutoTrimSilence(dec, 0.015f);
                        seg = TalkboySynth.ApplyPersonaDsp(dec, item["persona"]);
                    }
                    else
                    {
                        seg = TalkboySynth.SynthesizeOfflineSapi(item["text"], item["voice"], item["persona"]);
                    }
                    if (seg != null && seg.Length >= 480)
                    {
                        float pMax = 0f;
                        for (int k = 0; k < seg.Length; k++) { float a = Math.Abs(seg[k]); if (a > pMax) pMax = a; }
                        float targetPeak = (item["persona"] == "roommate") ? 0.70f : 0.88f;
                        if (pMax > 0.01f)
                        {
                            float normG = Math.Min(3.5f, targetPeak / pMax);
                            for (int k = 0; k < seg.Length; k++) seg[k] *= normG;
                        }
                        float gL = (item["speaker"] == "A") ? 1.0f : 0.84f;
                        float gR = (item["speaker"] == "B") ? 1.0f : 0.84f;
                        for (int k = 0; k < seg.Length; k += 2) { seg[k] *= gL; seg[k + 1] *= gR; }
                        processedSegments.Add(seg);
                    }
                }

                if (processedSegments.Count == 0) { LastActionMsg = "Could not synthesize conversation audio."; return null; }

                int gapFrames = (int)(48000.0 * gapMs / 1000.0);
                int totalFrames = 0;
                var offsets = new List<int>();
                for (int i = 0; i < processedSegments.Count; i++)
                {
                    int segF = processedSegments[i].Length / 2;
                    int startF = (i == 0) ? 0 : Math.Max(0, totalFrames + gapFrames);
                    offsets.Add(startF);
                    totalFrames = Math.Max(totalFrames, startF + segF);
                }

                float[] mixed = new float[totalFrames * 2];
                for (int i = 0; i < processedSegments.Count; i++)
                {
                    float[] seg = processedSegments[i];
                    int startFloat = offsets[i] * 2;
                    for (int k = 0; k < seg.Length; k++)
                    {
                        int idx = startFloat + k;
                        if (idx < mixed.Length)
                        {
                            float v = mixed[idx] + seg[k];
                            mixed[idx] = v > 0.98f ? 0.98f : (v < -0.98f ? -0.98f : v);
                        }
                    }
                }

                labelOut = string.Format("CONVO ({0} vs {1}, {2} lines)", voiceA.ToUpperInvariant(), voiceB.ToUpperInvariant(), processedSegments.Count);
                return mixed;
            }
            finally
            {
                foreach (var f in tempFiles) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
            }
        }

        public Dictionary<string, object> RunAiWriter(string mode, string topic)
        {
            var fallback = new Dictionary<string, object>();
            try
            {
                // 1. Try local HuggingFace Qwen2.5-0.5B-Instruct (ONNX CPU, live context-aware CS2 comedy!)
                var llmReq = new Dictionary<string, object>
                {
                    { "mode", mode ?? "roast" },
                    { "topic", topic ?? "CS2 whiff" },
                    { "quote", GetFreshLiveCaption() },
                    { "map", Cs2Gsi != null ? Cs2Gsi.GetActiveMapPretty() : "" }
                };
                string llmJson = PostJsonToAiDaemonText("/generate-comedy", JsonHelper.Serialize(llmReq), 18000);
                if (!string.IsNullOrEmpty(llmJson))
                {
                    var parsed = JsonHelper.Deserialize<Dictionary<string, object>>(llmJson);
                    if (parsed != null && parsed.ContainsKey("ok") && Convert.ToBoolean(parsed["ok"]))
                        return parsed;
                }

                // 2. Instant offline fallback
                var req = new Dictionary<string, object> { { "mode", mode ?? "roast" }, { "topic", topic ?? "CS2 whiff" } };
                int code;
                string stdout = RunNodeJsonScript(AiWriterScript, "--req", req, 10000, out code);
                if (!string.IsNullOrWhiteSpace(stdout))
                    return JsonHelper.Deserialize<Dictionary<string, object>>(stdout);
                fallback["ok"] = false;
                fallback["error"] = "Writer returned empty output";
            }
            catch (Exception ex) { fallback["ok"] = false; fallback["error"] = ex.Message; }
            return fallback;
        }

        public void RunChaosCombo(string stepsSpec, bool monitorOnly, bool saveAsTape)
        {
            if (string.IsNullOrWhiteSpace(stepsSpec)) return;
            string[] tokens = stepsSpec.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            var chunks = new List<float[]>();
            var labelParts = new List<string>();

            foreach (string rawTok in tokens)
            {
                string tok = rawTok.Trim();
                if (string.IsNullOrEmpty(tok)) continue;
                string[] p = tok.Split(new char[] { ':' }, 4);
                string kind = p[0].ToLowerInvariant();

                if (kind == "sfx" && p.Length >= 2) { chunks.Add(TalkboySynth.GenerateSfx(p[1])); labelParts.Add(p[1].ToUpperInvariant()); }
                else if (kind == "pause" && p.Length >= 2)
                {
                    double ms;
                    if (double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ms))
                        chunks.Add(TalkboySynth.Silence(Math.Max(0.05, Math.Min(2.0, ms / 1000.0))));
                }
                else if (kind == "lastphrase" || kind == "phrase2")
                {
                    string fx = (p.Length >= 2 && !string.IsNullOrEmpty(p[1])) ? p[1] : LastFx;
                    float spd = (p.Length >= 3) ? (float)ParseDoubleSafe(p[2], DefaultSpeedForFx(fx)) : DefaultSpeedForFx(fx);
                    float[] clip = ReadPhraseAudioByIndex(kind == "phrase2" ? 1 : 0);
                    if (clip.Length >= 2400) { chunks.Add(TalkboyDsp.Process(clip, 0f, 1f, fx, spd, VoiceFocus, VoiceBand)); labelParts.Add("PHRASE(" + fx + ")"); }
                }
                else if (kind == "tape")
                {
                    string fx = (p.Length >= 2 && !string.IsNullOrEmpty(p[1])) ? p[1] : LastFx;
                    float spd = (p.Length >= 3) ? (float)ParseDoubleSafe(p[2], LastSpeed) : LastSpeed;
                    float[] cur; bool pre;
                    lock (_tapeLock) { cur = _tapeSamples; pre = _tapeIsPreProcessed; }
                    if (cur != null && cur.Length >= 480) { chunks.Add(TalkboyDsp.Process(cur, LastTrimStart, LastTrimEnd, fx, spd, VoiceFocus && !pre, VoiceBand)); labelParts.Add("TAPE"); }
                }
                else if (kind == "tts" && p.Length >= 4)
                {
                    float[] tts = SynthesizeVoiceSmart(p[3], p[1], p[2], null, null);
                    if (tts.Length >= 480) { chunks.Add(tts); labelParts.Add("AI-TTS"); }
                }
                else if (kind == "sound" && p.Length >= 2)
                {
                    string safe = Path.GetFileName(p[1]);
                    string full = Path.Combine(SoundsDir, safe);
                    if (File.Exists(full))
                    {
                        try { float[] dec = DecodeAudioFileToStereo48k(full); if (dec.Length >= 480) { chunks.Add(dec); labelParts.Add(Path.GetFileNameWithoutExtension(safe)); } } catch { }
                    }
                }
                chunks.Add(TalkboySynth.Silence(0.035));
            }

            if (chunks.Count == 0) { LastActionMsg = "Combo had no audio yet — wait for Discord speech or add TTS/SFX!"; return; }
            float[] stitched = TalkboySynth.Concat(chunks.ToArray());
            string comboLbl = "COMBO: " + string.Join(" → ", labelParts.ToArray());
            if (comboLbl.Length > 48) comboLbl = comboLbl.Substring(0, 48) + "...";
            if (saveAsTape) LoadTape(stitched, comboLbl, true);
            PlayRawProcessed(stitched, false, monitorOnly, (monitorOnly ? "PREVIEW " : "BLASTING ") + comboLbl);
        }

        private float[] ReadPhraseAudioByIndex(int indexFromNewest)
        {
            string unusedOrig;
            return ReadPhraseAudioByIndex(indexFromNewest, out unusedOrig);
        }

        private float[] ReadPhraseAudioByIndex(int indexFromNewest, out string originOut)
        {
            originOut = "discord";
            List<Dictionary<string, object>> unusedTl;
            var list = GetMergedPhrases(out unusedTl);
            if (list != null && list.Count > indexFromNewest)
            {
                var item = list[indexFromNewest];
                originOut = item.ContainsKey("origin") ? Convert.ToString(item["origin"]) : "discord";
                long sf = Convert.ToInt64(item["startFrame"]);
                long ef = Convert.ToInt64(item["endFrame"]);
                return GetRingForOrigin(originOut).ReadFrameRange(sf, ef);
            }

            string vm = (VoiceSourceMode ?? "both").ToLowerInvariant();
            if (vm == "me")
            {
                originOut = "mic";
                float[] fbMic = _micRing.ReadLast(48000 * 2 * 4);
                return AutoTrimSilence ? TalkboyDsp.AutoTrimSilence(fbMic, 0.016f) : fbMic;
            }

            float[] fallback = _loopbackRing.ReadLast(48000 * 2 * 4);
            float[] trimmedDisc = AutoTrimSilence ? TalkboyDsp.AutoTrimSilence(fallback, 0.012f) : fallback;
            if (vm == "both" && (trimmedDisc == null || trimmedDisc.Length < 4800))
            {
                float[] fbMic = _micRing.ReadLast(48000 * 2 * 4);
                float[] trimmedMic = AutoTrimSilence ? TalkboyDsp.AutoTrimSilence(fbMic, 0.016f) : fbMic;
                if (trimmedMic != null && trimmedMic.Length >= 4800) { originOut = "mic"; return trimmedMic; }
            }
            return trimmedDisc;
        }

        private static double ParseDoubleSafe(string s, double fb)
        {
            double v;
            return (!string.IsNullOrEmpty(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) ? v : fb;
        }

        public void RestartLoopbackOnly()
        {
            lock (_deviceLock)
            {
                TearDownLoopbackLocked();
                using (var enumerator = new MMDeviceEnumerator())
                {
                    var renders = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
                    MMDevice kept = StartLoopbackLocked(renders);
                    DisposeUnusedDevices(renders, kept);
                }
            }
        }

        private void RestartMicOnly()
        {
            lock (_deviceLock)
            {
                TearDownMicLocked();
                using (var enumerator = new MMDeviceEnumerator())
                {
                    var captures = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
                    MMDevice kept = StartMicLocked(captures);
                    DisposeUnusedDevices(captures, kept);
                }
            }
        }

        private void TearDownMicLocked()
        {
            try
            {
                if (_micCapture != null)
                {
                    _micCapture.DataAvailable -= OnMicData;
                    _micCapture.StopRecording();
                    _micCapture.Dispose();
                    _micCapture = null;
                }
            }
            catch { }
        }

        private MMDevice StartMicLocked(List<MMDevice> captures)
        {
            try
            {
                MMDevice micDev = captures.FirstOrDefault(d => d.ID == SelectedMicId)
                    ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("Chat Mic", StringComparison.OrdinalIgnoreCase) >= 0 || d.FriendlyName.IndexOf("MicrophoneFX", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("PRO X", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0 && !IsBroadcastMixCaptureDevice(d.FriendlyName))
                    ?? captures.FirstOrDefault(d => d.FriendlyName.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0);
                if (micDev != null)
                {
                    SelectedMicId = micDev.ID;
                    _monoXlrLeftStreak = 0;
                    _monoXlrRightStreak = 0;
                    _micCapture = new WasapiCapture(micDev, true, 20);
                    _micCapture.DataAvailable += OnMicData;
                    _micCapture.RecordingStopped += delegate(object s, StoppedEventArgs args) { if (!_tearingDown) _micNeedsRecovery = true; };
                    _micCapture.StartRecording();
                    return micDev;
                }
            }
            catch (Exception ex) { LastActionMsg = "Mic capture init warning: " + ex.Message; }
            return null;
        }

        private MMDevice StartLoopbackLocked(List<MMDevice> renders)
        {
            DiscordProcessIsolated = false; CapturedDiscordPid = 0;
            if (string.Equals(CaptureMode, "discord", StringComparison.OrdinalIgnoreCase))
            {
                uint rootPid = ProcessTreeHelper.FindDiscordRootPid();
                if (rootPid > 0)
                {
                    var plc = new ProcessLoopbackCapture(rootPid, OnProcessLoopbackAudio, OnProcessLoopbackSilence);
                    if (plc.Start())
                    {
                        _discordProcessCapture = plc; DiscordProcessIsolated = true; CapturedDiscordPid = rootPid;
                        LastActionMsg = "DISCORD-ONLY capture active (PID " + rootPid + ") — CS2 & music blocked!";
                        return null;
                    }
                    plc.Dispose();
                }
            }
            try
            {
                MMDevice lbDev = renders.FirstOrDefault(d => d.ID == SelectedLoopbackId);
                if (lbDev != null)
                {
                    _loopbackCapture = new WasapiLoopbackCapture(lbDev);
                    _loopbackCapture.DataAvailable += OnLoopbackData;
                    _loopbackCapture.StartRecording();
                    if (string.Equals(CaptureMode, "speakers", StringComparison.OrdinalIgnoreCase))
                        LastActionMsg = "Capturing ALL System Audio (" + lbDev.FriendlyName + ")";
                    return lbDev;
                }
            }
            catch (Exception ex) { LastActionMsg = "Loopback init warning: " + ex.Message; }
            return null;
        }

        private void TearDownLoopbackLocked()
        {
            try { if (_discordProcessCapture != null) { _discordProcessCapture.Dispose(); _discordProcessCapture = null; } } catch { }
            try
            {
                if (_loopbackCapture != null)
                {
                    _loopbackCapture.DataAvailable -= OnLoopbackData;
                    _loopbackCapture.StopRecording();
                    _loopbackCapture.Dispose();
                    _loopbackCapture = null;
                }
            }
            catch { }
            DiscordProcessIsolated = false; CapturedDiscordPid = 0;
        }

        private void TearDownDevicesLocked()
        {
            _tearingDown = true;
            TearDownLoopbackLocked();
            TearDownMicLocked();

            WasapiOut discOut, monOut;
            lock (_playLock)
            {
                discOut = _discordOut; _discordOut = null; _discordMixer = null;
                monOut = _monitorOut; _monitorOut = null; _monitorMixer = null;
            }
            try { if (discOut != null) { discOut.Stop(); discOut.Dispose(); } } catch { }
            try { if (monOut != null) { monOut.Stop(); monOut.Dispose(); } } catch { }
            _tearingDown = false;
        }

        private void OnProcessLoopbackAudio(float[] stereo48k, int countFloats)
        {
            if (countFloats <= 0) return;
            float peak = 0f;
            for (int i = 0; i + 1 < countFloats; i += 8)
            {
                float aL = Math.Abs(stereo48k[i]);
                float aR = Math.Abs(stereo48k[i + 1]);
                float a = aL > aR ? aL : aR;
                if (a > peak) peak = a;
            }
            if (peak > 0.005f) _processLoopbackEverHeardAudio = true;
            LoopbackLevel = peak;
            if ((IsPlaying() && !IsPreviewing) || IsIgnoringLoopback()) { _loopbackRing.WriteSilenceFrames(countFloats / 2); return; }
            _loopbackRing.Write(stereo48k, countFloats);
        }

        private void OnProcessLoopbackSilence(int frames) { LoopbackLevel *= 0.65f; _loopbackRing.WriteSilenceFrames(frames); }

        private void OnLoopbackData(object sender, WaveInEventArgs e)
        {
            var cap = _loopbackCapture;
            if (e.BytesRecorded <= 0 || cap == null) return;
            float[] stereo = TalkboyDsp.ConvertToStereo48k(e.Buffer, e.BytesRecorded, cap.WaveFormat);
            if (stereo.Length == 0) return;
            float peak = 0f;
            for (int i = 0; i + 1 < stereo.Length; i += 8)
            {
                float aL = Math.Abs(stereo[i]);
                float aR = Math.Abs(stereo[i + 1]);
                float a = aL > aR ? aL : aR;
                if (a > peak) peak = a;
            }
            LoopbackLevel = peak;
            if (IsPlaying() || IsIgnoringLoopback()) { _loopbackRing.WriteSilenceFrames(stereo.Length / 2); return; }
            _loopbackRing.Write(stereo, stereo.Length);
        }

        private void OnMicData(object sender, WaveInEventArgs e)
        {
            var cap = _micCapture;
            if (e.BytesRecorded <= 0 || cap == null) return;
            float[] stereo = TalkboyDsp.ConvertToStereo48k(e.Buffer, e.BytesRecorded, cap.WaveFormat);
            if (stereo.Length == 0) return;
            float peakL = 0f, peakR = 0f;
            for (int i = 0; i + 1 < stereo.Length; i += 8)
            {
                float aL = Math.Abs(stereo[i]);
                float aR = Math.Abs(stereo[i + 1]);
                if (aL > peakL) peakL = aL;
                if (aR > peakR) peakR = aR;
            }

            // Auto-center single-jack XLR microphones on 2-channel USB mixers/interfaces (Focusrite Input 1 or Input 2,
            // Behringer, Yamaha AG, MOTU, PreSonus) where one side carries voice and the unused jack is dead 0.0!
            if (peakL > 0.018f && peakR < 0.00025f) { _monoXlrLeftStreak = Math.Min(50, _monoXlrLeftStreak + 1); _monoXlrRightStreak = 0; }
            else if (peakR > 0.018f && peakL < 0.00025f) { _monoXlrRightStreak = Math.Min(50, _monoXlrRightStreak + 1); _monoXlrLeftStreak = 0; }
            else if (peakL > 0.004f && peakR > 0.004f) { _monoXlrLeftStreak = 0; _monoXlrRightStreak = 0; }

            if (_monoXlrLeftStreak >= 8)
            {
                for (int i = 0; i + 1 < stereo.Length; i += 2) stereo[i + 1] = stereo[i];
                peakR = peakL;
            }
            else if (_monoXlrRightStreak >= 8)
            {
                for (int i = 0; i + 1 < stereo.Length; i += 2) stereo[i] = stereo[i + 1];
                peakL = peakR;
            }

            float peak = peakL > peakR ? peakL : peakR;
            MicLevel = Math.Min(1f, peak * MicGain);

            _micProvider.Enabled = MicPassthrough && !_isRecordingSelf;
            _micProvider.Gain = MicGain;
            _micProvider.PushStereo48k(stereo, stereo.Length);

            // Feed clean physical headset mic into 26s rolling self-voice buffer so Auto-Clipper, Live Replay,
            // Word Vault, Squad Voiceprints ("You"), and hotkeys work on YOUR voice too (never during active blasts!)
            bool blockMicRing = IsPlaying() || BeepHolding || IsIgnoringLoopback() || _isRecordingSelf ||
                                string.Equals(VoiceSourceMode, "discord", StringComparison.OrdinalIgnoreCase);
            if (blockMicRing)
            {
                _micRing.WriteSilenceFrames(stereo.Length / 2);
            }
            else
            {
                float g = MicGain;
                if (Math.Abs(g - 1.0f) < 0.02f)
                {
                    _micRing.Write(stereo, stereo.Length);
                }
                else
                {
                    float[] scaled = new float[stereo.Length];
                    for (int i = 0; i < stereo.Length; i++)
                    {
                        float v = stereo[i] * g;
                        scaled[i] = v > 0.98f ? 0.98f : (v < -0.98f ? -0.98f : v);
                    }
                    _micRing.Write(scaled, scaled.Length);
                }
            }

            if (_isRecordingSelf)
            {
                lock (_recLock)
                {
                    if (_selfRecBuffer.Count < 48000 * 2 * 30)
                        for (int i = 0; i < stereo.Length; i++)
                        {
                            float v = stereo[i] * MicGain;
                            _selfRecBuffer.Add(v > 0.98f ? 0.98f : (v < -0.98f ? -0.98f : v));
                        }
                }
            }
        }

        public bool IsPlaying()
        {
            lock (_playLock) { return (_activeDiscordClip != null && !_activeDiscordClip.IsStopped) || (_activeMonitorClip != null && !_activeMonitorClip.IsStopped); }
        }

        public float GetPlaybackProgress()
        {
            lock (_playLock)
            {
                if (_activeMonitorClip != null && !_activeMonitorClip.IsStopped) return _activeMonitorClip.Progress;
                if (_activeDiscordClip != null && !_activeDiscordClip.IsStopped) return _activeDiscordClip.Progress;
                return 0f;
            }
        }

        private string GetFreshLiveCaption()
        {
            long ticks = Interlocked.Read(ref _liveCaptionUtcTicks);
            if (ticks == 0 || (DateTime.UtcNow.Ticks - ticks) > TimeSpan.FromSeconds(12).Ticks) return "";
            return LiveCaption ?? "";
        }

        public Dictionary<string, object> GetPhrasesSnapshot()
        {
            Interlocked.Exchange(ref _lastUiForegroundPollTicks, DateTime.UtcNow.Ticks);
            List<Dictionary<string, object>> timeline;
            var list = GetMergedPhrases(out timeline);
            string liveTxt = GetFreshLiveCaption();
            string liveOrig = LiveCaptionOrigin ?? "discord";
            long liveSf = Interlocked.Read(ref _liveCaptionStartFrame);
            long liveEf = Interlocked.Read(ref _liveCaptionEndFrame);

            if (list != null)
            {
                lock (_txLock)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var item = list[i];
                        string id = Convert.ToString(item["id"]);
                        string itemOrig = item.ContainsKey("origin") ? Convert.ToString(item["origin"]) : "discord";
                        if (_transcriptCache.ContainsKey(id))
                        {
                            item["text"] = _transcriptCache[id];
                        }
                        else if (i == 0 && !string.IsNullOrEmpty(liveTxt) && itemOrig == liveOrig && Math.Abs(Convert.ToInt64(item["startFrame"]) - liveSf) <= 24000)
                        {
                            item["text"] = liveTxt;
                            item["live"] = LiveSpeaking;
                        }

                        string spkId = string.Equals(itemOrig, "mic", StringComparison.OrdinalIgnoreCase)
                            ? "spk_self"
                            : (_phraseSpeakerCache.ContainsKey(id) ? _phraseSpeakerCache[id] : "");
                        if (!string.IsNullOrEmpty(spkId) && Speakers != null)
                        {
                            item["speakerId"] = spkId;
                            item["speakerLabel"] = Speakers.GetSpeakerLabel(spkId);
                            item["speakerColor"] = Speakers.GetSpeakerColor(spkId);
                        }
                    }
                }
            }
            var snap = new Dictionary<string, object>();
            snap["phrases"] = list;
            snap["timeline"] = timeline;
            snap["voiceSourceMode"] = VoiceSourceMode ?? "both";
            snap["liveCaption"] = liveTxt;
            snap["liveCaptionOrigin"] = liveOrig;
            snap["liveCaptionSpeakerId"] = LiveCaptionSpeakerId ?? "";
            snap["liveCaptionSpeaker"] = LiveCaptionSpeaker ?? "";
            snap["liveCaptionSpeakerColor"] = LiveCaptionSpeakerColor;
            snap["liveSpeaking"] = LiveSpeaking;
            snap["liveCaptionMs"] = LiveCaptionMs;
            snap["liveStartFrame"] = liveSf;
            snap["liveEndFrame"] = liveEf;
            return snap;
        }

        public void GrabPhraseByFrames(long startFrame, long endFrame, string mode, string fxOverride, float? speedOverride, string origin = "discord")
        {
            StopPlayback();
            bool isMic = string.Equals(origin, "mic", StringComparison.OrdinalIgnoreCase);
            float[] grabbed = GetRingForOrigin(origin).ReadFrameRange(startFrame, endFrame);
            if (grabbed.Length < 4800) { LastActionMsg = "That phrase aged out of the 25s buffer — pick a newer one!"; return; }
            LoadTape(grabbed, string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.##}s @ {2})", isMic ? "YOUR PHRASE" : "DISCORD PHRASE", (grabbed.Length / 2.0) / 48000.0, DateTime.Now.ToString("HH:mm:ss")), isMic);
            string m = (mode ?? "preview").ToLowerInvariant();
            string fx = !string.IsNullOrEmpty(fxOverride) ? fxOverride : LastFx;
            float spd = speedOverride.HasValue ? speedOverride.Value : LastSpeed;
            if (m == "blast") PlayTape(fx, spd, 0f, 1f, false, false);
            else if (m == "preview") PlayTape(fx, spd, 0f, 1f, false, true);
            else LastActionMsg = "Loaded phrase — drag waveform to fine-trim!";
        }

        public void GrabRecentPhraseByIndex(int indexFromNewest, bool autoBlast, string fxOverride, float? speedOverride)
        {
            List<Dictionary<string, object>> unusedTl;
            var list = GetMergedPhrases(out unusedTl);
            if (list == null || list.Count <= indexFromNewest) { GrabFromLoopback(4.0, autoBlast, fxOverride, speedOverride); return; }
            var item = list[indexFromNewest];
            string orig = item.ContainsKey("origin") ? Convert.ToString(item["origin"]) : "discord";
            GrabPhraseByFrames(Convert.ToInt64(item["startFrame"]), Convert.ToInt64(item["endFrame"]), autoBlast ? "blast" : "preview", fxOverride, speedOverride, orig);
        }

        public void GrabFromLoopback(double seconds, bool autoPlay, string fxOverride, float? speedOverride)
        {
            StopPlayback();
            int wantFloats = (int)(Math.Max(1.0, Math.Min(25.0, seconds)) * 48000 * 2);
            string vm = (VoiceSourceMode ?? "both").ToLowerInvariant();
            bool fromMic = false;
            float[] grabbed;

            if (vm == "me")
            {
                fromMic = true;
                grabbed = _micRing.ReadLast(wantFloats);
            }
            else
            {
                grabbed = _loopbackRing.ReadLast(wantFloats);
                if (AutoTrimSilence) grabbed = TalkboyDsp.AutoTrimSilence(grabbed, 0.012f);
                if (vm == "both" && grabbed.Length < 4800)
                {
                    float[] micTry = _micRing.ReadLast(wantFloats);
                    if (AutoTrimSilence) micTry = TalkboyDsp.AutoTrimSilence(micTry, 0.016f);
                    if (micTry.Length >= 4800) { grabbed = micTry; fromMic = true; }
                }
            }

            if (fromMic && vm == "me" && AutoTrimSilence) grabbed = TalkboyDsp.AutoTrimSilence(grabbed, 0.016f);
            if (grabbed.Length < 4800) { LastActionMsg = "Nothing heard yet on Discord or your mic — say something first!"; return; }
            LoadTape(grabbed, string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.#}s @ {2})", fromMic ? "YOUR MIC CLIP" : "DISCORD CLIP", (grabbed.Length / 2.0) / 48000.0, DateTime.Now.ToString("HH:mm:ss")), fromMic);
            LastActionMsg = string.Format(CultureInfo.InvariantCulture, "Clipped last {0:0.#}s of {1} audio!", _tapeDurationSec, fromMic ? "your mic" : "Discord");
            if (autoPlay)
            {
                string fx = !string.IsNullOrEmpty(fxOverride) ? fxOverride : LastFx;
                PlayTape(fx, speedOverride.HasValue ? speedOverride.Value : DefaultSpeedForFx(fx), 0f, 1f, false, false);
            }
        }

        public void StartSelfRecord() { StopPlayback(); lock (_recLock) { _selfRecBuffer.Clear(); } _isRecordingSelf = true; LastActionMsg = "Recording YOUR mic..."; }

        public void StopSelfRecord(bool autoPlay)
        {
            if (!_isRecordingSelf) return;
            _isRecordingSelf = false;
            float[] captured; lock (_recLock) { captured = _selfRecBuffer.ToArray(); _selfRecBuffer.Clear(); }
            if (captured.Length < 4800) { LastActionMsg = "Recording too short!"; return; }
            if (AutoTrimSilence) captured = TalkboyDsp.AutoTrimSilence(captured, 0.012f);
            LoadTape(captured, string.Format(CultureInfo.InvariantCulture, "MIC TAPE ({0:0.#}s @ {1})", (captured.Length / 2.0) / 48000.0, DateTime.Now.ToString("HH:mm:ss")), false);
            LastActionMsg = string.Format(CultureInfo.InvariantCulture, "Recorded {0:0.#}s to tape!", _tapeDurationSec);
            if (autoPlay) PlayTape(LastFx, LastSpeed, 0f, 1f, false, false);
        }

        public void ToggleSelfRecord() { if (_isRecordingSelf) StopSelfRecord(false); else StartSelfRecord(); }

        public void LoadTape(float[] stereo48k, string label, bool isPreProcessed)
        {
            lock (_tapeLock)
            {
                _tapeSamples = stereo48k;
                _tapeLabel = label;
                _tapeIsPreProcessed = isPreProcessed;
                _tapeDurationSec = (stereo48k.Length / 2.0) / 48000.0;
                _tapePeaks = TalkboyDsp.ComputeWaveformPeaks(stereo48k, 120);
                LastTrimStart = 0f; LastTrimEnd = 1f;
            }
        }

        public static float DefaultSpeedForFx(string fx)
        {
            string m = (fx ?? "normal").ToLowerInvariant();
            if (m == "talkboy") return 0.72f;
            if (m == "demon") return 0.58f;
            if (m == "chipmunk") return 1.48f;
            return 1.0f;
        }

        public void PlayTape(string fx, float speed, float trimStart, float trimEnd, bool loop, bool monitorOnly)
        {
            float[] raw; string lbl; bool preProcessed;
            lock (_tapeLock) { raw = _tapeSamples; lbl = _tapeLabel; preProcessed = _tapeIsPreProcessed; }
            if (raw == null || raw.Length < 4) { LastActionMsg = "Tape is empty!"; return; }

            LastFx = fx ?? "normal"; LastSpeed = speed; LastTrimStart = trimStart; LastTrimEnd = trimEnd; LastLoop = loop;
            float[] processed = (preProcessed && LastFx == "normal" && Math.Abs(LastSpeed - 1f) < 0.01f && trimStart < 0.01f && trimEnd > 0.99f)
                ? raw
                : TalkboyDsp.Process(raw, trimStart, trimEnd, LastFx, LastSpeed, VoiceFocus && !preProcessed, VoiceBand);
            if (processed.Length < 4) return;
            PlayRawProcessed(processed, loop, monitorOnly, string.Format("{0}: [{1}] ({2} {3:0.00}x)", monitorOnly ? "EARS PREVIEW" : "BLASTING LIVE", lbl, LastFx.ToUpperInvariant(), LastSpeed));
        }

        public void LoadOrPlaySoundFile(string fileName, bool playNow, string fx, float speed, bool loop, bool monitorOnly)
        {
            string safe = Path.GetFileName(fileName ?? "");
            string full = Path.Combine(SoundsDir, safe);
            if (!File.Exists(full)) { LastActionMsg = "Sound file not found: " + safe; return; }
            try
            {
                float[] samples = DecodeAudioFileToStereo48k(full);
                if (samples.Length < 4) { LastActionMsg = "Could not decode audio: " + safe; return; }
                LoadTape(samples, safe, true);
                if (playNow)
                {
                    float[] processed = TalkboyDsp.Process(samples, 0f, 1f, fx, speed, false, "all");
                    if (processed.Length >= 4)
                    {
                        LastFx = fx; LastSpeed = speed; LastTrimStart = 0f; LastTrimEnd = 1f; LastLoop = loop;
                        PlayRawProcessed(processed, loop, monitorOnly, (monitorOnly ? "PREVIEW: " : "BLASTING: ") + safe);
                    }
                }
                else LastActionMsg = "Loaded onto deck: " + safe;
            }
            catch (Exception ex) { LastActionMsg = "Error loading " + safe + ": " + ex.Message; }
        }

        public string SaveCurrentTape(string customName)
        {
            float[] raw; bool isPre;
            lock (_tapeLock) { raw = _tapeSamples; isPre = _tapeIsPreProcessed; }
            if (raw == null || raw.Length < 4) return null;

            bool trimmed = (LastTrimStart > 0.005f || LastTrimEnd < 0.995f);
            float[] processed = (isPre && !trimmed)
                ? raw
                : TalkboyDsp.Process(raw, LastTrimStart, LastTrimEnd, isPre ? "normal" : LastFx, isPre ? 1.0f : LastSpeed, VoiceFocus && !isPre, VoiceBand);

            string clean = new string((customName ?? "clip").Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ').ToArray()).Trim();
            if (string.IsNullOrEmpty(clean)) clean = "clip_" + DateTime.Now.ToString("HHmmss");
            if (!clean.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) clean += ".wav";

            string full = Path.Combine(SoundsDir, clean);
            TalkboyDsp.WritePcm16Wav(full, processed);
            LastActionMsg = "Saved to Soundboard: " + clean;
            return clean;
        }

        public float[] DecodeAudioFileToStereo48k(string path)
        {
            byte[] hdr = new byte[4];
            using (var fs = File.OpenRead(path)) { fs.Read(hdr, 0, 4); }
            bool isWav = (hdr[0] == (byte)'R' && hdr[1] == (byte)'I' && hdr[2] == (byte)'F' && hdr[3] == (byte)'F');

            if (isWav)
            {
                using (var reader = new WaveFileReader(path))
                {
                    return ReadSampleProviderTo48k(reader.ToSampleProvider());
                }
            }
            using (var reader = new MediaFoundationReader(path))
            {
                return ReadSampleProviderTo48k(reader.ToSampleProvider());
            }
        }

        private static float[] ReadSampleProviderTo48k(ISampleProvider sp)
        {
            if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
            else if (sp.WaveFormat.Channels > 2) sp = new MultiChannelToStereoProvider(sp);
            if (sp.WaveFormat.SampleRate != 48000) sp = new WdlResamplingSampleProvider(sp, 48000);
            var list = new List<float>();
            float[] buf = new float[16384];
            int read, maxFloats = 48000 * 2 * 120;
            while ((read = sp.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i < read; i++) list.Add(buf[i]);
                if (list.Count >= maxFloats) break;
            }
            return list.ToArray();
        }

        private void PlayRawProcessed(float[] stereo48k, bool loop, bool monitorOnly, string msg)
        {
            StopPlayback();
            MixingSampleProvider discMix = null, monMix = null;
            ClipPlaybackProvider discClip = null, monClip = null;

            lock (_playLock)
            {
                IsPreviewing = monitorOnly;
                _micProvider.Ducked = BeepHolding || ((!monitorOnly) && DuckMicWhilePlaying);
                if (!monitorOnly && _discordMixer != null)
                {
                    discClip = new ClipPlaybackProvider(stereo48k, DiscordVolume, loop);
                    discClip.Finished += OnClipFinishedAsync;
                    _activeDiscordClip = discClip;
                    discMix = _discordMixer;
                }
                if (_monitorMixer != null)
                {
                    float monVol = monitorOnly ? Math.Max(0.45f, MonitorVolume) : MonitorVolume;
                    monClip = new ClipPlaybackProvider(stereo48k, monVol, loop);
                    monClip.Finished += OnClipFinishedAsync;
                    _activeMonitorClip = monClip;
                    monMix = _monitorMixer;
                }
            }

            // Call AddMixerInput OUTSIDE _playLock to guarantee zero ABBA lock inversion with NAudio's mixer lock!
            try { if (discMix != null && discClip != null) discMix.AddMixerInput(discClip); } catch { }
            try { if (monMix != null && monClip != null) monMix.AddMixerInput(monClip); } catch { }
            LastActionMsg = msg;
        }

        // Dispatches off the real-time WASAPI audio thread so _playLock is never acquired inside ISampleProvider.Read()
        private void OnClipFinishedAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate { OnClipFinished(); });
        }

        private void OnClipFinished()
        {
            if (!IsPlaying())
            {
                bool wasPreview = IsPreviewing; IsPreviewing = false;
                _micProvider.Ducked = BeepHolding;
                if (!wasPreview) SetIgnoreLoopbackMs(300);
            }
        }

        public void StopPlayback()
        {
            ClipPlaybackProvider oldDisc = null, oldMon = null;
            MixingSampleProvider discMix = null, monMix = null;
            bool wasPreview;

            lock (_playLock)
            {
                wasPreview = IsPreviewing; IsPreviewing = false;
                oldDisc = _activeDiscordClip; _activeDiscordClip = null; discMix = _discordMixer;
                oldMon = _activeMonitorClip; _activeMonitorClip = null; monMix = _monitorMixer;
                if (oldDisc != null) oldDisc.Stop();
                if (oldMon != null) oldMon.Stop();
                _discordBeep.Active = false; _monitorBeep.Active = false; BeepHolding = false;
                _discordOverlay.Clear(); _monitorOverlay.Clear();
                _micProvider.Ducked = false;
            }

            // RemoveMixerInput outside _playLock — zero ABBA deadlock risk!
            try { if (oldDisc != null && discMix != null) discMix.RemoveMixerInput(oldDisc); } catch { }
            try { if (oldMon != null && monMix != null) monMix.RemoveMixerInput(oldMon); } catch { }
            if (!wasPreview && (oldDisc != null || oldMon != null)) SetIgnoreLoopbackMs(300);
        }

        public List<Dictionary<string, object>> GetSoundList()
        {
            var list = new List<Dictionary<string, object>>();
            if (!Directory.Exists(SoundsDir)) return list;
            var files = Directory.GetFiles(SoundsDir)
                .Where(f => { string e = Path.GetExtension(f).ToLowerInvariant(); return e == ".mp3" || e == ".wav" || e == ".m4a" || e == ".wma" || e == ".ogg"; })
                .OrderByDescending(f => File.GetLastWriteTime(f));
            foreach (var f in files)
            {
                var fi = new FileInfo(f); if (fi.Length < 512) continue;
                var d = new Dictionary<string, object>();
                d["file"] = fi.Name; d["label"] = Path.GetFileNameWithoutExtension(fi.Name).Replace("-", " ").Replace("_", " ");
                d["kb"] = Math.Round(fi.Length / 1024.0, 1);
                list.Add(d);
            }
            return list;
        }

        public Dictionary<string, object> GetStatusSnapshot()
        {
            var s = new Dictionary<string, object>();
            bool gameLive;
            string gameDetSrc;
            GameLoreProfile activeGame = LiveGameLoreEngine.GetActiveGame(GameLoreOverride, out gameLive, out gameDetSrc);

            s["hasVBCable"] = HasVBCable;
            if (Updater != null)
            {
                s["appVersion"] = Updater.CurrentVersion;
                s["latestVersion"] = Updater.LatestVersion;
                s["updateAvailable"] = Updater.UpdateAvailable;
                s["updateState"] = Updater.State ?? "idle";
                s["updateTitle"] = Updater.ReleaseTitle ?? "";
                s["updateNotes"] = Updater.ReleaseNotes ?? "";
                s["updateUrl"] = Updater.ReleaseHtmlUrl ?? "";
                s["updateMsg"] = Updater.StatusMessage ?? "";
            }
            s["neuralTtsAvailable"] = NeuralTtsAvailable;
            s["captureMode"] = CaptureMode;
            s["voiceSourceMode"] = VoiceSourceMode ?? "both";
            s["autoEchoGold"] = AutoEchoGold;
            s["autoEchoMode"] = AutoEchoMode ?? "smart";
            s["gameLoreOverride"] = GameLoreOverride ?? "auto";
            s["activeGameId"] = activeGame.Id;
            s["activeGameTitle"] = activeGame.Title;
            s["activeGameBadge"] = activeGame.ShortBadge;
            s["activeGameLive"] = gameLive;
            s["autoCs2Chat"] = AutoCs2Chat;
            s["cs2ChatChannel"] = Cs2ChatChannel ?? "all";
            s["cs2ChatStyle"] = Cs2ChatStyle ?? "discord";
            s["cs2ChatIncludeSelf"] = Cs2ChatIncludeSelf;
            s["cs2ChatFilter"] = Cs2ChatFilter;
            s["cs2ChatCooldownSec"] = Cs2ChatCooldownSec;
            s["cs2ChatTiming"] = Cs2ChatTiming ?? "instant";
            s["cs2GsiTrolls"] = Cs2GsiTrolls;
            s["cs2GsiChat"] = Cs2GsiChat;
            if (Cs2Chat != null)
            {
                s["cs2ChatSentCount"] = Cs2Chat.SentCount;
                s["cs2ChatFilteredCount"] = Cs2Chat.FilteredCount;
                s["cs2ChatLastLine"] = Cs2Chat.LastFormattedLine ?? "";
            }
            if (Cs2Gsi != null) s["cs2Gsi"] = Cs2Gsi.GetSnapshot();
            s["vaultAutoArchive"] = VaultAutoArchive;
            if (Vault != null) s["vault"] = Vault.GetStatsSnapshot(Speakers);
            s["discordIsolated"] = DiscordProcessIsolated;
            s["discordPid"] = CapturedDiscordPid;
            s["voiceFocus"] = VoiceFocus;
            s["voiceBand"] = VoiceBand;
            s["pauseGapMs"] = PauseGapMs;
            s["liveMicFx"] = LiveMicFx;
            s["autoPunctuate"] = AutoPunctuateMode;
            s["stealthGaslight"] = StealthGaslightMode;
            s["ambienceMode"] = AmbienceMode;
            s["ambienceVol"] = Math.Round(AmbienceVolume, 2);
            s["labPitch"] = Math.Round(_micProvider.LabPitch, 1);
            s["labCrunch"] = Math.Round(_micProvider.LabCrunch, 2);
            s["labRadio"] = Math.Round(_micProvider.LabRadio, 2);
            s["labEcho"] = Math.Round(_micProvider.LabEcho, 2);
            s["labRobot"] = Math.Round(_micProvider.LabRobot, 2);
            s["labBass"] = Math.Round(_micProvider.LabBass, 2);
            s["labLag"] = Math.Round(_micProvider.LabLag, 2);
            s["autoClipEnabled"] = AutoClipEnabled;
            lock (_autoClipLock) { s["autoClipCount"] = _autoClips.Count; }
            s["reactiveEnabled"] = Triggers != null && Triggers.MasterEnabled;
            s["liveCaption"] = GetFreshLiveCaption();
            s["liveCaptionOrigin"] = LiveCaptionOrigin ?? "discord";
            s["liveCaptionSpeakerId"] = LiveCaptionSpeakerId ?? "";
            s["liveCaptionSpeaker"] = LiveCaptionSpeaker ?? "";
            s["liveCaptionSpeakerColor"] = LiveCaptionSpeakerColor;
            s["liveSpeaking"] = LiveSpeaking;
            s["liveCaptionMs"] = LiveCaptionMs;
            s["hearMyself"] = HearMyself;
            s["beepHolding"] = BeepHolding;
            s["isPlaying"] = IsPlaying();
            s["isPreviewing"] = IsPreviewing;
            s["isRecordingSelf"] = _isRecordingSelf;
            s["progress"] = Math.Round(GetPlaybackProgress(), 3);
            s["loopbackLevel"] = Math.Round(LoopbackLevel, 3);
            s["micLevel"] = Math.Round(MicLevel, 3);
            s["micPassthrough"] = MicPassthrough;
            s["duckMic"] = DuckMicWhilePlaying;
            s["autoTrim"] = AutoTrimSilence;
            s["micGain"] = Math.Round(MicGain, 2);
            s["discordVol"] = Math.Round(DiscordVolume, 2);
            s["monitorVol"] = Math.Round(MonitorVolume, 2);
            s["fx"] = LastFx;
            s["speed"] = Math.Round(LastSpeed, 2);
            s["trimStart"] = Math.Round(LastTrimStart, 3);
            s["trimEnd"] = Math.Round(LastTrimEnd, 3);
            s["loop"] = LastLoop;
            s["msg"] = LastActionMsg;
            lock (_tapeLock) { s["tapeLabel"] = _tapeLabel; s["tapeDuration"] = Math.Round(_tapeDurationSec, 2); s["peaks"] = _tapePeaks; }
            s["selectedLoopbackId"] = SelectedLoopbackId;
            s["selectedMicId"] = SelectedMicId;
            s["selectedDiscordOutId"] = SelectedDiscordOutId;
            s["selectedMonitorOutId"] = SelectedMonitorOutId;
            return s;
        }

        public void Dispose()
        {
            _tearingDown = true;
            try
            {
                if (_sttTimer != null)
                {
                    using (var done = new ManualResetEvent(false))
                    {
                        _sttTimer.Dispose(done);
                        done.WaitOne(1500);
                    }
                    _sttTimer = null;
                }
            }
            catch { }
            try
            {
                if (_watchdogTimer != null)
                {
                    using (var done = new ManualResetEvent(false))
                    {
                        _watchdogTimer.Dispose(done);
                        done.WaitOne(1500);
                    }
                    _watchdogTimer = null;
                }
            }
            catch { }
            StopPlayback();
            if (Updater != null) { try { Updater.Dispose(); } catch { } }
            if (Cs2Chat != null) { try { Cs2Chat.Dispose(); } catch { } }
            lock (_deviceLock) { TearDownDevicesLocked(); }
            try { MediaFoundationApi.Shutdown(); } catch { }
        }
    }
}
