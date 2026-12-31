using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DiscordTalkboy
{
    public class SquadSpeakerProfile
    {
        public string Id;
        public string Label;
        public int ColorIdx;
        public float[] Centroid;
        public int ClipCount;
        public int LaughCount;
        public int TiltCount;
    }

    // Persists neural WeSpeaker CAM++ 512-D Squad Voice Profiles + CED-Tiny acoustic tags in config/speakers.json
    public class SquadSpeakerRegistry
    {
        private readonly string _path;
        private readonly object _lock = new object();
        private readonly List<SquadSpeakerProfile> _speakers = new List<SquadSpeakerProfile>();
        private readonly Dictionary<string, string> _clipToSpeaker = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _clipToVibeTag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _clipToTilt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public SquadSpeakerRegistry(string speakersJsonPath)
        {
            _path = speakersJsonPath;
            Load();
        }

        public bool HasClipAssigned(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            lock (_lock) { return _clipToSpeaker.ContainsKey(fileName); }
        }

        public string GetClipSpeakerId(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            lock (_lock)
            {
                string id;
                return _clipToSpeaker.TryGetValue(fileName, out id) ? id : "";
            }
        }

        public string GetSpeakerLabel(string speakerId)
        {
            if (string.IsNullOrEmpty(speakerId)) return "";
            lock (_lock)
            {
                var sp = _speakers.FirstOrDefault(x => string.Equals(x.Id, speakerId, StringComparison.OrdinalIgnoreCase));
                return sp != null ? sp.Label : "";
            }
        }

        public int GetSpeakerColor(string speakerId)
        {
            if (string.IsNullOrEmpty(speakerId)) return 0;
            lock (_lock)
            {
                var sp = _speakers.FirstOrDefault(x => string.Equals(x.Id, speakerId, StringComparison.OrdinalIgnoreCase));
                return sp != null ? sp.ColorIdx : 0;
            }
        }

        public string GetClipVibeTag(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            lock (_lock)
            {
                string t;
                return _clipToVibeTag.TryGetValue(fileName, out t) ? t : "";
            }
        }

        public int GetClipTilt(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return 0;
            lock (_lock)
            {
                int v;
                return _clipToTilt.TryGetValue(fileName, out v) ? v : 0;
            }
        }

        public string IdentifyLiveEmbedding(float[] emb, bool isSelfMic = false)
        {
            if (isSelfMic) return "spk_self";
            if (emb == null || emb.Length < 64) return "";
            NormalizeInPlace(emb);
            lock (_lock)
            {
                float bestSim = -1f;
                string bestId = "";
                foreach (var sp in _speakers)
                {
                    if (string.Equals(sp.Id, "spk_self", StringComparison.OrdinalIgnoreCase)) continue;
                    if (sp.Centroid == null || sp.Centroid.Length != emb.Length) continue;
                    float sim = Cosine(emb, sp.Centroid);
                    if (sim > bestSim) { bestSim = sim; bestId = sp.Id; }
                }
                return (bestSim >= 0.32f) ? bestId : "";
            }
        }

        public string AssignClip(string fileName, float[] emb, double durSec, double laughProb, double screamProb, double sighProb, double singProb, double clipPeak, string quote, bool isSelfMic = false)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            string lower = (quote ?? "").ToLowerInvariant();
            bool hasSwear = lower.Contains("fuck") || lower.Contains("shit") || lower.Contains("shut up") || lower.Contains("bitch") || lower.Contains("damn");
            bool hasYellPunct = lower.Contains("!") || clipPeak >= 0.34;

            int tiltScore = (int)Math.Min(100, Math.Round(
                screamProb * 85.0 +
                Math.Min(1.0, clipPeak * 1.45) * 34.0 +
                (hasSwear ? 32.0 : 0.0) +
                (hasYellPunct ? 18.0 : 0.0)));

            string vibeTag = "Clean";
            if (laughProb >= 0.09) vibeTag = string.Format("Laugh {0}%", Math.Min(99, (int)Math.Round(45 + laughProb * 180)));
            else if (tiltScore >= 66 || screamProb >= 0.14) vibeTag = string.Format("Tilted {0}%", Math.Max(66, tiltScore));
            else if (singProb >= 0.25) vibeTag = "Singing";
            else if (sighProb >= 0.07) vibeTag = "Sigh / Cough";
            else if (lower.Contains("?")) vibeTag = "Question";
            else if (hasSwear) vibeTag = "Heated";

            lock (_lock)
            {
                _clipToVibeTag[fileName] = vibeTag;
                _clipToTilt[fileName] = tiltScore;

                // Ground-truth self-mic profile ("You") — never merges with Discord teammates!
                if (isSelfMic)
                {
                    if (emb != null && emb.Length >= 64) NormalizeInPlace(emb);
                    var selfProf = _speakers.FirstOrDefault(x => string.Equals(x.Id, "spk_self", StringComparison.OrdinalIgnoreCase));
                    if (selfProf == null)
                    {
                        selfProf = new SquadSpeakerProfile
                        {
                            Id = "spk_self",
                            Label = "You",
                            ColorIdx = 3, // Emerald highlight badge
                            Centroid = (emb != null && emb.Length >= 64) ? (float[])emb.Clone() : null,
                            ClipCount = 0,
                            LaughCount = 0,
                            TiltCount = 0
                        };
                        _speakers.Insert(0, selfProf);
                    }
                    else if (emb != null && emb.Length >= 64)
                    {
                        if (selfProf.Centroid == null || selfProf.Centroid.Length != emb.Length)
                            selfProf.Centroid = (float[])emb.Clone();
                        else
                        {
                            int nS = Math.Max(1, selfProf.ClipCount);
                            for (int i = 0; i < emb.Length; i++)
                                selfProf.Centroid[i] = selfProf.Centroid[i] * nS + emb[i];
                            NormalizeInPlace(selfProf.Centroid);
                        }
                    }

                    if (!_clipToSpeaker.ContainsKey(fileName) || !string.Equals(_clipToSpeaker[fileName], "spk_self", StringComparison.OrdinalIgnoreCase))
                    {
                        selfProf.ClipCount++;
                        if (laughProb >= 0.09) selfProf.LaughCount++;
                        if (tiltScore >= 66) selfProf.TiltCount++;
                    }
                    _clipToSpeaker[fileName] = "spk_self";
                    SaveLocked();
                    return "spk_self";
                }

                if (_clipToSpeaker.ContainsKey(fileName))
                {
                    SaveLocked();
                    return _clipToSpeaker[fileName];
                }

                if (emb == null || emb.Length < 64)
                {
                    SaveLocked();
                    return "";
                }

                NormalizeInPlace(emb);

                SquadSpeakerProfile bestSpk = null;
                float bestSim = -1f;
                int discordSpeakerCount = 0;
                foreach (var sp in _speakers)
                {
                    if (string.Equals(sp.Id, "spk_self", StringComparison.OrdinalIgnoreCase)) continue;
                    discordSpeakerCount++;
                    if (sp.Centroid == null || sp.Centroid.Length != emb.Length) continue;
                    float sim = Cosine(emb, sp.Centroid);
                    if (sim > bestSim) { bestSim = sim; bestSpk = sp; }
                }

                // Short clips (<1.75s) have higher single-phrase variance, so attach them to existing squad anchors more readily;
                // cap active Discord teammate profiles at 5 ("You" + 5 teammates) so laughs/screams never spawn ghost Homie #6..#10!
                float joinThresh = (durSec < 1.75 && discordSpeakerCount > 0) ? 0.26f : 0.36f;
                bool matchExisting = (bestSpk != null && (bestSim >= joinThresh || (discordSpeakerCount >= 4 && bestSim >= 0.22f) || (discordSpeakerCount >= 5 && bestSim >= 0.10f)));

                if (matchExisting)
                {
                    // Only update anchor centroid strongly when clip has >= 1.6s of clean speech
                    float weight = (durSec >= 1.6) ? 1.0f : 0.35f;
                    int n = Math.Max(1, bestSpk.ClipCount);
                    for (int i = 0; i < emb.Length; i++)
                        bestSpk.Centroid[i] = bestSpk.Centroid[i] * n + emb[i] * weight;
                    NormalizeInPlace(bestSpk.Centroid);
                    bestSpk.ClipCount++;
                    if (laughProb >= 0.09) bestSpk.LaughCount++;
                    if (tiltScore >= 66) bestSpk.TiltCount++;
                    _clipToSpeaker[fileName] = bestSpk.Id;
                    MergeDriftedUnnamedLocked(0.50f);
                    SaveLocked();
                    return _clipToSpeaker.ContainsKey(fileName) ? _clipToSpeaker[fileName] : bestSpk.Id;
                }
                else
                {
                    int nextNum = 1;
                    while (_speakers.Any(s => string.Equals(s.Id, "spk_" + nextNum.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)))
                        nextNum++;
                    string id = "spk_" + nextNum.ToString(CultureInfo.InvariantCulture);
                    var created = new SquadSpeakerProfile
                    {
                        Id = id,
                        Label = "Homie #" + nextNum.ToString(CultureInfo.InvariantCulture),
                        ColorIdx = (nextNum - 1) % 6,
                        Centroid = (float[])emb.Clone(),
                        ClipCount = 1,
                        LaughCount = (laughProb >= 0.09) ? 1 : 0,
                        TiltCount = (tiltScore >= 66) ? 1 : 0
                    };
                    _speakers.Add(created);
                    _clipToSpeaker[fileName] = id;
                    SaveLocked();
                    return id;
                }
            }
        }

        public Dictionary<string, object> RenameSpeaker(string speakerId, string newName)
        {
            string clean = (newName ?? "").Trim();
            if (clean.Length > 22) clean = clean.Substring(0, 22).Trim();
            lock (_lock)
            {
                var sp = _speakers.FirstOrDefault(x => string.Equals(x.Id, speakerId, StringComparison.OrdinalIgnoreCase));
                if (sp != null && !string.IsNullOrEmpty(clean))
                {
                    sp.Label = clean;
                    SaveLocked();
                }
                return GetSnapshot();
            }
        }

        public Dictionary<string, object> ResetSpeakers()
        {
            lock (_lock)
            {
                _speakers.Clear();
                _clipToSpeaker.Clear();
                _clipToVibeTag.Clear();
                _clipToTilt.Clear();
                SaveLocked();
                return GetSnapshot();
            }
        }

        private static bool IsDefaultHomieLabel(string lbl)
        {
            if (string.IsNullOrWhiteSpace(lbl)) return true;
            return lbl.Trim().StartsWith("Homie #", StringComparison.OrdinalIgnoreCase);
        }

        public bool MergeSpeakers(string fromId, string intoId, out List<string> movedFiles)
        {
            movedFiles = new List<string>();
            if (string.IsNullOrEmpty(fromId) || string.IsNullOrEmpty(intoId)) return false;
            if (string.Equals(fromId, intoId, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(fromId, "spk_self", StringComparison.OrdinalIgnoreCase)) return false;

            lock (_lock)
            {
                var src = _speakers.FirstOrDefault(x => string.Equals(x.Id, fromId, StringComparison.OrdinalIgnoreCase));
                var dst = _speakers.FirstOrDefault(x => string.Equals(x.Id, intoId, StringComparison.OrdinalIgnoreCase));
                if (src == null || dst == null) return false;

                MergeSpeakerPairLocked(src, dst, movedFiles);
                SaveLocked();
                return true;
            }
        }

        private void MergeSpeakerPairLocked(SquadSpeakerProfile src, SquadSpeakerProfile dst, List<string> movedFiles)
        {
            if (src.Centroid != null && dst.Centroid != null && src.Centroid.Length == dst.Centroid.Length)
            {
                int wSrc = Math.Max(1, src.ClipCount);
                int wDst = Math.Max(1, dst.ClipCount);
                for (int i = 0; i < dst.Centroid.Length; i++)
                    dst.Centroid[i] = dst.Centroid[i] * wDst + src.Centroid[i] * wSrc;
                NormalizeInPlace(dst.Centroid);
            }
            else if (dst.Centroid == null && src.Centroid != null)
            {
                dst.Centroid = (float[])src.Centroid.Clone();
            }

            // Preserve a custom user name if src was named and dst still had default "Homie #N"
            if (IsDefaultHomieLabel(dst.Label) && !IsDefaultHomieLabel(src.Label))
                dst.Label = src.Label;

            dst.ClipCount += src.ClipCount;
            dst.LaughCount += src.LaughCount;
            dst.TiltCount += src.TiltCount;

            var keys = _clipToSpeaker.Keys.ToList();
            foreach (var k in keys)
            {
                if (string.Equals(_clipToSpeaker[k], src.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _clipToSpeaker[k] = dst.Id;
                    if (movedFiles != null) movedFiles.Add(k);
                }
            }
            _speakers.Remove(src);
        }

        private int MergeDriftedUnnamedLocked(float mergeThreshold)
        {
            int mergedCount = 0;
            bool changed = true;
            while (changed)
            {
                changed = false;
                SquadSpeakerProfile bestA = null, bestB = null;
                float bestSim = mergeThreshold;

                for (int i = 0; i < _speakers.Count; i++)
                {
                    var a = _speakers[i];
                    if (string.Equals(a.Id, "spk_self", StringComparison.OrdinalIgnoreCase) || a.Centroid == null) continue;
                    for (int j = i + 1; j < _speakers.Count; j++)
                    {
                        var b = _speakers[j];
                        if (string.Equals(b.Id, "spk_self", StringComparison.OrdinalIgnoreCase) || b.Centroid == null) continue;
                        // Never auto-merge two profiles that BOTH have distinct user-chosen names!
                        if (!IsDefaultHomieLabel(a.Label) && !IsDefaultHomieLabel(b.Label) &&
                            !string.Equals(a.Label, b.Label, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (a.Centroid.Length != b.Centroid.Length) continue;
                        float sim = Cosine(a.Centroid, b.Centroid);
                        if (sim >= bestSim) { bestSim = sim; bestA = a; bestB = b; }
                    }
                }

                if (bestA != null && bestB != null)
                {
                    // Merge into whichever has a custom name or more clips
                    bool bWins = (!IsDefaultHomieLabel(bestB.Label) && IsDefaultHomieLabel(bestA.Label)) ||
                                 (IsDefaultHomieLabel(bestA.Label) == IsDefaultHomieLabel(bestB.Label) && bestB.ClipCount > bestA.ClipCount);
                    var dst = bWins ? bestB : bestA;
                    var src = bWins ? bestA : bestB;
                    MergeSpeakerPairLocked(src, dst, null);
                    mergedCount++;
                    changed = true;
                }
            }
            return mergedCount;
        }

        // Agglomeratively merges drifted duplicate Homie profiles (>= mergeThreshold), drops 0-clip ghost profiles,
        // and syncs ClipCount to actual live files on disk!
        public Dictionary<string, object> ConsolidateAndPrune(HashSet<string> liveFiles, float mergeThreshold, out Dictionary<string, string> finalFileMap)
        {
            finalFileMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int merged = 0;
            int pruned = 0;
            lock (_lock)
            {
                merged = MergeDriftedUnnamedLocked(mergeThreshold);

                if (liveFiles != null)
                {
                    // Remove dead clip assignments that no longer exist in Auto-Clips or Word Vault
                    var staleKeys = _clipToSpeaker.Keys.Where(k => !liveFiles.Contains(k)).ToList();
                    foreach (var k in staleKeys)
                    {
                        _clipToSpeaker.Remove(k);
                        _clipToVibeTag.Remove(k);
                        _clipToTilt.Remove(k);
                    }

                    // Recalculate true active clip counts per speaker
                    var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in _clipToSpeaker)
                    {
                        counts[kv.Value] = (counts.ContainsKey(kv.Value) ? counts[kv.Value] : 0) + 1;
                    }
                    for (int i = _speakers.Count - 1; i >= 0; i--)
                    {
                        var sp = _speakers[i];
                        int realCount = counts.ContainsKey(sp.Id) ? counts[sp.Id] : 0;
                        sp.ClipCount = realCount;
                        // Drop unnamed 0-clip ghost profiles (keep spk_self and any custom-named speaker!)
                        if (realCount == 0 && !string.Equals(sp.Id, "spk_self", StringComparison.OrdinalIgnoreCase) && IsDefaultHomieLabel(sp.Label))
                        {
                            _speakers.RemoveAt(i);
                            pruned++;
                        }
                    }

                    // Clean sequential re-labeling for remaining unnamed Homie #1..N so there are no weird gaps like Homie #2, #6!
                    int hIdx = 1;
                    foreach (var sp in _speakers.Where(s => !string.Equals(s.Id, "spk_self", StringComparison.OrdinalIgnoreCase) && IsDefaultHomieLabel(s.Label)).OrderByDescending(s => s.ClipCount))
                    {
                        sp.Label = "Homie #" + hIdx.ToString(CultureInfo.InvariantCulture);
                        hIdx++;
                    }
                }

                foreach (var kv in _clipToSpeaker) finalFileMap[kv.Key] = kv.Value;
                SaveLocked();
                var snap = GetSnapshot();
                snap["merged"] = merged;
                snap["pruned"] = pruned;
                return snap;
            }
        }

        public Dictionary<string, object> GetSnapshot()
        {
            lock (_lock)
            {
                var list = new List<Dictionary<string, object>>();
                foreach (var sp in _speakers.OrderByDescending(s => s.ClipCount))
                {
                    var d = new Dictionary<string, object>();
                    d["id"] = sp.Id;
                    d["label"] = sp.Label;
                    d["colorIdx"] = sp.ColorIdx;
                    d["clipCount"] = sp.ClipCount;
                    d["laughCount"] = sp.LaughCount;
                    d["tiltCount"] = sp.TiltCount;
                    list.Add(d);
                }
                var res = new Dictionary<string, object>();
                res["ok"] = true;
                res["speakers"] = list;
                return res;
            }
        }

        private static float Cosine(float[] a, float[] b)
        {
            float dot = 0f;
            int len = Math.Min(a.Length, b.Length);
            for (int i = 0; i < len; i++) dot += a[i] * b[i];
            return dot;
        }

        private static void NormalizeInPlace(float[] v)
        {
            double sq = 0;
            for (int i = 0; i < v.Length; i++) sq += (double)v[i] * v[i];
            float mag = (float)Math.Sqrt(sq);
            if (mag > 1e-6f)
            {
                for (int i = 0; i < v.Length; i++) v[i] /= mag;
            }
        }

        private void Load()
        {
            lock (_lock)
            {
                if (!File.Exists(_path)) return;
                try
                {
                    string raw = File.ReadAllText(_path, Encoding.UTF8);
                    if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
                    var root = JsonHelper.Deserialize<Dictionary<string, object>>(raw);
                    if (root == null) return;

                    var spArr = root.ContainsKey("speakers") ? (root["speakers"] as ArrayList) : null;
                    if (spArr != null)
                    {
                        foreach (var o in spArr)
                        {
                            var d = o as Dictionary<string, object>;
                            if (d == null) continue;
                            float[] vec = null;
                            var cArr = d.ContainsKey("centroid") ? (d["centroid"] as ArrayList) : null;
                            if (cArr != null && cArr.Count > 0)
                            {
                                vec = new float[cArr.Count];
                                for (int i = 0; i < cArr.Count; i++) vec[i] = Convert.ToSingle(cArr[i], CultureInfo.InvariantCulture);
                            }
                            _speakers.Add(new SquadSpeakerProfile
                            {
                                Id = d.ContainsKey("id") ? Convert.ToString(d["id"]) : ("spk_" + (_speakers.Count + 1)),
                                Label = d.ContainsKey("label") ? Convert.ToString(d["label"]) : "Homie",
                                ColorIdx = d.ContainsKey("colorIdx") ? Convert.ToInt32(d["colorIdx"]) : 0,
                                Centroid = vec,
                                ClipCount = d.ContainsKey("clipCount") ? Convert.ToInt32(d["clipCount"]) : 1,
                                LaughCount = d.ContainsKey("laughCount") ? Convert.ToInt32(d["laughCount"]) : 0,
                                TiltCount = d.ContainsKey("tiltCount") ? Convert.ToInt32(d["tiltCount"]) : 0
                            });
                        }
                    }

                    var mapObj = root.ContainsKey("assignments") ? (root["assignments"] as Dictionary<string, object>) : null;
                    if (mapObj != null) foreach (var kv in mapObj) _clipToSpeaker[kv.Key] = Convert.ToString(kv.Value);
                    var vibeObj = root.ContainsKey("vibes") ? (root["vibes"] as Dictionary<string, object>) : null;
                    if (vibeObj != null) foreach (var kv in vibeObj) _clipToVibeTag[kv.Key] = Convert.ToString(kv.Value);
                    var tiltObj = root.ContainsKey("tilts") ? (root["tilts"] as Dictionary<string, object>) : null;
                    if (tiltObj != null) foreach (var kv in tiltObj) _clipToTilt[kv.Key] = Convert.ToInt32(kv.Value);
                }
                catch { }
            }
        }

        private void SaveLocked()
        {
            try
            {
                var spList = new List<Dictionary<string, object>>();
                foreach (var sp in _speakers)
                {
                    var d = new Dictionary<string, object>();
                    d["id"] = sp.Id;
                    d["label"] = sp.Label;
                    d["colorIdx"] = sp.ColorIdx;
                    d["clipCount"] = sp.ClipCount;
                    d["laughCount"] = sp.LaughCount;
                    d["tiltCount"] = sp.TiltCount;
                    if (sp.Centroid != null)
                    {
                        var c = new float[sp.Centroid.Length];
                        for (int i = 0; i < c.Length; i++) c[i] = (float)Math.Round(sp.Centroid[i], 4);
                        d["centroid"] = c;
                    }
                    spList.Add(d);
                }
                var root = new Dictionary<string, object>();
                root["speakers"] = spList;
                root["assignments"] = _clipToSpeaker;
                root["vibes"] = _clipToVibeTag;
                root["tilts"] = _clipToTilt;

                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonHelper.Serialize(root), new UTF8Encoding(false));
                File.Copy(tmp, _path, true);
                try { File.Delete(tmp); } catch { }
            }
            catch { }
        }
    }

    // Automatically coalesces adjacent real words from the SAME source clip into one seamless natural audio slice
    // so stitched sentences preserve natural human breath, rhythm, and co-articulation instead of sounding choppy!
    public static class ContiguousPhraseCoalescer
    {
        public static List<Dictionary<string, object>> Coalesce(ArrayList rawPieces)
        {
            var list = new List<Dictionary<string, object>>();
            if (rawPieces == null) return list;

            for (int i = 0; i < rawPieces.Count; i++)
            {
                var cur = rawPieces[i] as Dictionary<string, object>;
                if (cur == null) continue;
                var clone = new Dictionary<string, object>(cur);

                if (list.Count > 0)
                {
                    var prev = list[list.Count - 1];
                    string prevSrc = prev.ContainsKey("source") ? Convert.ToString(prev["source"]) : "";
                    string curSrc = clone.ContainsKey("source") ? Convert.ToString(clone["source"]) : "";
                    if (!string.Equals(prevSrc, "sfx", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(prevSrc, curSrc, StringComparison.OrdinalIgnoreCase))
                    {
                        string prevFile = prev.ContainsKey("file") ? Convert.ToString(prev["file"]) : "";
                        string curFile = clone.ContainsKey("file") ? Convert.ToString(clone["file"]) : "";
                        string prevFx = prev.ContainsKey("fx") ? Convert.ToString(prev["fx"]).ToLowerInvariant() : "normal";
                        string curFx = clone.ContainsKey("fx") ? Convert.ToString(clone["fx"]).ToLowerInvariant() : "normal";

                        if (!string.IsNullOrEmpty(prevFile) &&
                            string.Equals(prevFile, curFile, StringComparison.OrdinalIgnoreCase) &&
                            prevFx == "normal" && curFx == "normal")
                        {
                            double prevEnd = prev.ContainsKey("end") ? Convert.ToDouble(prev["end"], CultureInfo.InvariantCulture) : -10.0;
                            double curStart = clone.ContainsKey("start") ? Convert.ToDouble(clone["start"], CultureInfo.InvariantCulture) : -20.0;
                            double curEnd = clone.ContainsKey("end") ? Convert.ToDouble(clone["end"], CultureInfo.InvariantCulture) : 0.0;

                            if (curStart >= prevEnd - 0.06 && (curStart - prevEnd) <= 0.36 && curEnd > prevEnd)
                            {
                                prev["end"] = curEnd;
                                prev["word"] = Convert.ToString(prev["word"]) + " " + Convert.ToString(clone["word"]);
                                continue;
                            }
                        }
                    }
                }
                list.Add(clone);
            }
            return list;
        }
    }

    // Grammar-Aware AI Out-of-Context Comedy Receipt Miner & 2-Homie Real-Voice Squad Beef Generator.
    // Separates @PERSON, @BODY, and @PLACE slots so every discovered sentence is 100% grammatically natural AND hilarious,
    // deduplicating to at most 1 top variant per blueprint and interleaving Sus Confessions, 1-Splice Surgeries, Self-Owns, and Squad Fights!
    public static class ComedyReceiptMiner
    {
        private static readonly HashSet<string> OpenerEndTransitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "like", "love", "want", "need", "saw", "hit", "blew", "fuck", "fucked", "kill", "killed",
            "touch", "grab", "eat", "ate", "suck", "hold", "push", "pull", "with"
        };

        private static readonly HashSet<string> BodyOrThingNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "beard", "head", "hole", "box", "sack", "balls", "butt", "ass", "feet", "mouth", "face", "chest", "hand", "hands"
        };

        private static readonly HashSet<string> PersonNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dad", "wife", "mom", "dude", "bro", "boy"
        };

        private static readonly HashSet<string> PlaceNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "gym", "smoke", "car", "gta", "bed", "room", "site", "bathroom", "shower", "mid", "banana", "palace", "heaven", "apps"
        };

        private static readonly HashSet<string> CsMapNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mirage", "inferno", "nuke", "dust", "anubis", "ancient", "vertigo", "overpass", "train", "mid", "banana", "palace", "heaven", "apps"
        };

        private static readonly HashSet<string> CsWeaponNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "awp", "deagle", "ak", "m4", "zeus", "knife", "flash", "smoke", "molly", "bomb", "kit", "shotgun", "pistol"
        };

        private static readonly HashSet<string> CsSiteNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "b", "mid", "ramp", "site"
        };

        private static readonly HashSet<string> FunnyAdjectives = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fat", "little", "stupid", "weird", "crazy", "blind", "low", "dirty", "big", "huge", "tiny", "wet", "hard"
        };

        private static readonly HashSet<string> FunnyVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "blew", "fuck", "fucked", "fucking", "hit", "kill", "trolling", "doing", "shut", "suck", "eat", "came", "push", "pull", "bounce"
        };

        // Grammar-checked blueprints: @PERSON (Tyler/Alex/Dad/Dude), @BODY (beard/head/balls/etc.), @PLACE (gym/smoke/car), @ADJ (fat/stupid/weird/crazy)
        private static readonly string[][] Blueprints = new string[][]
        {
            new string[] { "sus", "i", "blew", "@PERSON", "in", "the", "@PLACE" },
            new string[] { "sus", "i", "blew", "it", "on", "my", "stupid", "little", "@BODY" },
            new string[] { "sus", "i", "blew", "it", "on", "my", "@ADJ", "@BODY" },
            new string[] { "sus", "did", "you", "fuck", "with", "my", "little", "@BODY" },
            new string[] { "sus", "did", "you", "fuck", "@PERSON", "in", "the", "@PLACE" },
            new string[] { "sus", "i", "fucked", "it", "in", "a", "@PLACE" },
            new string[] { "sus", "i", "fucked", "it", "in", "the", "@PLACE" },
            new string[] { "sus", "do", "you", "like", "my", "@ADJ", "little", "@BODY" },
            new string[] { "sus", "do", "you", "like", "my", "@ADJ", "@PERSON" },
            new string[] { "sus", "what", "are", "you", "doing", "@PERSON", "you", "look", "so", "@ADJ" },
            new string[] { "sus", "dude", "you", "know", "what's", "crazy", "i", "blew", "@PERSON" },
            new string[] { "sus", "dude", "you", "know", "what's", "crazy", "you", "fucked", "it" },
            new string[] { "sus", "oh", "my", "god", "i", "blew", "it", "on", "@PERSON" },
            new string[] { "sus", "you", "can", "hit", "my", "little", "@BODY" },
            new string[] { "sus", "i", "saw", "@PERSON", "doing", "it", "in", "the", "@PLACE" },

            new string[] { "selfown", "i'm", "blind", "as", "fuck" },
            new string[] { "selfown", "yeah", "who's", "trolling", "i", "fucked", "it" },
            new string[] { "selfown", "is", "that", "why", "i", "blew", "the", "attack" },
            new string[] { "selfown", "yeah", "i", "blew", "the", "attack" },
            new string[] { "selfown", "oh", "my", "god", "i", "look", "so", "@ADJ" },
            new string[] { "selfown", "no", "way", "i'm", "blind" },
            new string[] { "selfown", "fuck", "i", "blew", "it" },

            // CS2-Native Out-of-Context Receipts
            new string[] { "sus", "i", "blew", "the", "@CSWEAPON" },
            new string[] { "sus", "i", "fucked", "my", "@CSWEAPON" },
            new string[] { "sus", "hit", "my", "@ADJ", "@CSWEAPON" },
            new string[] { "sus", "drop", "me", "the", "@CSWEAPON" },
            new string[] { "sus", "rush", "@CSSITE", "with", "my", "@BODY" },
            new string[] { "sus", "he's", "@ADJ", "in", "@CSMAP" },
            new string[] { "selfown", "i", "whiffed", "the", "@CSWEAPON" },
            new string[] { "selfown", "i'm", "blind", "in", "@CSMAP" },
            new string[] { "selfown", "i", "missed", "with", "the", "@CSWEAPON" },
            new string[] { "selfown", "no", "kit", "i", "blew", "it" },
            new string[] { "selfown", "why", "did", "i", "peek", "@CSMAP" },
            new string[] { "selfown", "stop", "baiting", "me", "@PERSON" }
        };

        public static Dictionary<string, object> MineReceipts(
            List<Dictionary<string, object>> analyzedClips,
            SquadSpeakerRegistry registry,
            string filterSpeakerId,
            string categoryFilter)
        {
            var wordPool = new Dictionary<string, List<Dictionary<string, object>>>(StringComparer.OrdinalIgnoreCase);
            var detectedPersons = new List<string>();
            var detectedBodies = new List<string>();
            var detectedPlaces = new List<string>();
            var detectedAdjs = new List<string>();
            var detectedCsMaps = new List<string>();
            var detectedCsWeapons = new List<string>();
            var detectedCsSites = new List<string>();

            var commonCapWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "i", "i'm", "it's", "it", "the", "and", "but", "what", "what's", "who's", "yeah", "no", "oh",
                "fuck", "fuck's", "damn", "dude", "bro", "like", "do", "did", "is", "that's", "you", "stupid", "shut", "gta", "dj",
                "just", "can", "are", "was", "were", "how", "why", "when", "where", "who", "this", "that", "all", "not", "so", "on", "in", "to", "my", "we", "he", "she", "they",
                "come", "coming", "let", "let's", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
                "holy", "god", "man", "wait", "stop", "rush", "flash", "smoke", "bomb", "plant", "defuse", "save", "drop", "nice", "good", "bad", "lag", "lagged", "whoever", "couldn't", "could", "would", "should", "maybe", "really", "actually", "literally", "because"
            };

            // Add real custom squad speaker names first!
            if (registry != null)
            {
                var snap = registry.GetSnapshot();
                var spList = snap.ContainsKey("speakers") ? (snap["speakers"] as List<Dictionary<string, object>>) : null;
                if (spList != null)
                {
                    foreach (var sp in spList)
                    {
                        string lbl = sp.ContainsKey("label") ? Convert.ToString(sp["label"]).Trim() : "";
                        string clLbl = DirtyBleepSelector.CleanAlphaWord(lbl);
                        if (!string.IsNullOrEmpty(clLbl) && !lbl.StartsWith("Homie #", StringComparison.OrdinalIgnoreCase) && !string.Equals(clLbl, "you", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!detectedPersons.Contains(clLbl)) detectedPersons.Add(clLbl);
                        }
                    }
                }
            }

            foreach (var clip in analyzedClips)
            {
                string file = clip.ContainsKey("file") ? Convert.ToString(clip["file"]) : "";
                string spkId = registry != null ? registry.GetClipSpeakerId(file) : "";
                if (!string.IsNullOrEmpty(filterSpeakerId) && filterSpeakerId != "all" &&
                    !string.Equals(spkId, filterSpeakerId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var words = clip.ContainsKey("words") ? (clip["words"] as List<Dictionary<string, object>>) : null;
                if (words == null) continue;

                for (int i = 0; i < words.Count; i++)
                {
                    var wd = words[i];
                    string rawW = wd.ContainsKey("word") ? Convert.ToString(wd["word"]) : "";
                    string clean = DirtyBleepSelector.CleanAlphaWord(rawW);
                    if (string.IsNullOrEmpty(clean)) continue;

                    var tokenEntry = new Dictionary<string, object>();
                    tokenEntry["source"] = clip.ContainsKey("source") ? clip["source"] : "autoclip";
                    tokenEntry["file"] = file;
                    tokenEntry["word"] = rawW;
                    tokenEntry["clean"] = clean;
                    tokenEntry["start"] = wd["start"];
                    tokenEntry["end"] = wd["end"];
                    tokenEntry["speakerId"] = spkId;
                    tokenEntry["wordIdx"] = i;

                    List<Dictionary<string, object>> bucket;
                    if (!wordPool.TryGetValue(clean, out bucket))
                    {
                        bucket = new List<Dictionary<string, object>>();
                        wordPool[clean] = bucket;
                    }
                    bucket.Add(tokenEntry);

                    if (BodyOrThingNouns.Contains(clean) && !detectedBodies.Contains(clean)) detectedBodies.Add(clean);
                    if (PlaceNouns.Contains(clean) && !detectedPlaces.Contains(clean)) detectedPlaces.Add(clean);
                    if (FunnyAdjectives.Contains(clean) && !detectedAdjs.Contains(clean)) detectedAdjs.Add(clean);
                    if (CsMapNouns.Contains(clean) && !detectedCsMaps.Contains(clean)) detectedCsMaps.Add(clean);
                    if (CsWeaponNouns.Contains(clean) && !detectedCsWeapons.Contains(clean)) detectedCsWeapons.Add(clean);
                    if (CsSiteNouns.Contains(clean) && !detectedCsSites.Contains(clean)) detectedCsSites.Add(clean);
                    // ONLY detect proper-name @PERSON from MID-SENTENCE capitalized words (never sentence-initial words like "Come"!)
                    string prevRaw = (i > 0) ? Convert.ToString(words[i - 1]["word"]) : ".";
                    bool prevEndedSentence = string.IsNullOrEmpty(prevRaw) || prevRaw.EndsWith(".") || prevRaw.EndsWith("?") || prevRaw.EndsWith("!");
                    if (i > 0 && !prevEndedSentence && rawW.Length >= 3 && char.IsUpper(rawW[0]) && !commonCapWords.Contains(clean) && !detectedPersons.Contains(clean))
                        detectedPersons.Add(clean);
                }
            }

            foreach (var pn in new string[] { "dad", "wife", "dude", "bro" })
                if (wordPool.ContainsKey(pn) && !detectedPersons.Contains(pn)) detectedPersons.Add(pn);

            string cat = (categoryFilter ?? "all").Trim().ToLowerInvariant();
            var susList = new List<Dictionary<string, object>>();
            var selfList = new List<Dictionary<string, object>>();
            var beefList = new List<Dictionary<string, object>>();
            var seenQuotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Blueprint Miner — keep ONLY the single highest-scoring variant per blueprint so every joke is unique!
            if (cat == "all" || cat == "sus" || cat == "selfown")
            {
                foreach (var bp in Blueprints)
                {
                    string bpCat = bp[0];
                    if (cat != "all" && cat != bpCat) continue;

                    var expandedVariants = ExpandBlueprintSlots(bp, detectedPersons, detectedAdjs, detectedBodies, detectedPlaces, detectedCsMaps, detectedCsWeapons, detectedCsSites);
                    Dictionary<string, object> bestForBp = null;
                    int bestBpScore = -1;

                    foreach (var tokens in expandedVariants)
                    {
                        var built = TryAssembleRealTokens(tokens, wordPool, registry);
                        if (built != null)
                        {
                            int sc = Convert.ToInt32(built["score"]);
                            if (sc > bestBpScore)
                            {
                                bestBpScore = sc;
                                bestForBp = built;
                            }
                        }
                    }

                    if (bestForBp != null)
                    {
                        string qKey = Convert.ToString(bestForBp["quote"]).ToLowerInvariant();
                        if (!seenQuotes.Contains(qKey))
                        {
                            seenQuotes.Add(qKey);
                            bestForBp["category"] = bpCat;
                            if (bpCat == "selfown") selfList.Add(bestForBp);
                            else susList.Add(bestForBp);
                        }
                    }
                }
            }

            // 2. Contiguous 1-Splice Natural Chunk Surgeries
            if (cat == "all" || cat == "sus")
            {
                foreach (var sg in MineContiguousChunkSurgeries(analyzedClips, registry, filterSpeakerId))
                {
                    string qKey = Convert.ToString(sg["quote"]).ToLowerInvariant();
                    if (!seenQuotes.Contains(qKey))
                    {
                        seenQuotes.Add(qKey);
                        susList.Add(sg);
                    }
                }
            }

            // 3. Fake 2-Homie Real-Voice Squad Fights
            if ((cat == "all" || cat == "beef") && (string.IsNullOrEmpty(filterSpeakerId) || filterSpeakerId == "all"))
            {
                foreach (var bf in MineTwoHomieBeefs(analyzedClips, registry))
                {
                    string qKey = Convert.ToString(bf["quote"]).ToLowerInvariant();
                    if (!seenQuotes.Contains(qKey))
                    {
                        seenQuotes.Add(qKey);
                        beefList.Add(bf);
                    }
                }
            }

            Comparison<Dictionary<string, object>> byScore = delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                int sa = Convert.ToInt32(a["score"]), sb = Convert.ToInt32(b["score"]);
                if (sb != sa) return sb.CompareTo(sa);
                return Convert.ToInt32(a["splices"]).CompareTo(Convert.ToInt32(b["splices"]));
            };
            susList.Sort(byScore);
            selfList.Sort(byScore);
            beefList.Sort(byScore);

            // Balanced showcase when category == "all": top Sus Confessions + top Fake Squad Fights + top Self-Owns!
            var finalReceipts = new List<Dictionary<string, object>>();
            if (cat == "beef") finalReceipts.AddRange(beefList.Take(12));
            else if (cat == "selfown") finalReceipts.AddRange(selfList.Take(12));
            else if (cat == "sus") finalReceipts.AddRange(susList.Take(12));
            else
            {
                finalReceipts.AddRange(susList.Take(7));
                finalReceipts.AddRange(beefList.Take(4));
                finalReceipts.AddRange(selfList.Take(3));
                finalReceipts.Sort(byScore);
            }

            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["count"] = finalReceipts.Count;
            res["receipts"] = finalReceipts;
            return res;
        }

        private static List<string[]> ExpandBlueprintSlots(
            string[] bp,
            List<string> persons,
            List<string> adjs,
            List<string> bodies,
            List<string> places,
            List<string> csMaps,
            List<string> csWeapons,
            List<string> csSites)
        {
            var results = new List<string[]>();
            var baseToks = new string[bp.Length - 1];
            Array.Copy(bp, 1, baseToks, 0, baseToks.Length);

            var current = new List<string[]> { baseToks };
            for (int pos = 0; pos < baseToks.Length; pos++)
            {
                string slot = baseToks[pos];
                List<string> choices = null;
                if (slot == "@PERSON") choices = persons.Take(4).ToList();
                else if (slot == "@ADJ") choices = adjs.Take(4).ToList();
                else if (slot == "@BODY") choices = bodies.Take(4).ToList();
                else if (slot == "@PLACE") choices = places.Take(3).ToList();
                else if (slot == "@CSMAP") choices = csMaps.Take(4).ToList();
                else if (slot == "@CSWEAPON") choices = csWeapons.Take(4).ToList();
                else if (slot == "@CSSITE") choices = csSites.Take(3).ToList();

                if (choices != null)
                {
                    if (choices.Count == 0) return results;
                    var next = new List<string[]>();
                    foreach (var curArr in current)
                    {
                        foreach (var ch in choices)
                        {
                            var copy = (string[])curArr.Clone();
                            copy[pos] = ch;
                            next.Add(copy);
                            if (next.Count >= 16) break;
                        }
                        if (next.Count >= 16) break;
                    }
                    current = next;
                }
            }
            return current;
        }

        private static Dictionary<string, object> TryAssembleRealTokens(
            string[] tokens,
            Dictionary<string, List<Dictionary<string, object>>> wordPool,
            SquadSpeakerRegistry registry)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (!wordPool.ContainsKey(tokens[i])) return null;
            }

            string preferredSpeaker = "";
            var speakerVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tokens.Length; i++)
            {
                foreach (var tk in wordPool[tokens[i]])
                {
                    string sid = Convert.ToString(tk["speakerId"]);
                    if (!string.IsNullOrEmpty(sid))
                        speakerVotes[sid] = (speakerVotes.ContainsKey(sid) ? speakerVotes[sid] : 0) + 1;
                }
            }
            int bestVotes = 0;
            foreach (var kv in speakerVotes) if (kv.Value > bestVotes) { bestVotes = kv.Value; preferredSpeaker = kv.Key; }

            var rawArr = new ArrayList();
            var usedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedSpeakers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string prevFile = "";
            int prevWordIdx = -99;

            for (int i = 0; i < tokens.Length; i++)
            {
                var cands = wordPool[tokens[i]];
                Dictionary<string, object> best = cands[0];
                int bestRank = -999;

                foreach (var c in cands)
                {
                    int r = 0;
                    string cf = Convert.ToString(c["file"]);
                    int cIdx = Convert.ToInt32(c["wordIdx"]);
                    string cSpk = Convert.ToString(c["speakerId"]);

                    if (cf == prevFile && cIdx == prevWordIdx + 1) r += 100;
                    if (i + 1 < tokens.Length)
                    {
                        foreach (var nxt in wordPool[tokens[i + 1]])
                        {
                            if (Convert.ToString(nxt["file"]) == cf && Convert.ToInt32(nxt["wordIdx"]) == cIdx + 1)
                            {
                                r += 75;
                                break;
                            }
                        }
                    }
                    if (!string.IsNullOrEmpty(preferredSpeaker) && cSpk == preferredSpeaker) r += 28;
                    if (r > bestRank) { bestRank = r; best = c; }
                }

                prevFile = Convert.ToString(best["file"]);
                prevWordIdx = Convert.ToInt32(best["wordIdx"]);
                usedFiles.Add(prevFile);
                string sp = Convert.ToString(best["speakerId"]);
                if (!string.IsNullOrEmpty(sp)) usedSpeakers.Add(sp);

                var piece = new Dictionary<string, object>();
                piece["source"] = best["source"];
                piece["file"] = best["file"];
                piece["word"] = best["word"];
                piece["clean"] = best["clean"];
                piece["start"] = best["start"];
                piece["end"] = best["end"];
                piece["fx"] = "normal";
                rawArr.Add(piece);
            }

            var coalesced = ContiguousPhraseCoalescer.Coalesce(rawArr);
            if (usedFiles.Count < 2 && coalesced.Count < 2) return null;

            // STRICT SAME-SPEAKER LOCK & ANTI-RANSOM-NOTE GUARD:
            // Never combine 2-4 different people's voices inside one sentence (sounds horrible!),
            // and never emit choppy >2-splice Frankenstein word salads!
            if (usedSpeakers.Count != 1) return null;
            int splices = Math.Max(1, coalesced.Count - 1);
            if (splices > 2) return null;
            int savedSplices = tokens.Length - coalesced.Count;
            int comedyScore = 62 + Math.Min(22, savedSplices * 7) - Math.Max(0, (splices - 2) * 3);
            if (usedSpeakers.Count == 1) comedyScore += 13;
            foreach (var t in tokens)
            {
                if (FunnyVerbs.Contains(t)) comedyScore += 4;
                if (BodyOrThingNouns.Contains(t) || PersonNouns.Contains(t)) comedyScore += 5;
            }
            comedyScore = Math.Max(60, Math.Min(99, comedyScore));

            string spkBadge = "Squad Mashup";
            if (usedSpeakers.Count == 1 && registry != null)
            {
                string onlySpk = usedSpeakers.First();
                string lbl = registry.GetSpeakerLabel(onlySpk);
                if (!string.IsNullOrEmpty(lbl)) spkBadge = lbl + " (100% Same Voice)";
            }

            var displayWords = new List<string>();
            foreach (var c in coalesced) displayWords.Add(Convert.ToString(c["word"]));

            var entry = new Dictionary<string, object>();
            entry["quote"] = string.Join(" ", displayWords.ToArray());
            entry["speakerBadge"] = spkBadge;
            entry["splices"] = splices;
            entry["score"] = comedyScore;
            entry["pieces"] = coalesced;
            return entry;
        }

        private static List<Dictionary<string, object>> MineContiguousChunkSurgeries(
            List<Dictionary<string, object>> analyzedClips,
            SquadSpeakerRegistry registry,
            string filterSpeakerId)
        {
            var openers = new List<Dictionary<string, object>>();
            var closers = new List<Dictionary<string, object>>();

            foreach (var clip in analyzedClips)
            {
                string file = clip.ContainsKey("file") ? Convert.ToString(clip["file"]) : "";
                string spkId = registry != null ? registry.GetClipSpeakerId(file) : "";
                if (!string.IsNullOrEmpty(filterSpeakerId) && filterSpeakerId != "all" &&
                    !string.Equals(spkId, filterSpeakerId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var words = clip.ContainsKey("words") ? (clip["words"] as List<Dictionary<string, object>>) : null;
                if (words == null || words.Count < 3) continue;

                int maxOpenLen = Math.Min(5, words.Count - 1);
                for (int len = 3; len <= maxOpenLen; len++)
                {
                    string lastClean = DirtyBleepSelector.CleanAlphaWord(Convert.ToString(words[len - 1]["word"]));
                    string prevClean = DirtyBleepSelector.CleanAlphaWord(Convert.ToString(words[len - 2]["word"]));
                    // Exclude idioms like "shut the fuck" / "what the fuck" where "fuck" is not a transitive verb!
                    if (lastClean == "fuck" && prevClean == "the") continue;
                    if (OpenerEndTransitive.Contains(lastClean))
                    {
                        var wTexts = new List<string>();
                        for (int k = 0; k < len; k++) wTexts.Add(Convert.ToString(words[k]["word"]));
                        openers.Add(new Dictionary<string, object>
                        {
                            { "source", clip.ContainsKey("source") ? clip["source"] : "autoclip" },
                            { "file", file }, { "speakerId", spkId },
                            { "text", string.Join(" ", wTexts.ToArray()) }, { "lastClean", lastClean },
                            { "start", words[0]["start"] }, { "end", words[len - 1]["end"] }
                        });
                    }
                }

                // Extract 2..4-word noun-phrase closers starting with my/the/a/stupid/fat/little
                var validCloserStarts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "my", "the", "a", "your", "his", "stupid", "little", "fat" };
                for (int sIdx = 0; sIdx <= words.Count - 2; sIdx++)
                {
                    string firstClean = DirtyBleepSelector.CleanAlphaWord(Convert.ToString(words[sIdx]["word"]));
                    if (!validCloserStarts.Contains(firstClean)) continue;
                    for (int len = 2; len <= Math.Min(4, words.Count - sIdx); len++)
                    {
                        string endClean = DirtyBleepSelector.CleanAlphaWord(Convert.ToString(words[sIdx + len - 1]["word"]));
                        if (!BodyOrThingNouns.Contains(endClean) && !PersonNouns.Contains(endClean) && !PlaceNouns.Contains(endClean))
                            continue;
                        var wTexts = new List<string>();
                        for (int k = sIdx; k < sIdx + len; k++) wTexts.Add(Convert.ToString(words[k]["word"]));
                        closers.Add(new Dictionary<string, object>
                        {
                            { "source", clip.ContainsKey("source") ? clip["source"] : "autoclip" },
                            { "file", file }, { "speakerId", spkId },
                            { "text", string.Join(" ", wTexts.ToArray()) },
                            { "start", words[sIdx]["start"] }, { "end", words[sIdx + len - 1]["end"] }
                        });
                    }
                }
            }

            var outList = new List<Dictionary<string, object>>();
            var usedOpeners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var op in openers)
            {
                string opFile = Convert.ToString(op["file"]);
                string opText = Convert.ToString(op["text"]);
                if (usedOpeners.Contains(opText)) continue;
                string opSpk = Convert.ToString(op["speakerId"]);

                foreach (var cl in closers)
                {
                    string clFile = Convert.ToString(cl["file"]);
                    if (opFile == clFile) continue;

                    string clSpk = Convert.ToString(cl["speakerId"]);
                    // STRICT SAME-SPEAKER LOCK: never glue Homie A's opener onto Homie B's closer!
                    if (string.IsNullOrEmpty(opSpk) || string.IsNullOrEmpty(clSpk) || !string.Equals(opSpk, clSpk, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool sameSpk = true;
                    int sc = 88 + 10;

                    var p1 = new Dictionary<string, object>
                    {
                        { "source", op["source"] }, { "file", opFile }, { "word", opText },
                        { "start", op["start"] }, { "end", op["end"] }, { "fx", "normal" }
                    };
                    var p2 = new Dictionary<string, object>
                    {
                        { "source", cl["source"] }, { "file", clFile }, { "word", cl["text"] },
                        { "start", cl["start"] }, { "end", cl["end"] }, { "fx", "normal" }
                    };

                    string badge = (sameSpk && registry != null)
                        ? (registry.GetSpeakerLabel(opSpk) + " (1-Splice Surgery)")
                        : "1-Splice Natural Surgery";

                    outList.Add(new Dictionary<string, object>
                    {
                        { "category", "sus" },
                        { "quote", opText + " " + Convert.ToString(cl["text"]) },
                        { "speakerBadge", badge },
                        { "splices", 1 },
                        { "score", Math.Min(98, sc) },
                        { "pieces", new List<Dictionary<string, object>> { p1, p2 } }
                    });
                    usedOpeners.Add(opText);
                    break; // 1 best closer per unique opener for maximum joke variety!
                }
                if (outList.Count >= 6) break;
            }
            return outList;
        }

        private static List<Dictionary<string, object>> MineTwoHomieBeefs(
            List<Dictionary<string, object>> analyzedClips,
            SquadSpeakerRegistry registry)
        {
            var outList = new List<Dictionary<string, object>>();
            if (registry == null) return outList;

            var setups = new List<Dictionary<string, object>>();
            var replies = new List<Dictionary<string, object>>();

            foreach (var clip in analyzedClips)
            {
                string file = clip.ContainsKey("file") ? Convert.ToString(clip["file"]) : "";
                string spkId = clip.ContainsKey("speakerId") && !string.IsNullOrEmpty(Convert.ToString(clip["speakerId"]))
                    ? Convert.ToString(clip["speakerId"])
                    : registry.GetClipSpeakerId(file);
                if (string.IsNullOrEmpty(spkId)) continue;
                string txt = (clip.ContainsKey("text") ? Convert.ToString(clip["text"]) : "").Trim();
                double dur = clip.ContainsKey("durSec") ? Convert.ToDouble(clip["durSec"], CultureInfo.InvariantCulture) : 0.0;
                if (dur < 0.65 || dur > 4.8 || string.IsNullOrWhiteSpace(txt) || txt.Length < 4) continue;

                string low = txt.ToLowerInvariant();
                bool isQuestion = low.Contains("?") || low.StartsWith("did ") || low.StartsWith("who") || low.StartsWith("why ") || low.StartsWith("what ") || low.StartsWith("where ");
                bool isSetupClaim = isQuestion || low.Contains("ranked") || low.Contains("blind") || low.Contains("ladder") || low.Contains("molly") ||
                                    low.Contains("soundboard") || low.Contains("crazy") || low.Contains("flash") || low.Contains("smoke") ||
                                    low.Contains("lag") || low.Contains("low") || low.Contains("one hp") || txt.Split(' ').Length >= 4;
                bool isPunchReply = low.Contains("shut") || low.Contains("fuck") || low.Contains("holy shit") || low.Contains("not sure") ||
                                    low.Contains("what?") || low.Contains("crazy") || low.Contains("no way") || low.Contains("no shot") ||
                                    low.Contains("blew it") || low.Contains("my god") || low.Contains("let's go") || low.Contains("yeah") ||
                                    low.Contains("bro") || low.Contains("no,") || low.Contains("trolling");

                if (isSetupClaim) setups.Add(clip);
                if (isPunchReply) replies.Add(clip);
            }

            var usedReplies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedSetups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Rank pairs: Question -> Deadpan/Shock reply scores highest (sounds 100% like a real Discord conversation!)
            var scoredPairs = new List<KeyValuePair<int, Dictionary<string, object>>>();
            foreach (var j in setups)
            {
                string jf = Convert.ToString(j["file"]);
                string jSpk = j.ContainsKey("speakerId") && !string.IsNullOrEmpty(Convert.ToString(j["speakerId"]))
                    ? Convert.ToString(j["speakerId"]) : registry.GetClipSpeakerId(jf);
                string jTxt = Convert.ToString(j["text"]).Trim();
                string jLow = jTxt.ToLowerInvariant();
                double jDur = Convert.ToDouble(j["durSec"], CultureInfo.InvariantCulture);

                foreach (var s in replies)
                {
                    string sf = Convert.ToString(s["file"]);
                    string sSpk = s.ContainsKey("speakerId") && !string.IsNullOrEmpty(Convert.ToString(s["speakerId"]))
                        ? Convert.ToString(s["speakerId"]) : registry.GetClipSpeakerId(sf);
                    if (string.Equals(jf, sf, StringComparison.OrdinalIgnoreCase) || string.Equals(jSpk, sSpk, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string sTxt = Convert.ToString(s["text"]).Trim();
                    string sLow = sTxt.ToLowerInvariant();
                    double sDur = Convert.ToDouble(s["durSec"], CultureInfo.InvariantCulture);

                    int sc = 80;
                    if (jLow.Contains("?") && (sLow.Contains("not sure") || sLow.Contains("fuck") || sLow.Contains("what?") || sLow.Contains("crazy") || sLow.Contains("yeah")))
                        sc += 16;
                    else if (jLow.Contains("crazy") && sLow.Contains("crazy"))
                        sc += 14;
                    else if ((jLow.Contains("ranked") || jLow.Contains("molly") || jLow.Contains("soundboard")) && (sLow.Contains("fuck") || sLow.Contains("holy shit") || sLow.Contains("let's go")))
                        sc += 13;
                    else if (sLow.Contains("shut") || sLow.Contains("what the fuck") || sLow.Contains("holy shit"))
                        sc += 10;
                    if (sDur >= 0.7 && sDur <= 2.9) sc += 4;

                    string lblA = registry.GetSpeakerLabel(jSpk);
                    string lblB = registry.GetSpeakerLabel(sSpk);
                    if (string.IsNullOrEmpty(lblA)) lblA = jSpk;
                    if (string.IsNullOrEmpty(lblB)) lblB = sSpk;

                    var p1 = new Dictionary<string, object>
                    {
                        { "source", j.ContainsKey("source") ? j["source"] : "autoclip" }, { "file", jf }, { "word", jTxt },
                        { "start", 0.02 }, { "end", Math.Max(0.4, jDur - 0.02) }, { "fx", "normal" }
                    };
                    var pPause = new Dictionary<string, object>
                    {
                        { "source", "sfx" }, { "sfx", "pause" }, { "word", "[PAUSE]" }
                    };
                    var p2 = new Dictionary<string, object>
                    {
                        { "source", s.ContainsKey("source") ? s["source"] : "autoclip" }, { "file", sf }, { "word", sTxt },
                        { "start", 0.02 }, { "end", Math.Max(0.4, sDur - 0.02) }, { "fx", "normal" }
                    };

                    var item = new Dictionary<string, object>
                    {
                        { "category", "beef" },
                        { "quote", string.Format("[{0}] \"{1}\"  ->  [{2}] \"{3}\"", lblA, jTxt, lblB, sTxt) },
                        { "speakerBadge", string.Format("Real-Voice Convo ({0} -> {1})", lblA, lblB) },
                        { "splices", 1 },
                        { "score", Math.Min(99, sc) },
                        { "pieces", new List<Dictionary<string, object>> { p1, pPause, p2 } },
                        { "_jf", jf }, { "_sf", sf }
                    };
                    scoredPairs.Add(new KeyValuePair<int, Dictionary<string, object>>(sc, item));
                }
            }

            scoredPairs.Sort(delegate(KeyValuePair<int, Dictionary<string, object>> a, KeyValuePair<int, Dictionary<string, object>> b) { return b.Key.CompareTo(a.Key); });
            foreach (var kv in scoredPairs)
            {
                string jf = Convert.ToString(kv.Value["_jf"]);
                string sf = Convert.ToString(kv.Value["_sf"]);
                if (usedSetups.Contains(jf) || usedReplies.Contains(sf)) continue;
                usedSetups.Add(jf); usedReplies.Add(sf);
                kv.Value.Remove("_jf"); kv.Value.Remove("_sf");
                outList.Add(kv.Value);
                if (outList.Count >= 8) break;
            }
            return outList;
        }
    }
}
