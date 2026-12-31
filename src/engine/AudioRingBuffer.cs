using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace DiscordTalkboy
{
    public static class JsonHelper
    {
        [ThreadStatic]
        private static JavaScriptSerializer _serializer;

        public static JavaScriptSerializer Instance
        {
            get
            {
                if (_serializer == null)
                {
                    _serializer = new JavaScriptSerializer();
                    _serializer.MaxJsonLength = 16777216;
                }
                return _serializer;
            }
        }

        public static string Serialize(object obj) { return Instance.Serialize(obj); }
        public static T Deserialize<T>(string json) { return Instance.Deserialize<T>(json); }
    }

    public class PhraseSegment
    {
        public string Id;
        public long StartFrame;
        public long EndFrame;
        public double AgoSec;
        public double DurSec;
        public float Peak;
        public string Tone;
        public int PitchHz;
        public float[] MiniPeaks;
    }

    public class RingBufferFloat
    {
        private readonly float[] _buf;
        private readonly int _capFloats;
        private readonly int _capFrames;
        private int _writePos;
        private long _totalFramesWritten;
        private readonly object _lock = new object();

        private const int BucketFrames = 2400; // 50ms @ 48kHz
        private const int MaxBuckets = 520;
        private readonly float[] _bucketRms = new float[MaxBuckets];
        private readonly float[] _bucketPeak = new float[MaxBuckets];
        private readonly float[] _bucketZcr = new float[MaxBuckets];
        private readonly long[] _bucketStartFrame = new long[MaxBuckets];
        private int _bucketWriteIdx = 0;
        private int _bucketCount = 0;

        private int _accFrames = 0;
        private double _accSumSq = 0;
        private float _accPeak = 0;
        private int _accZeroCross = 0;
        private float _accPrevSample = 0;
        private long _accBucketStart = 0;
        private readonly float _minVoiceThresh;

        public RingBufferFloat(int capacityFloats, float minVoiceThresh = 0.0085f)
        {
            capacityFloats -= (capacityFloats % 2);
            _capFloats = capacityFloats;
            _capFrames = capacityFloats / 2;
            _buf = new float[capacityFloats];
            _minVoiceThresh = Math.Max(0.005f, Math.Min(0.06f, minVoiceThresh));
        }

        public long TotalFramesWritten { get { lock (_lock) { return _totalFramesWritten; } } }

        public void Write(float[] data, int count)
        {
            count -= (count % 2);
            if (count <= 0) return;
            lock (_lock)
            {
                for (int i = 0; i < count; i += 2)
                {
                    float l = data[i];
                    float r = data[i + 1];
                    _buf[_writePos] = l; _writePos++; if (_writePos >= _capFloats) _writePos = 0;
                    _buf[_writePos] = r; _writePos++; if (_writePos >= _capFloats) _writePos = 0;

                    float mono = (l + r) * 0.5f;
                    if (_accFrames == 0) _accBucketStart = _totalFramesWritten;
                    _accSumSq += (double)mono * mono;
                    float a = Math.Abs(mono);
                    if (a > _accPeak) _accPeak = a;
                    if ((mono >= 0f && _accPrevSample < 0f) || (mono < 0f && _accPrevSample >= 0f)) _accZeroCross++;
                    _accPrevSample = mono;
                    _accFrames++;
                    _totalFramesWritten++;
                    if (_accFrames >= BucketFrames) CommitBucketLocked();
                }
            }
        }

        public void WriteSilenceFrames(int frames)
        {
            if (frames <= 0) return;
            lock (_lock)
            {
                for (int f = 0; f < frames; f++)
                {
                    _buf[_writePos] = 0f; _writePos++; if (_writePos >= _capFloats) _writePos = 0;
                    _buf[_writePos] = 0f; _writePos++; if (_writePos >= _capFloats) _writePos = 0;
                    if (_accFrames == 0) _accBucketStart = _totalFramesWritten;
                    _accPrevSample = 0f;
                    _accFrames++;
                    _totalFramesWritten++;
                    if (_accFrames >= BucketFrames) CommitBucketLocked();
                }
            }
        }

        private void CommitBucketLocked()
        {
            float rms = (float)Math.Sqrt(_accSumSq / Math.Max(1, _accFrames));
            float zcrHz = (_accZeroCross * 0.5f) * (48000f / Math.Max(1, _accFrames));
            _bucketRms[_bucketWriteIdx] = rms;
            _bucketPeak[_bucketWriteIdx] = _accPeak;
            _bucketZcr[_bucketWriteIdx] = zcrHz;
            _bucketStartFrame[_bucketWriteIdx] = _accBucketStart;
            _bucketWriteIdx = (_bucketWriteIdx + 1) % MaxBuckets;
            if (_bucketCount < MaxBuckets) _bucketCount++;

            _accFrames = 0; _accSumSq = 0; _accPeak = 0; _accZeroCross = 0;
        }

        public float[] ReadLast(int countFloats)
        {
            lock (_lock)
            {
                long availFrames = Math.Min(_totalFramesWritten, (long)_capFrames);
                int reqFrames = countFloats / 2;
                int toReadFrames = (int)Math.Min(reqFrames, availFrames);
                if (toReadFrames <= 0) return new float[0];
                return ReadFrameRangeLocked(_totalFramesWritten - toReadFrames, _totalFramesWritten);
            }
        }

        public float[] ReadFrameRange(long startFrame, long endFrame)
        {
            lock (_lock) { return ReadFrameRangeLocked(startFrame, endFrame); }
        }

        private float[] ReadFrameRangeLocked(long startFrame, long endFrame)
        {
            long oldestValid = Math.Max(0L, _totalFramesWritten - _capFrames);
            if (startFrame < oldestValid) startFrame = oldestValid;
            if (endFrame > _totalFramesWritten) endFrame = _totalFramesWritten;
            long lenFrames = endFrame - startFrame;
            if (lenFrames <= 0) return new float[0];

            int countFloats = (int)(lenFrames * 2);
            float[] res = new float[countFloats];
            long framesBack = _totalFramesWritten - startFrame;
            int startFloatIdx = _writePos - (int)(framesBack * 2);
            while (startFloatIdx < 0) startFloatIdx += _capFloats;
            startFloatIdx %= _capFloats;

            for (int i = 0; i < countFloats; i++) res[i] = _buf[(startFloatIdx + i) % _capFloats];
            return res;
        }

        public Dictionary<string, object> AnalyzePhrases(int pauseGapMs)
        {
            List<float> timelineRms = new List<float>();
            List<string> timelineTone = new List<string>();
            List<PhraseSegment> phrases = new List<PhraseSegment>();
            long nowFrame;

            lock (_lock)
            {
                nowFrame = _totalFramesWritten;
                int n = _bucketCount;
                if (n < 4)
                {
                    var empty = new Dictionary<string, object>();
                    empty["phrases"] = new List<Dictionary<string, object>>();
                    empty["timeline"] = new List<Dictionary<string, object>>();
                    empty["nowFrame"] = nowFrame;
                    return empty;
                }

                float[] rms = new float[n];
                float[] peak = new float[n];
                float[] zcr = new float[n];
                long[] sFrame = new long[n];
                int startIdx = (_bucketWriteIdx - n + MaxBuckets) % MaxBuckets;
                for (int i = 0; i < n; i++)
                {
                    int idx = (startIdx + i) % MaxBuckets;
                    rms[i] = _bucketRms[idx]; peak[i] = _bucketPeak[idx];
                    zcr[i] = _bucketZcr[idx]; sFrame[i] = _bucketStartFrame[idx];
                }

                float[] sortedRms = (float[])rms.Clone();
                Array.Sort(sortedRms);
                float noiseFloor = sortedRms[Math.Min(n - 1, n / 5)];
                float voiceThresh = Math.Max(_minVoiceThresh, Math.Min(0.055f, noiseFloor * 2.6f + 0.006f));

                int tlBars = 100;
                int bucketsPerBar = Math.Max(1, n / tlBars);
                int tlStart = Math.Max(0, n - tlBars * bucketsPerBar);
                for (int b = tlStart; b < n; b += bucketsPerBar)
                {
                    float maxR = 0f, zSum = 0f; int zCnt = 0;
                    int bEnd = Math.Min(n, b + bucketsPerBar);
                    for (int k = b; k < bEnd; k++)
                    {
                        if (rms[k] > maxR) maxR = rms[k];
                        if (rms[k] >= voiceThresh) { zSum += zcr[k]; zCnt++; }
                    }
                    timelineRms.Add((float)Math.Round(Math.Min(1f, maxR * 3.5f), 3));
                    timelineTone.Add(zCnt > 0 ? ClassifyTone(zSum / zCnt) : "quiet");
                }

                int gapBuckets = Math.Max(3, Math.Min(30, pauseGapMs / 50));
                int minPhraseBuckets = 5, maxPhraseBuckets = 160;
                int iPos = 0;
                long oldestValid = Math.Max(0L, nowFrame - _capFrames);

                while (iPos < n)
                {
                    while (iPos < n && rms[iPos] < voiceThresh) iPos++;
                    if (iPos >= n) break;
                    int segStart = iPos, segEnd = iPos, silentRun = 0;
                    while (iPos < n)
                    {
                        if (rms[iPos] >= voiceThresh) { segEnd = iPos; silentRun = 0; }
                        else { silentRun++; if (silentRun >= gapBuckets) break; }
                        if ((iPos - segStart) >= 130 && silentRun >= 3) break;
                        if ((iPos - segStart) >= maxPhraseBuckets) break;
                        iPos++;
                    }
                    int lenB = segEnd - segStart + 1;
                    if (lenB >= minPhraseBuckets)
                    {
                        long pfStart = Math.Max(oldestValid, sFrame[segStart] - (long)(48000 * 0.15));
                        long pfEnd = Math.Min(nowFrame, sFrame[segEnd] + BucketFrames + (long)(48000 * 0.18));
                        if (pfEnd - pfStart >= 48000 / 4)
                        {
                            float segPeak = 0f; double weightedZcr = 0, weightSum = 0;
                            for (int k = segStart; k <= segEnd; k++)
                            {
                                if (peak[k] > segPeak) segPeak = peak[k];
                                if (rms[k] >= voiceThresh) { weightedZcr += zcr[k] * rms[k]; weightSum += rms[k]; }
                            }
                            float avgZcr = weightSum > 0 ? (float)(weightedZcr / weightSum) : 800f;
                            float[] mini = new float[14];
                            for (int m = 0; m < 14; m++)
                            {
                                int k0 = segStart + (m * lenB) / 14;
                                int k1 = Math.Max(k0 + 1, segStart + ((m + 1) * lenB) / 14);
                                float mp = 0f;
                                for (int k = k0; k < Math.Min(segEnd + 1, k1); k++) if (rms[k] > mp) mp = rms[k];
                                mini[m] = (float)Math.Round(Math.Min(1f, mp * 3.8f), 2);
                            }
                            var ps = new PhraseSegment();
                            ps.StartFrame = pfStart; ps.EndFrame = pfEnd;
                            ps.Id = pfStart.ToString(CultureInfo.InvariantCulture) + "_" + pfEnd.ToString(CultureInfo.InvariantCulture);
                            ps.AgoSec = Math.Round((nowFrame - pfEnd) / 48000.0, 1);
                            ps.DurSec = Math.Round((pfEnd - pfStart) / 48000.0, 2);
                            ps.Peak = (float)Math.Round(segPeak, 3);
                            ps.PitchHz = (int)Math.Round(avgZcr);
                            ps.Tone = ClassifyTone(avgZcr);
                            ps.MiniPeaks = mini;
                            phrases.Add(ps);
                        }
                    }
                }
            }

            phrases.Reverse();
            if (phrases.Count > 10) phrases = phrases.GetRange(0, 10);

            var phraseList = new List<Dictionary<string, object>>();
            foreach (var p in phrases)
            {
                var d = new Dictionary<string, object>();
                d["id"] = p.Id; d["startFrame"] = p.StartFrame; d["endFrame"] = p.EndFrame;
                d["agoSec"] = p.AgoSec; d["durSec"] = p.DurSec; d["peak"] = p.Peak;
                d["tone"] = p.Tone; d["pitchHz"] = p.PitchHz; d["miniPeaks"] = p.MiniPeaks;
                phraseList.Add(d);
            }
            var tlList = new List<Dictionary<string, object>>();
            for (int i = 0; i < timelineRms.Count; i++)
            {
                var td = new Dictionary<string, object>(); td["v"] = timelineRms[i]; td["t"] = timelineTone[i];
                tlList.Add(td);
            }
            var res = new Dictionary<string, object>();
            res["phrases"] = phraseList; res["timeline"] = tlList; res["nowFrame"] = nowFrame;
            return res;
        }

        private static string ClassifyTone(float zcrHz)
        {
            if (zcrHz < 780f) return "deep";
            if (zcrHz > 1450f) return "high";
            return "mid";
        }
    }
}
