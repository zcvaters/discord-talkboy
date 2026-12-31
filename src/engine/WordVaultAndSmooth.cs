using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DiscordTalkboy
{
    // Persists real captured spoken clips + Parakeet word-level timestamps + WeSpeaker CAM++ speaker IDs
    // beyond the 25-clip rolling Auto-Clips inbox so the Word Vault, Receipt Miner, and Real-Voice Clapbacks
    // build a rich, permanent, strictly real-voice dictionary (ZERO voice cloning, 100% local, per-speaker wipeable).
    public class WordVaultStore
    {
        private readonly string _vaultDir;
        private readonly string _indexPath;
        private readonly object _lock = new object();
        private readonly List<Dictionary<string, object>> _entries = new List<Dictionary<string, object>>();

        public int MaxClips = 300;
        public long MaxTotalBytes = 180L * 1024L * 1024L; // 180 MB safety cap

        public WordVaultStore(string vaultDir, string indexPath)
        {
            _vaultDir = vaultDir;
            _indexPath = indexPath;
            Directory.CreateDirectory(_vaultDir);
            Load();
        }

        public string VaultDir { get { return _vaultDir; } }

        private void Load()
        {
            lock (_lock)
            {
                _entries.Clear();
                if (!File.Exists(_indexPath)) return;
                try
                {
                    string raw = File.ReadAllText(_indexPath, Encoding.UTF8);
                    if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
                    var list = JsonHelper.Deserialize<List<Dictionary<string, object>>>(raw);
                    if (list == null) return;
                    foreach (var item in list)
                    {
                        string fn = item.ContainsKey("file") ? Path.GetFileName(Convert.ToString(item["file"])) : "";
                        if (!string.IsNullOrEmpty(fn) && File.Exists(Path.Combine(_vaultDir, fn)))
                        {
                            item["file"] = fn;
                            _entries.Add(item);
                        }
                    }
                }
                catch { }
            }
        }

        private void SaveLocked()
        {
            try
            {
                string tmp = _indexPath + ".tmp";
                File.WriteAllText(tmp, JsonHelper.Serialize(_entries), new UTF8Encoding(false));
                File.Copy(tmp, _indexPath, true);
                try { File.Delete(tmp); } catch { }
            }
            catch { }
        }

        public bool ContainsFile(string fileName)
        {
            string safe = Path.GetFileName(fileName ?? "");
            if (string.IsNullOrEmpty(safe)) return false;
            lock (_lock)
            {
                return _entries.Any(e => string.Equals(Convert.ToString(e["file"]), safe, StringComparison.OrdinalIgnoreCase));
            }
        }

        // Archives a real captured clip + its word-level timestamps into the persistent Word Vault.
        // Enforces MaxClips and MaxTotalBytes cleanly by evicting oldest clips first.
        public bool ArchiveClip(
            string srcFullPath,
            string fileName,
            string speakerId,
            string origin,
            string text,
            double durSec,
            double peak,
            int score,
            string gameBadge,
            List<Dictionary<string, object>> words)
        {
            if (string.IsNullOrEmpty(srcFullPath) || !File.Exists(srcFullPath)) return false;
            if (words == null || words.Count == 0) return false; // only vault verbal clips with real words!

            string safe = Path.GetFileName(fileName ?? Path.GetFileName(srcFullPath));
            if (string.IsNullOrEmpty(safe)) return false;

            string dstPath = Path.Combine(_vaultDir, safe);
            lock (_lock)
            {
                if (_entries.Any(e => string.Equals(Convert.ToString(e["file"]), safe, StringComparison.OrdinalIgnoreCase)))
                    return false;

                try
                {
                    if (!string.Equals(Path.GetFullPath(srcFullPath), Path.GetFullPath(dstPath), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(srcFullPath, dstPath, true);
                    }
                }
                catch { return false; }

                long byteLen = 0;
                try { byteLen = new FileInfo(dstPath).Length; } catch { }

                // Store compact normalized word list
                var cleanWords = new List<Dictionary<string, object>>();
                foreach (var wd in words)
                {
                    if (wd == null || !wd.ContainsKey("word")) continue;
                    string rawW = Convert.ToString(wd["word"]).Trim();
                    string cl = DirtyBleepSelector.CleanAlphaWord(rawW);
                    if (string.IsNullOrEmpty(cl)) continue;
                    double ws = wd.ContainsKey("start") ? Convert.ToDouble(wd["start"], CultureInfo.InvariantCulture) : 0.0;
                    double we = wd.ContainsKey("end") ? Convert.ToDouble(wd["end"], CultureInfo.InvariantCulture) : 0.0;
                    if (we <= ws + 0.02) continue;

                    var entryW = new Dictionary<string, object>();
                    entryW["word"] = rawW;
                    entryW["clean"] = cl;
                    entryW["start"] = Math.Round(ws, 3);
                    entryW["end"] = Math.Round(we, 3);
                    cleanWords.Add(entryW);
                }

                if (cleanWords.Count == 0)
                {
                    try { File.Delete(dstPath); } catch { }
                    return false;
                }

                var rec = new Dictionary<string, object>();
                rec["file"] = safe;
                rec["source"] = "vault";
                rec["speakerId"] = speakerId ?? "";
                rec["origin"] = origin ?? "discord";
                rec["text"] = (text ?? "").Trim();
                rec["durSec"] = Math.Round(durSec, 2);
                rec["peak"] = Math.Round(peak, 2);
                rec["score"] = score;
                rec["game"] = gameBadge ?? "";
                rec["bytes"] = byteLen;
                rec["savedUtc"] = DateTime.UtcNow.ToString("o");
                rec["words"] = cleanWords;

                _entries.Insert(0, rec);
                EnforceCapsLocked();
                SaveLocked();
                return true;
            }
        }

        public void UpdateSpeakerId(string fileName, string speakerId)
        {
            string safe = Path.GetFileName(fileName ?? "");
            if (string.IsNullOrEmpty(safe)) return;
            lock (_lock)
            {
                bool changed = false;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (string.Equals(Convert.ToString(_entries[i]["file"]), safe, StringComparison.OrdinalIgnoreCase))
                    {
                        _entries[i]["speakerId"] = speakerId ?? "";
                        changed = true;
                        break;
                    }
                }
                if (changed) SaveLocked();
            }
        }

        private void EnforceCapsLocked()
        {
            while (_entries.Count > MaxClips)
            {
                RemoveAtLocked(_entries.Count - 1);
            }
            long total = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].ContainsKey("bytes"))
                    total += Convert.ToInt64(_entries[i]["bytes"], CultureInfo.InvariantCulture);
            }
            while (total > MaxTotalBytes && _entries.Count > 10)
            {
                var last = _entries[_entries.Count - 1];
                if (last.ContainsKey("bytes"))
                    total -= Convert.ToInt64(last["bytes"], CultureInfo.InvariantCulture);
                RemoveAtLocked(_entries.Count - 1);
            }
        }

        private void RemoveAtLocked(int idx)
        {
            try
            {
                string fn = Path.GetFileName(Convert.ToString(_entries[idx]["file"]));
                if (!string.IsNullOrEmpty(fn))
                {
                    string full = Path.Combine(_vaultDir, fn);
                    if (File.Exists(full)) File.Delete(full);
                }
            }
            catch { }
            _entries.RemoveAt(idx);
        }

        public int WipeSpeaker(string speakerId)
        {
            int removed = 0;
            lock (_lock)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    string sid = _entries[i].ContainsKey("speakerId") ? Convert.ToString(_entries[i]["speakerId"]) : "";
                    if (string.Equals(sid, speakerId, StringComparison.OrdinalIgnoreCase))
                    {
                        RemoveAtLocked(i);
                        removed++;
                    }
                }
                if (removed > 0) SaveLocked();
            }
            return removed;
        }

        public int ClearAll()
        {
            int removed;
            lock (_lock)
            {
                removed = _entries.Count;
                for (int i = _entries.Count - 1; i >= 0; i--) RemoveAtLocked(i);
                SaveLocked();
            }
            return removed;
        }

        public List<Dictionary<string, object>> GetAnalyzedClips(int maxCount, string speakerFilter)
        {
            var res = new List<Dictionary<string, object>>();
            string spkF = (speakerFilter ?? "all").Trim();
            lock (_lock)
            {
                for (int i = 0; i < _entries.Count && res.Count < maxCount; i++)
                {
                    var e = _entries[i];
                    string sid = e.ContainsKey("speakerId") ? Convert.ToString(e["speakerId"]) : "";
                    if (!string.IsNullOrEmpty(spkF) && !string.Equals(spkF, "all", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(sid, spkF, StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    var clone = new Dictionary<string, object>();
                    clone["ok"] = true;
                    clone["source"] = "vault";
                    clone["file"] = e["file"];
                    clone["speakerId"] = sid;
                    clone["label"] = e.ContainsKey("text") ? Convert.ToString(e["text"]) : Convert.ToString(e["file"]);
                    clone["text"] = e.ContainsKey("text") ? Convert.ToString(e["text"]) : "";
                    clone["durSec"] = e.ContainsKey("durSec") ? e["durSec"] : 1.0;
                    clone["score"] = e.ContainsKey("score") ? e["score"] : 70;
                    clone["words"] = e.ContainsKey("words") ? CloneWordList(e["words"]) : new List<Dictionary<string, object>>();
                    res.Add(clone);
                }
            }
            return res;
        }

        public List<Dictionary<string, object>> GetClapbackCandidates(int maxCount)
        {
            var res = new List<Dictionary<string, object>>();
            lock (_lock)
            {
                for (int i = 0; i < _entries.Count && res.Count < maxCount; i++)
                {
                    var e = _entries[i];
                    var d = new Dictionary<string, object>();
                    d["source"] = "vault";
                    d["file"] = e["file"];
                    d["quote"] = e.ContainsKey("text") ? Convert.ToString(e["text"]) : "";
                    d["durSec"] = e.ContainsKey("durSec") ? e["durSec"] : 2.0;
                    d["score"] = e.ContainsKey("score") ? e["score"] : 70;
                    d["speakerId"] = e.ContainsKey("speakerId") ? Convert.ToString(e["speakerId"]) : "";
                    res.Add(d);
                }
            }
            return res;
        }

        public Dictionary<string, object> GetStatsSnapshot(SquadSpeakerRegistry registry)
        {
            lock (_lock)
            {
                long totalBytes = 0;
                int totalWords = 0;
                var uniqueWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var spkClips = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var spkWords = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    if (e.ContainsKey("bytes")) totalBytes += Convert.ToInt64(e["bytes"], CultureInfo.InvariantCulture);
                    string sid = e.ContainsKey("speakerId") ? Convert.ToString(e["speakerId"]) : "unknown";
                    if (string.IsNullOrEmpty(sid)) sid = "unknown";
                    spkClips[sid] = (spkClips.ContainsKey(sid) ? spkClips[sid] : 0) + 1;

                    var wl = CloneWordList(e.ContainsKey("words") ? e["words"] : null);
                    totalWords += wl.Count;
                    spkWords[sid] = (spkWords.ContainsKey(sid) ? spkWords[sid] : 0) + wl.Count;
                    foreach (var w in wl)
                    {
                        string cl = w.ContainsKey("clean") ? Convert.ToString(w["clean"]) : "";
                        if (!string.IsNullOrEmpty(cl)) uniqueWords.Add(cl);
                    }
                }

                var bySpeaker = new List<Dictionary<string, object>>();
                foreach (var kv in spkClips.OrderByDescending(x => spkWords.ContainsKey(x.Key) ? spkWords[x.Key] : 0))
                {
                    string lbl = (registry != null && kv.Key != "unknown") ? registry.GetSpeakerLabel(kv.Key) : "Unassigned";
                    if (string.IsNullOrEmpty(lbl)) lbl = kv.Key;
                    var sd = new Dictionary<string, object>();
                    sd["speakerId"] = kv.Key;
                    sd["label"] = lbl;
                    sd["clips"] = kv.Value;
                    sd["words"] = spkWords.ContainsKey(kv.Key) ? spkWords[kv.Key] : 0;
                    bySpeaker.Add(sd);
                }

                var d = new Dictionary<string, object>();
                d["ok"] = true;
                d["clipCount"] = _entries.Count;
                d["totalWords"] = totalWords;
                d["uniqueWords"] = uniqueWords.Count;
                d["sizeMb"] = Math.Round(totalBytes / (1024.0 * 1024.0), 2);
                d["maxClips"] = MaxClips;
                d["maxSizeMb"] = Math.Round(MaxTotalBytes / (1024.0 * 1024.0), 0);
                d["speakers"] = bySpeaker;
                return d;
            }
        }

        private static List<Dictionary<string, object>> CloneWordList(object raw)
        {
            var outList = new List<Dictionary<string, object>>();
            var typed = raw as List<Dictionary<string, object>>;
            if (typed != null)
            {
                foreach (var w in typed) outList.Add(new Dictionary<string, object>(w));
                return outList;
            }
            var arr = raw as System.Collections.ArrayList;
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    var d = item as Dictionary<string, object>;
                    if (d != null) outList.Add(new Dictionary<string, object>(d));
                }
            }
            return outList;
        }
    }

    public class SmoothSpeakResult
    {
        public float[] Audio;
        public string CleanText;
        public int RemovedFillers;
        public int RemovedStutters;
        public int TightenedGaps;
        public double OriginalSec;
        public double CleanSec;
    }

    // Real-Voice Speech Fluency Polisher (Smooth-Speak):
    // Uses Parakeet word-level timestamps to cleanly cut hesitation fillers ("uh", "um", "erm"),
    // repeated stuttered words ("I I want" -> "I want", "the the bomb" -> "the bomb"),
    // and awkward long dead-air speech blocks (>260ms -> crisp ~110ms) with raised-cosine crossfades
    // + RMS loudness leveling. Preserves 100% of the speaker's real voice — zero cloning!
    public static class SmoothSpeakProcessor
    {
        private const int SR = 48000;

        private static readonly HashSet<string> FillerWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "uh", "uhh", "uhhh", "um", "umm", "ummm", "er", "err", "erm", "hm", "hmm", "hmmm", "ah", "ahh"
        };

        public static SmoothSpeakResult Process(float[] stereo48k, List<Dictionary<string, object>> words, string fallbackText = "")
        {
            var res = new SmoothSpeakResult();
            if (stereo48k == null || stereo48k.Length < 2400)
            {
                res.Audio = stereo48k ?? new float[0];
                res.CleanText = fallbackText ?? "";
                return res;
            }

            int totalF = stereo48k.Length / 2;
            res.OriginalSec = Math.Round(totalF / (double)SR, 2);

            if (words == null || words.Count == 0)
            {
                float[] trimmed = TalkboyDsp.AutoTrimSilence(stereo48k, 0.015f);
                LevelRms(trimmed, 0.16f);
                res.Audio = trimmed;
                res.CleanText = fallbackText ?? "";
                res.CleanSec = Math.Round((trimmed.Length / 2.0) / SR, 2);
                return res;
            }

            // 1. Identify kept real word segments (drop hesitation fillers & immediate repeated stutters)
            var keepSpans = new List<double[]>(); // [startSec, endSec]
            var keepTexts = new List<string>();
            string prevClean = "";
            double prevEnd = -10.0;

            for (int i = 0; i < words.Count; i++)
            {
                var wd = words[i];
                if (wd == null || !wd.ContainsKey("word")) continue;
                string rawW = Convert.ToString(wd["word"]).Trim();
                string clean = DirtyBleepSelector.CleanAlphaWord(rawW);
                if (string.IsNullOrEmpty(clean)) continue;

                double ws = wd.ContainsKey("start") ? Convert.ToDouble(wd["start"], CultureInfo.InvariantCulture) : 0.0;
                double we = wd.ContainsKey("end") ? Convert.ToDouble(wd["end"], CultureInfo.InvariantCulture) : 0.0;
                if (we <= ws + 0.025) continue;

                // Standalone hesitation filler?
                if (FillerWords.Contains(clean))
                {
                    res.RemovedFillers++;
                    continue;
                }

                // Immediate repeated word / stutter (e.g., "I I I want", "the the bomb", "b b bomb")?
                bool isImmediateRepeat = (!string.IsNullOrEmpty(prevClean) &&
                                          string.Equals(clean, prevClean, StringComparison.OrdinalIgnoreCase) &&
                                          (ws - prevEnd) <= 0.72);
                bool isSingleCharStutter = (clean.Length == 1 && clean != "i" && clean != "a" && i + 1 < words.Count &&
                                            DirtyBleepSelector.CleanAlphaWord(Convert.ToString(words[i + 1]["word"])).StartsWith(clean));

                if (isImmediateRepeat || isSingleCharStutter)
                {
                    res.RemovedStutters++;
                    // For repeated words, keep the CLEANER/FIRST occurrence (or skip duplicate) and advance prevEnd so triples collapse too!
                    prevEnd = we;
                    continue;
                }

                double paddedStart = Math.Max(0.0, ws - 0.024);
                double paddedEnd = Math.Min(totalF / (double)SR, we + 0.036);

                if (keepSpans.Count > 0)
                {
                    double gap = paddedStart - keepSpans[keepSpans.Count - 1][1];
                    if (gap <= 0.14)
                    {
                        // Natural continuous co-articulation — merge seamlessly without slicing!
                        keepSpans[keepSpans.Count - 1][1] = Math.Max(keepSpans[keepSpans.Count - 1][1], paddedEnd);
                    }
                    else
                    {
                        if (gap > 0.22) res.TightenedGaps++;
                        keepSpans.Add(new double[] { paddedStart, paddedEnd });
                    }
                }
                else
                {
                    keepSpans.Add(new double[] { paddedStart, paddedEnd });
                }

                keepTexts.Add(rawW);
                prevClean = clean;
                prevEnd = we;
            }

            if (keepSpans.Count == 0)
            {
                float[] trimmed = TalkboyDsp.AutoTrimSilence(stereo48k, 0.015f);
                LevelRms(trimmed, 0.16f);
                res.Audio = trimmed;
                res.CleanText = fallbackText ?? "";
                res.CleanSec = Math.Round((trimmed.Length / 2.0) / SR, 2);
                return res;
            }

            // 2. Slice & crossfade kept contiguous spans with crisp ~95ms pause budget
            var chunks = new List<float[]>();
            for (int i = 0; i < keepSpans.Count; i++)
            {
                int sF = Math.Max(0, (int)(keepSpans[i][0] * SR));
                int eF = Math.Min(totalF, (int)(keepSpans[i][1] * SR));
                int lenF = eF - sF;
                if (lenF < 480) continue;

                float[] seg = new float[lenF * 2];
                Array.Copy(stereo48k, sF * 2, seg, 0, lenF * 2);

                int fadeF = Math.Min(lenF / 3, 672); // 14ms smooth raised-cosine edge
                for (int f = 0; f < fadeF; f++)
                {
                    float w = 0.5f - 0.5f * (float)Math.Cos(Math.PI * f / fadeF);
                    seg[f * 2] *= w; seg[f * 2 + 1] *= w;
                    int ef = lenF - 1 - f;
                    seg[ef * 2] *= w; seg[ef * 2 + 1] *= w;
                }
                chunks.Add(seg);
            }

            if (chunks.Count == 0)
            {
                res.Audio = stereo48k;
                res.CleanText = fallbackText ?? "";
                res.CleanSec = res.OriginalSec;
                return res;
            }

            int gapF = (int)(SR * 0.085); // natural 85ms breathing room between de-blocked spans
            int outTotalF = 0;
            for (int i = 0; i < chunks.Count; i++)
                outTotalF += (chunks[i].Length / 2) + (i > 0 ? gapF : 0);

            float[] outBuf = new float[outTotalF * 2];
            int cursorF = 0;
            for (int i = 0; i < chunks.Count; i++)
            {
                if (i > 0) cursorF += gapF;
                Array.Copy(chunks[i], 0, outBuf, cursorF * 2, chunks[i].Length);
                cursorF += chunks[i].Length / 2;
            }

            LevelRms(outBuf, 0.17f);
            res.Audio = outBuf;
            res.CleanText = string.Join(" ", keepTexts.ToArray());
            res.CleanSec = Math.Round((outBuf.Length / 2.0) / SR, 2);
            return res;
        }

        // Loudness-matches real speech segments using RMS + gentle tanh ceiling (far cleaner than peak-only scaling!)
        public static void LevelRms(float[] stereo, float targetRms)
        {
            if (stereo == null || stereo.Length < 480) return;
            double sumSq = 0.0;
            int active = 0;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                float m = (stereo[i] + stereo[i + 1]) * 0.5f;
                float a = Math.Abs(m);
                if (a > 0.008f)
                {
                    sumSq += (double)m * m;
                    active++;
                }
            }
            if (active < 100) return;
            double rms = Math.Sqrt(sumSq / active);
            if (rms < 0.005) return;
            float gain = (float)Math.Min(6.0, targetRms / rms);
            for (int i = 0; i < stereo.Length; i++)
            {
                float x = stereo[i] * gain;
                stereo[i] = (float)(Math.Tanh(x * 1.1) * 0.90);
            }
        }
    }
}
