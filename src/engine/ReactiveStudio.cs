using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DiscordTalkboy
{
    public class GameCharacterSpec
    {
        public string Id;
        public string Label;
        public string Voice;
        public string Persona;
        public string Style;
    }

    public class CharacterComeback
    {
        public string CharId;
        public string CharLabel;
        public string Voice;
        public string Persona;
        public string Style;
        public string Text;
    }

    public class ReactiveRule
    {
        public string Id;
        public string Name;
        public string Keywords;    // comma-separated trigger words/phrases
        public string Action;      // bleep | mocking | caught4k | sfx | sound | character | echo | roast
        public string Target;      // sfx name, sound file, character id, or echo fx
        public string Line;        // spoken line when Action == "character"
        public int CooldownSec;
        public bool Enabled;
        public long LastFiredUtcTicks;
        public int HitCount;
    }

    public class DirtyBleepTarget
    {
        public int WordIndex;
        public string Word;
        public double StartSec;
        public double EndSec;
        public int Score;
    }

    public class HotMicPrankSpec
    {
        public string Id;
        public string Title;
        public string PreSfx;
        public Dictionary<string, object> ConvoPayload;
    }

    // Jimmy Kimmel "Unnecessary Censorship" scorer: picks innocent action verbs & nouns whose leading consonant + TV bleep
    // makes a completely normal Discord callout sound filthier than actual profanity!
    public static class DirtyBleepSelector
    {
        private static readonly HashSet<string> SuggestiveInnocentWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bounce", "bounced", "bouncing", "push", "pushed", "pushing", "pull", "pulled", "pulling",
            "come", "came", "coming", "hit", "hitting", "grab", "grabbed", "hold", "holding",
            "peek", "peeked", "peeking", "plant", "planted", "planting", "shoot", "shot", "shooting",
            "play", "played", "playing", "touch", "touched", "eat", "eating", "ate", "suck", "sucked", "sucking",
            "blow", "blew", "blowing", "put", "putting", "stick", "stuck", "work", "working",
            "ride", "riding", "beat", "beating", "bang", "banged", "pump", "pumped", "drop", "dropped",
            "poke", "poked", "squeeze", "lick", "swallow", "stroke", "mount", "grind", "smash", "smashed",
            "head", "hole", "box", "sack", "wood", "hard", "long", "deep", "wet", "tight", "back", "behind",
            "inside", "bottom", "top", "rush", "rushing", "entry", "flash", "flashed", "smoke", "smoked",
            "spray", "sprayed", "whiff", "whiffed", "clutch", "defuse", "tap", "tapped", "flick", "flicked",
            "load", "loaded", "dump", "dumped", "choke", "choked", "nut", "balls", "shaft", "tip",
            "doing", "did", "done", "try", "tried", "trying", "finish", "finished", "open", "opened",
            "clean", "dirty", "huge", "massive", "tiny", "little", "big", "fat", "raw", "kill", "killed", "killing"
        };

        private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "or", "but", "if", "so", "to", "of", "in", "on", "at", "by", "for",
            "with", "from", "into", "onto", "over", "under", "about", "that", "this", "these", "those",
            "what", "when", "where", "which", "while", "who", "whom", "whose", "why", "how",
            "there", "their", "they", "them", "then", "than", "your", "yours", "you", "we", "us", "our",
            "he", "him", "his", "she", "her", "it", "its", "i", "me", "my", "mine", "am", "is", "are",
            "was", "were", "be", "been", "being", "have", "has", "had", "do", "does", "will", "would",
            "could", "should", "can", "may", "might", "must", "not", "no", "yes", "yeah", "yep", "nah",
            "just", "like", "really", "literally", "actually", "maybe", "right", "here", "some", "more",
            "very", "only", "even", "also", "because", "bro", "dude", "guys", "man", "yo", "hey", "wait",
            "oh", "uh", "um", "okay", "ok", "well", "got", "get", "getting",
            "gotta", "gonna", "wanna", "kinda", "sorta", "outta", "lemme", "gimme", "ain't", "aint",
            "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "point"
        };

        // Leaving actual profanity UNBLEEPED while bleeping an innocent verb next to it is 10x funnier!
        private static readonly HashSet<string> RealProfanity = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fuck", "fucking", "fucked", "fucker", "motherfucker", "shit", "bullshit", "shitting",
            "bitch", "bitches", "damn", "goddamn", "ass", "asshole", "dick", "cock", "pussy", "cunt"
        };

        public static string CleanAlphaWord(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '\'') sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString().Trim('\'');
        }

        public static List<DirtyBleepTarget> SelectTargets(List<Dictionary<string, object>> words)
        {
            var picked = new List<DirtyBleepTarget>();
            if (words == null || words.Count == 0) return picked;

            var scored = new List<DirtyBleepTarget>();
            for (int i = 0; i < words.Count; i++)
            {
                var wd = words[i];
                string rawW = wd.ContainsKey("word") ? Convert.ToString(wd["word"]) : "";
                string clean = CleanAlphaWord(rawW);
                if (clean.Length < 2) continue;

                double s = wd.ContainsKey("start") ? Convert.ToDouble(wd["start"], CultureInfo.InvariantCulture) : 0.0;
                double e = wd.ContainsKey("end") ? Convert.ToDouble(wd["end"], CultureInfo.InvariantCulture) : 0.0;
                if (e <= s + 0.03) continue;

                int sc = 0;
                if (SuggestiveInnocentWords.Contains(clean))
                {
                    sc += 70;
                }
                else if (RealProfanity.Contains(clean))
                {
                    sc += 6; // absolute last resort!
                }
                else if (!StopWords.Contains(clean))
                {
                    sc += 36 + Math.Min(12, clean.Length * 2);
                    if (clean.EndsWith("ing") || clean.EndsWith("ed")) sc += 10;
                }
                else
                {
                    sc += 3;
                }

                // Words with strong initial plosives/fricatives ("f-", "s-", "b-", "p-", "c-", "d-", "k-", "t-") sound best half-bleeped
                char first = clean[0];
                if (first == 'f' || first == 's' || first == 'b' || first == 'p' || first == 'c' || first == 'd' || first == 'k' || first == 'n')
                    sc += 11;

                // Hearing context before the bleep makes the punchline hit much harder
                if (i >= 1) sc += 10;
                if (i == words.Count - 1 && words.Count >= 3) sc += 5;

                scored.Add(new DirtyBleepTarget
                {
                    WordIndex = i,
                    Word = rawW,
                    StartSec = s,
                    EndSec = e,
                    Score = sc
                });
            }

            if (scored.Count == 0) return picked;
            scored.Sort(delegate(DirtyBleepTarget a, DirtyBleepTarget b) { return b.Score.CompareTo(a.Score); });

            picked.Add(scored[0]);

            // Only add a 2nd surgical bleep on long 10+ word sentences when spaced well apart
            if (words.Count >= 10 && scored.Count >= 2)
            {
                for (int k = 1; k < scored.Count; k++)
                {
                    if (scored[k].Score >= 48 && Math.Abs(scored[k].WordIndex - picked[0].WordIndex) >= 4)
                    {
                        picked.Add(scored[k]);
                        break;
                    }
                }
            }

            picked.Sort(delegate(DirtyBleepTarget a, DirtyBleepTarget b) { return a.WordIndex.CompareTo(b.WordIndex); });
            return picked;
        }

        public static string FormatBleepedPreview(List<Dictionary<string, object>> words, List<DirtyBleepTarget> targets)
        {
            if (words == null || words.Count == 0) return "[BLEEP]";
            var hitIdx = new HashSet<int>();
            if (targets != null) foreach (var t in targets) hitIdx.Add(t.WordIndex);

            var parts = new List<string>();
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i].ContainsKey("word") ? Convert.ToString(words[i]["word"]) : "";
                if (hitIdx.Contains(i))
                {
                    string cl = CleanAlphaWord(w);
                    string lead = cl.Length > 0 ? cl.Substring(0, 1) : "";
                    parts.Add(lead + "—[BLEEP]");
                }
                else parts.Add(w);
            }
            return string.Join(" ", parts.ToArray());
        }

        public static double SelectCaught4kCutSec(List<Dictionary<string, object>> words, double clipDurSec, out string cutPreview)
        {
            cutPreview = "";
            if (words == null || words.Count == 0)
            {
                return Math.Max(0.45, clipDurSec * 0.78);
            }

            int cutIdx = words.Count - 1;
            int bestScore = -1;
            for (int i = Math.Min(1, words.Count - 1); i < words.Count; i++)
            {
                string cl = CleanAlphaWord(words[i].ContainsKey("word") ? Convert.ToString(words[i]["word"]) : "");
                int sc = SuggestiveInnocentWords.Contains(cl) ? 60 : (RealProfanity.Contains(cl) ? 45 : (!StopWords.Contains(cl) ? 25 : 5));
                if (i >= words.Count / 2) sc += 12;
                if (sc >= bestScore) { bestScore = sc; cutIdx = i; }
            }

            var kept = new List<string>();
            for (int i = 0; i <= cutIdx; i++)
                kept.Add(words[i].ContainsKey("word") ? Convert.ToString(words[i]["word"]) : "");
            cutPreview = string.Join(" ", kept.ToArray()) + "—";

            double endSec = words[cutIdx].ContainsKey("end") ? Convert.ToDouble(words[cutIdx]["end"], CultureInfo.InvariantCulture) : clipDurSec;
            return Math.Min(clipDurSec, Math.Max(0.35, endSec + 0.025));
        }

        public static string ToMockingSpongeBobCase(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "wHaT tHe HeCk";
            var sb = new StringBuilder(text.Length);
            bool upper = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetter(c))
                {
                    sb.Append(upper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                    upper = !upper;
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    // Ultra-believable "Accidental Open Hot-Mic" background pranks using Across-the-Room distance reverb
    // so teammates genuinely think Zach forgot to mute his mic during an awkward real-life emergency.
    public static class HotMicPrankBuilder
    {
        public static HotMicPrankSpec Build(string prankId)
        {
            string k = (prankId ?? "car").Trim().ToLowerInvariant();
            string title = "Car Rolling Into Street";
            string preSfx = "";
            string voiceA = "k_michael", personaA = "roommate";
            string voiceB = "k_fenrir", personaB = "roommate";
            int gapMs = -25;
            var lines = new System.Collections.ArrayList();
            Action<string, string> add = delegate(string spk, string txt)
            {
                lines.Add(new Dictionary<string, object> { { "speaker", spk }, { "text", txt } });
            };

            if (k == "package")
            {
                title = "Suspicious Porch Crate";
                voiceA = "k_heart"; personaA = "roommate";
                voiceB = "k_fenrir"; personaB = "roommate";
                add("A", "Hey why is there a forty pound box on the porch labeled life size silicone torso with your name on it?");
                add("B", "Chill chill put it in the garage, my Discord mic is literally wide open right now!");
            }
            else if (k == "isp")
            {
                title = "ISP Tech on Speakerphone";
                voiceA = "brian"; personaA = "radio"; // sounds identical to a cell phone on speaker!
                voiceB = "k_fenrir"; personaB = "roommate";
                add("A", "Yeah so your packet loss is happening because this PC is uploading thirty gigs from a folder called feet archive.");
                add("B", "Whoa bro hang on let me take you off speakerphone—");
            }
            else if (k == "pizza")
            {
                title = "2-Cent Pizza Tip Fight";
                preSfx = "knock";
                voiceA = "roger"; personaA = "roommate";
                voiceB = "k_fenrir"; personaB = "roommate";
                add("A", "Bro did you seriously type a two cent tip on a forty dollar order and click hand it to me?");
                add("B", "It was a typo on the app man, please stop yelling in my hallway!");
            }
            else if (k == "landlord")
            {
                title = "Downstairs Ceiling Leak";
                preSfx = "knock";
                voiceA = "k_bella"; personaA = "roommate";
                voiceB = "k_fenrir"; personaB = "roommate";
                add("A", "Open up right now, water is literally pouring through my ceiling directly under your bathroom!");
                add("B", "Oh shit I left the bathtub running, give me ten seconds!");
            }
            else if (k == "cops")
            {
                title = "Noise Complaint Knock";
                preSfx = "knock";
                voiceA = "k_adam"; personaA = "roommate";
                voiceB = "k_fenrir"; personaB = "roommate";
                add("A", "Police department, neighbors called in someone screaming about planting a bomb in here, step out please.");
                add("B", "Officer I swear it's just Counter-Strike, let me take my headset off—");
            }
            else
            {
                title = "Car Rolling Into Street";
                preSfx = "knock";
                voiceA = "k_michael"; personaA = "roommate";
                voiceB = "k_fenrir"; personaB = "roommate";
                add("A", "Hey sorry to bother you man, is that your car rolling backwards into the intersection right now?");
                add("B", "Wait what? Oh god I didn't pull the handbrake, hold on—");
            }

            var payload = new Dictionary<string, object>();
            payload["voiceA"] = voiceA;
            payload["personaA"] = personaA;
            payload["voiceB"] = voiceB;
            payload["personaB"] = personaB;
            payload["style"] = "natural";
            payload["gapMs"] = gapMs;
            payload["lines"] = lines;

            return new HotMicPrankSpec
            {
                Id = k,
                Title = title,
                PreSfx = preSfx,
                ConvoPayload = payload
            };
        }
    }

    // Dry, deadpan 1-second cuts — zero corny catchphrase clichés ("BY THE GODS", "TAHITI", "TELEMETRY" all deleted).
    public static class LiveCharacterRoaster
    {
        private static readonly object _rngLock = new object();
        private static readonly Random _rng = new Random();

        public static readonly Dictionary<string, GameCharacterSpec> Characters = new Dictionary<string, GameCharacterSpec>(StringComparer.OrdinalIgnoreCase)
        {
            { "kratos",   new GameCharacterSpec { Id = "kratos",   Label = "Kratos",        Voice = "k_adam",    Persona = "spartan", Style = "rage"    } },
            { "glados",   new GameCharacterSpec { Id = "glados",   Label = "GLaDOS",        Voice = "k_emma",    Persona = "glados",  Style = "deadpan" } },
            { "price",    new GameCharacterSpec { Id = "price",    Label = "Captain Price", Voice = "k_george",  Persona = "sas",     Style = "natural" } },
            { "dutch",    new GameCharacterSpec { Id = "dutch",    Label = "Dutch",         Voice = "k_michael", Persona = "cowboy",  Style = "hype"    } },
            { "chief",    new GameCharacterSpec { Id = "chief",    Label = "Master Chief",  Voice = "k_michael", Persona = "helmet",  Style = "deadpan" } },
            { "snake",    new GameCharacterSpec { Id = "snake",    Label = "Solid Snake",   Voice = "k_adam",    Persona = "codec",   Style = "sneaky"  } },
            { "cortana",  new GameCharacterSpec { Id = "cortana",  Label = "Cortana",       Voice = "k_heart",   Persona = "holo",    Style = "deadpan" } },
            { "ghost",    new GameCharacterSpec { Id = "ghost",    Label = "Ghost",         Voice = "k_lewis",   Persona = "sas",     Style = "deadpan" } },
            { "wheatley", new GameCharacterSpec { Id = "wheatley", Label = "Wheatley",      Voice = "british",   Persona = "clean",   Style = "hype"    } },
            { "arthur",   new GameCharacterSpec { Id = "arthur",   Label = "Arthur Morgan", Voice = "roger",     Persona = "cowboy",  Style = "natural" } },
            { "trailer",  new GameCharacterSpec { Id = "trailer",  Label = "Narrator",      Voice = "k_adam",    Persona = "demon",   Style = "deadpan" } }
        };

        private static readonly string[] Headliners = new string[] { "glados", "price", "chief", "ghost", "arthur", "kratos" };

        public static GameCharacterSpec ResolveCharacter(string charId)
        {
            string k = (charId ?? "random").Trim().ToLowerInvariant();
            if (k == "random" || !Characters.ContainsKey(k))
            {
                int idx;
                lock (_rngLock) { idx = _rng.Next(Headliners.Length); }
                k = Headliners[idx];
            }
            return Characters[k];
        }

        private static string Pick(params string[] opts)
        {
            lock (_rngLock) { return opts[_rng.Next(opts.Length)]; }
        }

        private static bool HasAny(string lower, params string[] terms)
        {
            for (int i = 0; i < terms.Length; i++) if (lower.Contains(terms[i])) return true;
            return false;
        }

        private static string SanitizeShortQuote(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string clean = raw.Replace("\"", "").Replace("\r", " ").Replace("\n", " ").Trim();
            while (clean.Contains("  ")) clean = clean.Replace("  ", " ");
            string[] words = clean.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words.Length > 7) return "";
            return clean.TrimEnd('.', ',', '!', '?');
        }

        public static CharacterComeback BuildComeback(string charId, string heardQuote)
        {
            GameCharacterSpec spec = ResolveCharacter(charId);
            string q = (heardQuote ?? "").Trim();
            string lower = q.ToLowerInvariant();
            string shortQ = SanitizeShortQuote(q);
            string line;

            if (HasAny(lower, "flash", "blind", "my eyes"))
                line = Pick("Four teammates blinded, zero enemies touched.", "Stop buying flashbangs. Please.", "You just flashbanged your entire bloodline.");
            else if (HasAny(lower, "cheat", "hack", "walling", "aimbot", "sus"))
                line = Pick("He isn't walling. You elephant-stomped all the way down mid.", "Nobody is cheating in this ELO, man.", "You stood completely still in the open.");
            else if (HasAny(lower, "one hp", "he's low", "hes low", "lit", "one shot"))
                line = Pick("He has eighty-six health. You hit his ankle once.", "One HP means you missed twenty-eight bullets.", "Stop lying, that guy still has full armor.");
            else if (HasAny(lower, "lag", "ping", "fps", "packet", "stutter"))
                line = Pick("Your ping is twenty-four. Unplug the excuse generator.", "Funny how the lag only starts right after you miss.", "Router works fine. Crosshair was in another zip code.");
            else if (HasAny(lower, "whiff", "missed", "aim", "awp", "deagle", "shot"))
                line = Pick("Thirty bullets and not a single drop of blood.", "Put the sniper down and buy utility for the adults.", "Warning shots don't count as assists.");
            else if (!string.IsNullOrEmpty(shortQ))
                line = Pick(
                    string.Format("Imagine saying {0} while bottom fragging.", shortQ),
                    string.Format("{0}. Clipped for the court evidence.", shortQ),
                    string.Format("Man really unmuted just to say {0}.", shortQ));
            else
                line = Pick("Turn your monitor on before next round.", "Drop the rifle and carry the bomb.", "I've seen bots clear corners faster than that.");

            return new CharacterComeback
            {
                CharId = spec.Id,
                CharLabel = spec.Label,
                Voice = spec.Voice,
                Persona = spec.Persona,
                Style = spec.Style,
                Text = line
            };
        }

        // Clean deadpan re-voice of the exact quote with zero corny intro/outro catchphrase wrappers
        public static CharacterComeback BuildParodyDub(string charId, string rawQuote)
        {
            GameCharacterSpec spec = ResolveCharacter(charId);
            string q = (rawQuote ?? "").Replace("\"", "").Replace("\r", " ").Replace("\n", " ").Trim();
            while (q.Contains("  ")) q = q.Replace("  ", " ");
            if (string.IsNullOrWhiteSpace(q)) q = "He is literally one HP, push him.";
            if (q.Length > 140) q = q.Substring(0, 140).Trim();

            return new CharacterComeback
            {
                CharId = spec.Id,
                CharLabel = spec.Label,
                Voice = spec.Voice,
                Persona = spec.Persona,
                Style = spec.Style,
                Text = q
            };
        }

        public static Dictionary<string, object> BuildParodyDuoSkit(string duoKey, string rawQuote)
        {
            return HotMicPrankBuilder.Build(duoKey).ConvoPayload;
        }
    }

    public class ReactiveRuleStore
    {
        private readonly string _path;
        private readonly object _lock = new object();
        private readonly List<ReactiveRule> _rules = new List<ReactiveRule>();
        private DateTime _lastGlobalFireUtc = DateTime.MinValue;
        public volatile bool MasterEnabled = false; // OFF by default until user activates!

        public ReactiveRuleStore(string triggersJsonPath)
        {
            _path = triggersJsonPath;
            Load();
        }

        private static List<ReactiveRule> DefaultRules()
        {
            return new List<ReactiveRule>
            {
                new ReactiveRule { Id = "r_bleep",   Name = "Excuse / Action -> Dirty Auto-Bleep", Keywords = "tried to, i was gonna, bounce, peeked, pulled, pushed", Action = "bleep",    Target = "bleep",   Line = "", CooldownSec = 16, Enabled = true },
                new ReactiveRule { Id = "r_mock",    Name = "One HP Lie -> Mocking SpongeBob",     Keywords = "one hp, he's low, hes low, one shot, literally lit",    Action = "mocking",  Target = "mocking", Line = "", CooldownSec = 18, Enabled = true },
                new ReactiveRule { Id = "r_lag",     Name = "Lag Excuse -> Fake Discord Leave",    Keywords = "lag, lagging, my ping, high ping, packet loss",         Action = "sfx",      Target = "leave",   Line = "", CooldownSec = 18, Enabled = true },
                new ReactiveRule { Id = "r_caught",  Name = "Sus Pause -> Caught in 4K Cut",       Keywords = "pause, ayo, wait what, hear me out",                    Action = "caught4k", Target = "caught4k",Line = "", CooldownSec = 20, Enabled = true },
                new ReactiveRule { Id = "r_rage",    Name = "Rage Scream -> Vine Boom",            Keywords = "what the fuck, holy shit, no way, no shot",             Action = "sfx",      Target = "boom",    Line = "", CooldownSec = 12, Enabled = true }
            };
        }

        public void Load()
        {
            lock (_lock)
            {
                _rules.Clear();
                if (File.Exists(_path))
                {
                    try
                    {
                        string raw = File.ReadAllText(_path, Encoding.UTF8);
                        if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
                        var root = JsonHelper.Deserialize<Dictionary<string, object>>(raw);
                        if (root != null)
                        {
                            if (root.ContainsKey("enabled")) MasterEnabled = Convert.ToBoolean(root["enabled"]);
                            var arr = root.ContainsKey("rules") ? (root["rules"] as System.Collections.ArrayList) : null;
                            if (arr != null)
                            {
                                foreach (var o in arr)
                                {
                                    var d = o as Dictionary<string, object>;
                                    if (d == null) continue;
                                    _rules.Add(new ReactiveRule
                                    {
                                        Id = d.ContainsKey("id") ? Convert.ToString(d["id"]) : ("r_" + Guid.NewGuid().ToString("N").Substring(0, 6)),
                                        Name = d.ContainsKey("name") ? Convert.ToString(d["name"]) : "Custom Rule",
                                        Keywords = d.ContainsKey("keywords") ? Convert.ToString(d["keywords"]) : "",
                                        Action = d.ContainsKey("action") ? Convert.ToString(d["action"]) : "sfx",
                                        Target = d.ContainsKey("target") ? Convert.ToString(d["target"]) : "boom",
                                        Line = d.ContainsKey("line") ? Convert.ToString(d["line"]) : "",
                                        CooldownSec = d.ContainsKey("cooldownSec") ? Math.Max(3, Math.Min(120, Convert.ToInt32(d["cooldownSec"]))) : 15,
                                        Enabled = !d.ContainsKey("enabled") || Convert.ToBoolean(d["enabled"])
                                    });
                                }
                            }
                        }
                    }
                    catch { }
                }
                if (_rules.Count == 0)
                {
                    _rules.AddRange(DefaultRules());
                    SaveLocked();
                }
            }
        }

        private void SaveLocked()
        {
            try
            {
                var payload = new Dictionary<string, object>();
                payload["enabled"] = MasterEnabled;
                payload["rules"] = SerializeRulesLocked();
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonHelper.Serialize(payload), new UTF8Encoding(false));
                File.Copy(tmp, _path, true);
                try { File.Delete(tmp); } catch { }
            }
            catch { }
        }

        private List<Dictionary<string, object>> SerializeRulesLocked()
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var r in _rules)
            {
                var d = new Dictionary<string, object>();
                d["id"] = r.Id;
                d["name"] = r.Name;
                d["keywords"] = r.Keywords;
                d["action"] = r.Action;
                d["target"] = r.Target;
                d["line"] = r.Line ?? "";
                d["cooldownSec"] = r.CooldownSec;
                d["enabled"] = r.Enabled;
                d["hits"] = r.HitCount;
                list.Add(d);
            }
            return list;
        }

        public Dictionary<string, object> GetSnapshot()
        {
            lock (_lock)
            {
                var res = new Dictionary<string, object>();
                res["enabled"] = MasterEnabled;
                res["rules"] = SerializeRulesLocked();
                return res;
            }
        }

        public void SetMasterEnabled(bool on)
        {
            lock (_lock) { MasterEnabled = on; SaveLocked(); }
        }

        public ReactiveRule GetById(string id)
        {
            lock (_lock) { return _rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)); }
        }

        public Dictionary<string, object> AddOrUpdateRule(Dictionary<string, object> d)
        {
            lock (_lock)
            {
                string id = (d.ContainsKey("id") && !string.IsNullOrWhiteSpace(Convert.ToString(d["id"])))
                    ? Convert.ToString(d["id"]).Trim()
                    : ("r_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                var existing = _rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    existing = new ReactiveRule { Id = id, Enabled = true, CooldownSec = 15 };
                    _rules.Insert(0, existing);
                }
                if (d.ContainsKey("name")) existing.Name = Convert.ToString(d["name"]).Trim();
                if (d.ContainsKey("keywords")) existing.Keywords = Convert.ToString(d["keywords"]).Trim();
                if (d.ContainsKey("action")) existing.Action = (Convert.ToString(d["action"]) ?? "sfx").Trim().ToLowerInvariant();
                if (d.ContainsKey("target")) existing.Target = (Convert.ToString(d["target"]) ?? "boom").Trim();
                if (d.ContainsKey("line")) existing.Line = (Convert.ToString(d["line"]) ?? "").Trim();
                if (d.ContainsKey("cooldownSec")) existing.CooldownSec = Math.Max(3, Math.Min(120, Convert.ToInt32(d["cooldownSec"])));
                if (d.ContainsKey("enabled")) existing.Enabled = Convert.ToBoolean(d["enabled"]);
                if (string.IsNullOrWhiteSpace(existing.Name)) existing.Name = "Trigger: " + existing.Keywords;
                SaveLocked();
                return GetSnapshot();
            }
        }

        public Dictionary<string, object> ToggleRule(string id)
        {
            lock (_lock)
            {
                var r = _rules.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (r != null) { r.Enabled = !r.Enabled; SaveLocked(); }
                return GetSnapshot();
            }
        }

        public Dictionary<string, object> DeleteRule(string id)
        {
            lock (_lock)
            {
                _rules.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                SaveLocked();
                return GetSnapshot();
            }
        }

        public ReactiveRule TryMatchQuote(string quote, out string matchedWord)
        {
            matchedWord = "";
            if (!MasterEnabled || string.IsNullOrWhiteSpace(quote)) return null;
            string lower = quote.ToLowerInvariant();

            lock (_lock)
            {
                if ((DateTime.UtcNow - _lastGlobalFireUtc).TotalSeconds < 4.0) return null;
                long nowTicks = DateTime.UtcNow.Ticks;

                foreach (var r in _rules)
                {
                    if (!r.Enabled || string.IsNullOrWhiteSpace(r.Keywords)) continue;
                    if (r.LastFiredUtcTicks > 0 && (nowTicks - r.LastFiredUtcTicks) < TimeSpan.FromSeconds(r.CooldownSec).Ticks)
                        continue;

                    string[] kws = r.Keywords.Split(new char[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var rawKw in kws)
                    {
                        string kw = rawKw.Trim().ToLowerInvariant();
                        if (kw.Length < 2) continue;
                        if (lower.Contains(kw))
                        {
                            r.LastFiredUtcTicks = nowTicks;
                            r.HitCount++;
                            _lastGlobalFireUtc = DateTime.UtcNow;
                            matchedWord = rawKw.Trim();
                            return r;
                        }
                    }
                }
            }
            return null;
        }
    }
}
