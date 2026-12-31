using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DiscordTalkboy
{
    public class Cs2GsiEventArgs
    {
        public string EventKind;
        public string Description;
        public string StingId;
        public string SuggestedTeamChat;
        public string SuggestedAllChat;
    }

    // 100% VAC-safe official Valve Counter-Strike 2 Game State Integration (GSI) bridge.
    // Writes `<CS2>\game\csgo\cfg\gamestate_integration_talkboy.cfg` pointing strictly to localhost
    // with a persistent random auth token, tracks live match state & stats, and triggers smart
    // CS2 troll stings + safe post-death / freezetime quote leak windows.
    public class Cs2GsiBridge
    {
        private readonly object _lock = new object();
        private readonly string _tokenPath;
        private readonly string _token;
        private readonly Random _rng = new Random();
        private readonly Dictionary<string, DateTime> _eventCooldowns = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private bool _initialized = false;
        private string _prevBomb = "";
        private string _prevRoundPhase = "";
        private int _prevFlashed = 0;
        private int _prevHealth = 100;
        private int _prevDeaths = -1;
        private int _prevRoundKills = 0;
        private DateTime _lastDeathFireUtc = DateTime.MinValue;
        private DateTime _lastMultiKillFireUtc = DateTime.MinValue;
        private bool _wasSafeWindow = true;
        private bool _cfgInstalled = false;
        private readonly List<string> _spectatedTeammates = new List<string>();

        public Action<Cs2GsiEventArgs> OnMatchEvent;
        public Action OnSafeChatWindow;

        public string MapRaw = "";
        public string MapPretty = "";
        public string MapPhase = "";
        public string RoundPhase = "";
        public string BombState = "";
        public int CtScore = 0;
        public int TScore = 0;
        public int RoundNumber = 0;

        public string PlayerName = "";
        public string Team = "";
        public bool IsSelf = true;
        public bool IsAlive = false;
        public int Health = 0;
        public int Flashed = 0;
        public int Kills = 0;
        public int Deaths = 0;
        public int Assists = 0;
        public int Mvps = 0;
        public int RoundKills = 0;
        public int RoundKillHs = 0;
        public string LastEventDesc = "";
        public string LastEventTime = "";
        public int PacketCount = 0;
        public DateTime LastPacketUtc = DateTime.MinValue;

        public Cs2GsiBridge(string tokenPath)
        {
            _tokenPath = tokenPath;
            _token = LoadOrCreateToken(tokenPath);
        }

        private static string LoadOrCreateToken(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    string existing = File.ReadAllText(path, Encoding.UTF8).Trim();
                    if (existing.Length >= 24) return existing;
                }
            }
            catch { }

            byte[] buf = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(buf);
            var sb = new StringBuilder(32);
            for (int i = 0; i < buf.Length; i++) sb.Append(buf[i].ToString("x2"));
            string tok = sb.ToString();

            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, tok, new UTF8Encoding(false));
            }
            catch { }
            return tok;
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= (a[i] ^ b[i]);
            return diff == 0;
        }

        public bool EnsureGsiConfigInstalled(string cs2CfgDir)
        {
            if (string.IsNullOrEmpty(cs2CfgDir) || !Directory.Exists(cs2CfgDir)) return false;
            lock (_lock)
            {
                try
                {
                    string cfgPath = Path.Combine(cs2CfgDir, "gamestate_integration_talkboy.cfg");
                    string body =
                        "\"Discord Talkboy CS2 Troll Bridge\"\r\n" +
                        "{\r\n" +
                        " \"uri\" \"http://127.0.0.1:42069/api/cs2/gsi\"\r\n" +
                        " \"timeout\" \"5.0\"\r\n" +
                        " \"buffer\" \"0.1\"\r\n" +
                        " \"throttle\" \"0.25\"\r\n" +
                        " \"heartbeat\" \"15.0\"\r\n" +
                        " \"auth\"\r\n" +
                        " {\r\n" +
                        "  \"token\" \"" + _token + "\"\r\n" +
                        " }\r\n" +
                        " \"data\"\r\n" +
                        " {\r\n" +
                        "  \"provider\"            \"1\"\r\n" +
                        "  \"map\"                 \"1\"\r\n" +
                        "  \"round\"               \"1\"\r\n" +
                        "  \"player_id\"           \"1\"\r\n" +
                        "  \"player_state\"        \"1\"\r\n" +
                        "  \"player_match_stats\"  \"1\"\r\n" +
                        " }\r\n" +
                        "}\r\n";

                    if (!File.Exists(cfgPath) || File.ReadAllText(cfgPath, Encoding.UTF8) != body)
                    {
                        File.WriteAllText(cfgPath, body, new UTF8Encoding(false));
                    }
                    _cfgInstalled = true;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsLive()
        {
            lock (_lock)
            {
                return PacketCount > 0 && (DateTime.UtcNow - LastPacketUtc).TotalSeconds < 28.0;
            }
        }

        public bool IsSafeToAutoChat()
        {
            lock (_lock)
            {
                if (PacketCount == 0 || (DateTime.UtcNow - LastPacketUtc).TotalSeconds >= 28.0) return true;
                if (string.Equals(MapPhase, "warmup", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(MapPhase, "intermission", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(MapPhase, "gameover", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(RoundPhase, "freezetime", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(RoundPhase, "over", StringComparison.OrdinalIgnoreCase)) return true;
                if (!IsAlive) return true;
                return false;
            }
        }

        public string GetActiveMapPretty()
        {
            lock (_lock)
            {
                return IsLive() ? (MapPretty ?? "") : "";
            }
        }

        public bool ProcessPayload(string jsonBody, out int httpStatus, out string errorOut)
        {
            httpStatus = 200;
            errorOut = "";
            if (string.IsNullOrWhiteSpace(jsonBody))
            {
                httpStatus = 400;
                errorOut = "Empty GSI body";
                return false;
            }

            Dictionary<string, object> root;
            try { root = JsonHelper.Deserialize<Dictionary<string, object>>(jsonBody); }
            catch (Exception ex)
            {
                httpStatus = 400;
                errorOut = "Invalid JSON: " + ex.Message;
                return false;
            }
            if (root == null)
            {
                httpStatus = 400;
                errorOut = "Null GSI JSON";
                return false;
            }

            var auth = GetDict(root, "auth");
            string incomingToken = auth != null ? GetStr(auth, "token") : "";
            if (!FixedTimeEquals(incomingToken, _token))
            {
                httpStatus = 403;
                errorOut = "Invalid GSI auth token";
                return false;
            }

            var firedEvents = new List<Cs2GsiEventArgs>();
            bool triggerSafeWindow = false;

            lock (_lock)
            {
                LastPacketUtc = DateTime.UtcNow;
                PacketCount++;

                var provider = GetDict(root, "provider");
                string providerSteamId = provider != null ? GetStr(provider, "steamid") : "";

                var map = GetDict(root, "map");
                if (map != null)
                {
                    MapRaw = GetStr(map, "name");
                    MapPretty = PrettifyMapName(MapRaw);
                    MapPhase = GetStr(map, "phase");
                    RoundNumber = GetInt(map, "round", RoundNumber);
                    var ct = GetDict(map, "team_ct");
                    var tr = GetDict(map, "team_t");
                    if (ct != null) CtScore = GetInt(ct, "score", CtScore);
                    if (tr != null) TScore = GetInt(tr, "score", TScore);
                }

                string roundPhase = "";
                string bomb = "";
                string winTeam = "";
                var round = GetDict(root, "round");
                if (round != null)
                {
                    roundPhase = GetStr(round, "phase").ToLowerInvariant();
                    bomb = GetStr(round, "bomb").ToLowerInvariant();
                    winTeam = GetStr(round, "win_team").ToUpperInvariant();
                }

                var player = GetDict(root, "player");
                string playerSteamId = player != null ? GetStr(player, "steamid") : "";
                bool isSelf = string.IsNullOrEmpty(providerSteamId) || string.IsNullOrEmpty(playerSteamId) ||
                              string.Equals(providerSteamId, playerSteamId, StringComparison.OrdinalIgnoreCase);

                int health = Health;
                int flashed = Flashed;
                int roundKills = RoundKills;
                int roundKillHs = RoundKillHs;
                int kills = Kills;
                int deaths = Deaths;
                int assists = Assists;
                int mvps = Mvps;
                string team = Team;
                string name = PlayerName;

                if (player != null)
                {
                    name = GetStr(player, "name");
                    team = GetStr(player, "team").ToUpperInvariant();
                    if (!isSelf && !string.IsNullOrWhiteSpace(name))
                    {
                        string cleanNm = name.Trim();
                        if (cleanNm.Length >= 2 && cleanNm.Length <= 24 && !_spectatedTeammates.Any(x => string.Equals(x, cleanNm, StringComparison.OrdinalIgnoreCase)))
                        {
                            _spectatedTeammates.Insert(0, cleanNm);
                            while (_spectatedTeammates.Count > 8) _spectatedTeammates.RemoveAt(_spectatedTeammates.Count - 1);
                        }
                    }
                    var state = GetDict(player, "state");
                    if (state != null)
                    {
                        health = GetInt(state, "health", 0);
                        flashed = GetInt(state, "flashed", 0);
                        roundKills = GetInt(state, "round_kills", 0);
                        roundKillHs = GetInt(state, "round_killhs", 0);
                    }
                    var stats = GetDict(player, "match_stats");
                    if (stats != null && isSelf)
                    {
                        kills = GetInt(stats, "kills", kills);
                        deaths = GetInt(stats, "deaths", deaths);
                        assists = GetInt(stats, "assists", assists);
                        mvps = GetInt(stats, "mvps", mvps);
                    }
                }

                bool isLiveMatch = string.Equals(MapPhase, "live", StringComparison.OrdinalIgnoreCase);
                bool isAlive = health > 0;

                if (_initialized && isLiveMatch)
                {
                    // Bomb transitions
                    if (bomb != _prevBomb)
                    {
                        if (bomb == "planted" && CanFireLocked("bomb_planted", 20.0))
                        {
                            firedEvents.Add(RecordEventLocked("bomb_planted", "Bomb planted on " + (string.IsNullOrEmpty(MapPretty) ? "site" : MapPretty), "c4",
                                "bomb is down, time to fake defuse for 39 seconds", ""));
                        }
                        else if (bomb == "defused" && CanFireLocked("bomb_defused", 20.0))
                        {
                            firedEvents.Add(RecordEventLocked("bomb_defused", "Bomb defused!", "defuse",
                                "bomb has been defused, totally meant to do that", ""));
                        }
                        else if (bomb == "exploded" && CanFireLocked("bomb_exploded", 20.0))
                        {
                            firedEvents.Add(RecordEventLocked("bomb_exploded", "Bomb exploded!", "c4",
                                "save? nah we donate rifles", ""));
                        }
                    }

                    // Hard team/enemy flashbang on YOU
                    if (isSelf && isAlive && _prevFlashed < 150 && flashed >= 185 && CanFireLocked("flashed", 18.0))
                    {
                        string fMsg = PickLocked(
                            "MY EYES! nice flash bro I can see my ancestors",
                            "full white for 4 business days, appreciate it",
                            "who threw that flash, I just got sent to heaven");
                        firedEvents.Add(RecordEventLocked("flashed", "Full-white flashed (" + flashed + ")", "flashbang", fMsg, ""));
                    }

                    // Your death (deduped across health->0 and deaths++ ticks)
                    bool healthDied = isSelf && _prevHealth > 0 && health == 0;
                    bool statDied = isSelf && _prevDeaths >= 0 && deaths > _prevDeaths;
                    if ((healthDied || statDied) && (DateTime.UtcNow - _lastDeathFireUtc).TotalSeconds >= 12.0 && !string.Equals(roundPhase, "freezetime", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastDeathFireUtc = DateTime.UtcNow;
                        string sting = (deaths >= kills + 4 && _rng.Next(100) < 40) ? "votekick" : (_rng.Next(100) < 55 ? "hev" : "dink");
                        string dMsg = (deaths >= kills + 4)
                            ? string.Format("currently {0}-{1}, somebody press F1", kills, deaths)
                            : PickLocked("died again, 64 tick's fault obviously", "literally 1 hp trust", "ping spiked right before that shot");
                        firedEvents.Add(RecordEventLocked("death", string.Format("Eliminated ({0}-{1})", kills, deaths), sting, dMsg, ""));
                    }

                    // Multi-kill hype (3K / 4K / ACE!)
                    if (isSelf && roundKills >= 3 && roundKills > _prevRoundKills && (DateTime.UtcNow - _lastMultiKillFireUtc).TotalSeconds >= 8.0)
                    {
                        _lastMultiKillFireUtc = DateTime.UtcNow;
                        string tag = roundKills >= 5 ? "ACE!" : (roundKills == 4 ? "4K!" : "3K!");
                        firedEvents.Add(RecordEventLocked("multi_kill", tag + " (" + roundKillHs + " HS)", "dink",
                            tag + " — clip it before I whiff next round", ""));
                    }

                    // Round loss
                    if (_prevRoundPhase != "over" && roundPhase == "over" && !string.IsNullOrEmpty(winTeam) && !string.IsNullOrEmpty(team) && winTeam != team && CanFireLocked("round_loss", 32.0))
                    {
                        firedEvents.Add(RecordEventLocked("round_loss", "Round lost (" + CtScore + "-" + TScore + ")", "roundloss",
                            "nt guys, eco rush B fixes everything", ""));
                    }
                }

                // Commit latest state
                RoundPhase = roundPhase;
                BombState = bomb;
                PlayerName = name;
                Team = team;
                IsSelf = isSelf;
                IsAlive = isAlive;
                Health = health;
                Flashed = flashed;
                Kills = kills;
                Deaths = deaths;
                Assists = assists;
                Mvps = mvps;
                RoundKills = roundKills;
                RoundKillHs = roundKillHs;

                bool nowSafe = (!isAlive) || !isLiveMatch || roundPhase == "freezetime" || roundPhase == "over";
                if (nowSafe && !_wasSafeWindow) triggerSafeWindow = true;
                _wasSafeWindow = nowSafe;

                _prevBomb = bomb;
                _prevRoundPhase = roundPhase;
                _prevFlashed = flashed;
                _prevHealth = health;
                _prevDeaths = isSelf ? deaths : _prevDeaths;
                _prevRoundKills = isSelf ? roundKills : 0;
                _initialized = true;
            }

            if (triggerSafeWindow && OnSafeChatWindow != null)
            {
                try { OnSafeChatWindow(); } catch { }
            }

            if (OnMatchEvent != null && firedEvents.Count > 0)
            {
                // Dispatch only the highest-priority single event per tick to avoid overlapping audio
                try { OnMatchEvent(firedEvents[0]); } catch { }
            }

            return true;
        }

        public string BuildStatRoast(string rawQuote)
        {
            lock (_lock)
            {
                if (!IsLive()) return "";
                string mapLbl = string.IsNullOrEmpty(MapPretty) ? "CS2" : MapPretty;
                string kd = string.Format("{0}-{1}", Kills, Deaths);
                string low = (rawQuote ?? "").ToLowerInvariant();
                string who = string.IsNullOrEmpty(PlayerName) ? "bro" : PlayerName;

                if (low.Contains("cheat") || low.Contains("hack") || low.Contains("walling") || low.Contains("aimbot"))
                    return string.Format("{0} is {1} on {2} calling hacks", who, kd, mapLbl);
                if (low.Contains("lag") || low.Contains("ping") || low.Contains("subtick") || low.Contains("packet"))
                    return string.Format("{0} ({1}) blaming the server on {2}", who, kd, mapLbl);
                if (low.Contains("flash") || low.Contains("blind") || low.Contains("my eyes"))
                    return string.Format("{0} is currently full blind on {1} ({2})", who, mapLbl, kd);
                if (Deaths >= Kills + 3)
                    return string.Format("{0} going {1} ({2}-{3}) on {4} and still talking", who, kd, CtScore, TScore, mapLbl);
                if (Kills >= Deaths + 5)
                    return string.Format("{0} is {1} on {2} carrying a Discord call", who, kd, mapLbl);
                if (!IsAlive)
                    return string.Format("[DEAD] {0} ({1}) backseating from spectator cam", who, kd);
                return string.Format("{0} ({1} • {2}-{3} on {4})", who, kd, CtScore, TScore, mapLbl);
            }
        }

        public Dictionary<string, object> GetSnapshot()
        {
            lock (_lock)
            {
                bool live = PacketCount > 0 && (DateTime.UtcNow - LastPacketUtc).TotalSeconds < 28.0;
                var d = new Dictionary<string, object>();
                d["cfgInstalled"] = _cfgInstalled;
                d["live"] = live;
                d["packetCount"] = PacketCount;
                d["mapRaw"] = MapRaw ?? "";
                d["map"] = MapPretty ?? "";
                d["mapPhase"] = MapPhase ?? "";
                d["roundPhase"] = RoundPhase ?? "";
                d["bomb"] = BombState ?? "";
                d["ctScore"] = CtScore;
                d["tScore"] = TScore;
                d["round"] = RoundNumber;
                d["playerName"] = PlayerName ?? "";
                d["team"] = Team ?? "";
                d["isSelf"] = IsSelf;
                d["alive"] = IsAlive;
                d["health"] = Health;
                d["flashed"] = Flashed;
                d["kills"] = Kills;
                d["deaths"] = Deaths;
                d["assists"] = Assists;
                d["mvps"] = Mvps;
                d["roundKills"] = RoundKills;
                d["lastEvent"] = LastEventDesc ?? "";
                d["lastEventTime"] = LastEventTime ?? "";
                d["safeToChat"] = !live || !IsAlive || RoundPhase == "freezetime" || RoundPhase == "over" || MapPhase != "live";
                d["teammates"] = new List<string>(_spectatedTeammates);
                return d;
            }
        }

        private bool CanFireLocked(string key, double cooldownSec)
        {
            DateTime last;
            if (_eventCooldowns.TryGetValue(key, out last))
            {
                if ((DateTime.UtcNow - last).TotalSeconds < cooldownSec) return false;
            }
            _eventCooldowns[key] = DateTime.UtcNow;
            return true;
        }

        private Cs2GsiEventArgs RecordEventLocked(string kind, string desc, string stingId, string teamChat, string allChat)
        {
            LastEventDesc = desc;
            LastEventTime = DateTime.Now.ToString("HH:mm:ss");
            return new Cs2GsiEventArgs
            {
                EventKind = kind,
                Description = desc,
                StingId = stingId,
                SuggestedTeamChat = teamChat,
                SuggestedAllChat = allChat
            };
        }

        private string PickLocked(params string[] items)
        {
            return items[_rng.Next(items.Length)];
        }

        public static string PrettifyMapName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string low = raw.Trim().ToLowerInvariant();
            if (low.EndsWith("de_dust2") || low == "de_dust2") return "Dust 2";
            if (low.EndsWith("de_mirage")) return "Mirage";
            if (low.EndsWith("de_inferno")) return "Inferno";
            if (low.EndsWith("de_nuke")) return "Nuke";
            if (low.EndsWith("de_anubis")) return "Anubis";
            if (low.EndsWith("de_ancient")) return "Ancient";
            if (low.EndsWith("de_vertigo")) return "Vertigo";
            if (low.EndsWith("de_overpass")) return "Overpass";
            if (low.EndsWith("de_train")) return "Train";
            if (low.EndsWith("de_cache")) return "Cache";
            if (low.EndsWith("cs_office")) return "Office";
            if (low.EndsWith("cs_italy")) return "Italy";
            int slash = low.LastIndexOf('/');
            string s = slash >= 0 ? low.Substring(slash + 1) : low;
            if (s.StartsWith("de_") || s.StartsWith("cs_") || s.StartsWith("ar_")) s = s.Substring(3);
            if (s.Length == 0) return "";
            return char.ToUpperInvariant(s[0]) + s.Substring(1).Replace('_', ' ');
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return Convert.ToString(d[key], CultureInfo.InvariantCulture) ?? "";
        }

        private static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            try { return Convert.ToInt32(d[key], CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }
    }
}
