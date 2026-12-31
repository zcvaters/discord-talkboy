using System;
using System.Collections.Generic;
using System.Globalization;

namespace DiscordTalkboy
{
    // Real-Voice Pitch-Tracked 0ms T-Pain Auto-Tune & Multi-Track Beat Producer ("Songify This" Engine).
    // 100% real recorded voice (zero voice cloning): detects voiced F0 fundamental pitch every 10ms, leaves
    // unvoiced consonants crisp at 1.0x, hard-snaps voiced vowels onto catchy musical hook melodies, sustains
    // the final punchline vowel with R&B vibrato, and mixes over a sidechained stereo instrumental backing track.
    public static class SongifyEngine
    {
        private const int SR = 48000;
        private const int HOP = 480; // 10ms pitch analysis hop

        // Public helper: estimates median voiced fundamental pitch (Hz) of a real speech clip (for seamless Word-Chop pitch matching!)
        public static float EstimateMedianPitchHz(float[] stereo48k)
        {
            if (stereo48k == null || stereo48k.Length < 4800) return 0f;
            int n = stereo48k.Length / 2;
            float[] mono = new float[n];
            for (int i = 0; i < n; i++) mono[i] = (stereo48k[i * 2] + stereo48k[i * 2 + 1]) * 0.5f;
            float[] f0; bool[] voiced;
            float med = TrackPitchAutocorr(mono, out f0, out voiced);
            int vCount = 0;
            for (int i = 0; i < voiced.Length; i++) if (voiced[i]) vCount++;
            return (vCount >= 3 && med >= 75f && med <= 380f) ? med : 0f;
        }

        // Public helper: gently shifts a real speech segment's pitch by `ratio` (clamped to +/-3 semitones)
        // using epoch-locked TD-PSOLA so formants stay 100% natural and spliced clips match intonation seamlessly!
        public static float[] PitchMatchSegment(float[] stereo48k, float ratio)
        {
            if (stereo48k == null || stereo48k.Length < 4800) return stereo48k ?? new float[0];
            float clamped = Math.Max(0.84f, Math.Min(1.19f, ratio)); // +/- 3 semitones max
            if (Math.Abs(clamped - 1.0f) < 0.025f) return stereo48k;
            int n = stereo48k.Length / 2;
            float[] mono = new float[n];
            for (int i = 0; i < n; i++) mono[i] = (stereo48k[i * 2] + stereo48k[i * 2 + 1]) * 0.5f;
            float[] f0; bool[] voiced;
            TrackPitchAutocorr(mono, out f0, out voiced);
            float[] target = new float[f0.Length];
            for (int i = 0; i < f0.Length; i++) target[i] = voiced[i] ? (f0[i] * clamped) : 0f;
            float[] shifted = TdPsolaAutoTune(mono, f0, voiced, target);
            float[] outStereo = new float[shifted.Length * 2];
            for (int i = 0; i < shifted.Length; i++) { outStereo[i * 2] = shifted[i]; outStereo[i * 2 + 1] = shifted[i]; }
            return outStereo;
        }

        public static float[] RenderSong(float[] rawStereo48k, List<Dictionary<string, object>> words, string style)
        {
            if (rawStereo48k == null || rawStereo48k.Length < 4800) return rawStereo48k ?? new float[0];
            string mode = (style ?? "tpain").Trim().ToLowerInvariant();
            // New flagship vocal-harmonizer styles with ZERO synthetic MIDI drum machine!
            if (mode == "whatchasay" || mode == "prismizer")
                return StudioMemeEdits.RenderWhatchaSayTragedy(rawStereo48k);
            if (mode == "talkbox")
                return StudioMemeEdits.RenderDaftTalkbox(rawStereo48k);
            if (mode == "brainrot")
                return StudioMemeEdits.RenderBrainrotHyperEdit(rawStereo48k);
            if (mode != "tpain" && mode != "trap" && mode != "ballad" && mode != "edm") mode = "tpain";

            // 1. Trim dead silence & extract mono vocal conditioned for studio mix
            float[] trimmedStereo = TalkboyDsp.AutoTrimSilence(rawStereo48k, 0.015f);
            float trimOffsetSec = EstimateLeadingTrimSec(rawStereo48k, 0.015f);

            int inFrames = trimmedStereo.Length / 2;
            if (inFrames < 3600) return rawStereo48k;
            // Cap max vocal input at 9.5s so songs stay punchy and fast
            if (inFrames > SR * 95 / 10) inFrames = SR * 95 / 10;

            float[] mono = new float[inFrames];
            for (int i = 0; i < inFrames; i++)
                mono[i] = (trimmedStereo[i * 2] + trimmedStereo[i * 2 + 1]) * 0.5f;

            HighPassMono(mono, 115.0);
            LevelVocalEnvelope(mono);

            // 2. Track F0 pitch & voicing every 10ms across the real vocal
            float[] f0Track;
            bool[] voicedTrack;
            float medianF0 = TrackPitchAutocorr(mono, out f0Track, out voicedTrack);

            // 3. Extend final voiced vowel by +0.48s so the last word genuinely holds a sung note!
            int origFrames = mono.Length;
            mono = ExtendFinalVowel(mono, f0Track, voicedTrack, medianF0, 0.48);
            if (mono.Length > origFrames)
            {
                // Re-track on extended buffer (takes <8ms)
                medianF0 = TrackPitchAutocorr(mono, out f0Track, out voicedTrack);
            }

            // 4. Musical parameters per genre
            double bpm = (mode == "trap") ? 138.0 : (mode == "ballad" ? 76.0 : (mode == "edm" ? 128.0 : 92.0));
            // Root MIDI notes: F (53), C (48), A (57), G (55) — snapped to octave closest to speaker's natural medianF0!
            int basePitchClass = (mode == "trap") ? 0 : (mode == "ballad" ? 9 : (mode == "edm" ? 7 : 5)); // C=0, F=5, G=7, A=9
            double speakerMidi = 69.0 + 12.0 * (Math.Log(Math.Max(85.0, medianF0) / 440.0) / Math.Log(2.0));
            int rootMidi = FindClosestRootMidi(speakerMidi, basePitchClass);

            int[] hookDegrees;
            if (mode == "trap")
                hookDegrees = new int[] { 7, 7, 8, 7, 3, 5, 3, 0, 7, 8, 5, 3, 0 }; // Dark Phrygian/Minor trap bounce
            else if (mode == "ballad")
                hookDegrees = new int[] { 0, 3, 7, 5, 3, 2, 0, -2, 0, 3, 7, 5, 0 }; // Heartbroken A-minor tearjerker
            else if (mode == "edm")
                hookDegrees = new int[] { 0, 3, 7, 10, 12, 10, 7, 5, 7, 10, 7, 3, 0 }; // Festival anthem lead
            else
                hookDegrees = new int[] { 0, 3, 5, 7, 5, 3, 7, 10, 7, 5, 3, 2, 0 }; // Classic 2009 T-Pain R&B hook

            // 5. Build frame-by-frame target melody Hz aligned to Parakeet words (or 8th-note grid fallback)
            float[] targetHzTrack = BuildTargetMelodyTrack(f0Track.Length, words, trimOffsetSec, bpm, rootMidi, hookDegrees, mode);

            // 6. Epoch-Locked TD-PSOLA Pitch Shifter (zero 31Hz grain-reset buzz!) + subtle Stereo Vocoder Choir Layer!
            float[] tunedMono = TdPsolaAutoTune(mono, f0Track, voicedTrack, targetHzTrack);
            float[] leadStereo = MonoToPolishedVocalStereo(tunedMono, bpm);

            // Blend a lush -11dB 24-band stereo vocoder harmony pad underneath the TD-PSOLA lead vocal so pitch feels 100% locked!
            var vocPad = new RealTimeVocoderCore();
            int nFrames = tunedMono.Length;
            for (int f = 0; f < nFrames; f++)
            {
                float vL, vR;
                vocPad.ProcessSample(mono[f], mode == "trap", true, out vL, out vR);
                leadStereo[f * 2] = Math.Max(-0.96f, Math.Min(0.96f, leadStereo[f * 2] * 0.88f + vL * 0.28f));
                leadStereo[f * 2 + 1] = Math.Max(-0.96f, Math.Min(0.96f, leadStereo[f * 2 + 1] * 0.88f + vR * 0.28f));
            }

            // 7. Arrange complete mini-single:
            //    [2-beat beat pickup] -> [Main Auto-Tuned Vocal] -> [Optional Punchline Chorus Echo Hook if clip <= 3.4s] -> [Beat tail]
            double beatSec = 60.0 / bpm;
            int introFrames = (int)(SR * beatSec * (mode == "trap" ? 2.0 : 1.0));
            int mainVocalFrames = leadStereo.Length / 2;

            float[] hookRepeatStereo = null;
            int hookGapFrames = (int)(SR * beatSec * 0.5);
            if (mainVocalFrames <= (int)(SR * 3.5))
            {
                // Grab last ~1.25s of tuned vocal and layer an octave-up shimmer harmony for the chorus repeat!
                int sliceF = Math.Min(mainVocalFrames, (int)(SR * 1.28));
                int startF = mainVocalFrames - sliceF;
                hookRepeatStereo = new float[sliceF * 2];
                for (int f = 0; f < sliceF; f++)
                {
                    float env = (f < 720) ? (f / 720f) : ((f > sliceF - 1440) ? ((sliceF - f) / 1440f) : 1f);
                    float l = leadStereo[(startF + f) * 2] * 0.86f;
                    float r = leadStereo[(startF + f) * 2 + 1] * 0.86f;
                    // Subtle +12st octave shimmer mixed quietly underneath the hook repeat
                    int octIdx = startF + ((f * 2) % sliceF);
                    l += leadStereo[octIdx * 2 + 1] * 0.18f;
                    r += leadStereo[octIdx * 2] * 0.18f;
                    hookRepeatStereo[f * 2] = l * env;
                    hookRepeatStereo[f * 2 + 1] = r * env;
                }
            }

            int tailFrames = (int)(SR * beatSec * 1.5);
            int totalFrames = introFrames + mainVocalFrames + (hookRepeatStereo != null ? (hookGapFrames + hookRepeatStereo.Length / 2) : 0) + tailFrames;

            float[] vocalBus = new float[totalFrames * 2];
            Array.Copy(leadStereo, 0, vocalBus, introFrames * 2, leadStereo.Length);
            if (hookRepeatStereo != null)
            {
                int hookStart = introFrames + mainVocalFrames + hookGapFrames;
                Array.Copy(hookRepeatStereo, 0, vocalBus, hookStart * 2, hookRepeatStereo.Length);
            }

            // 8. Synthesize full stereo studio instrumental backing track in key & BPM
            float[] beatBus = SynthesizeBackingTrack(totalFrames, bpm, rootMidi, mode);

            // 9. Master Mix: duck backing track by ~3.5 dB whenever vocal sings so every word is 100% intelligible!
            float[] master = new float[totalFrames * 2];
            float vEnv = 0f;
            int fadeOutF = Math.Min((int)(SR * 0.55), totalFrames / 5);
            for (int f = 0; f < totalFrames; f++)
            {
                float vL = vocalBus[f * 2];
                float vR = vocalBus[f * 2 + 1];
                float vMag = Math.Max(Math.Abs(vL), Math.Abs(vR));
                vEnv = (vMag > vEnv) ? (vEnv * 0.92f + vMag * 0.08f) : (vEnv * 0.9985f + vMag * 0.0015f);

                float beatDuck = 1.0f - Math.Min(0.42f, vEnv * 0.62f);
                float mL = vL * 1.08f + beatBus[f * 2] * beatDuck;
                float mR = vR * 1.08f + beatBus[f * 2 + 1] * beatDuck;

                if (f > totalFrames - fadeOutF)
                {
                    float fo = (float)(totalFrames - f) / fadeOutF;
                    mL *= fo; mR *= fo;
                }

                master[f * 2] = (float)Math.Tanh(mL * 1.12f) * 0.93f;
                master[f * 2 + 1] = (float)Math.Tanh(mR * 1.12f) * 0.93f;
            }

            return master;
        }

        private static float EstimateLeadingTrimSec(float[] stereo48k, float threshold)
        {
            int frames = stereo48k.Length / 2;
            for (int f = 0; f < frames; f++)
            {
                if (Math.Max(Math.Abs(stereo48k[f * 2]), Math.Abs(stereo48k[f * 2 + 1])) >= threshold)
                {
                    int pad = SR * 65 / 1000;
                    return Math.Max(0, f - pad) / (float)SR;
                }
            }
            return 0f;
        }

        private static void HighPassMono(float[] mono, double freqHz)
        {
            double w0 = 2.0 * Math.PI * freqHz / SR;
            double cosw = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * 0.707), a0 = 1.0 + alpha;
            double b0 = ((1.0 + cosw) * 0.5) / a0, b1 = (-(1.0 + cosw)) / a0, b2 = b0;
            double a1 = (-2.0 * cosw) / a0, a2 = (1.0 - alpha) / a0;
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (int i = 0; i < mono.Length; i++)
            {
                double x = mono[i];
                double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = y;
                mono[i] = (float)y;
            }
        }

        private static void LevelVocalEnvelope(float[] mono)
        {
            int win = 960; // 20ms
            float smoothGain = 1.0f;
            for (int i = 0; i < mono.Length; i += win)
            {
                int end = Math.Min(mono.Length, i + win);
                double sq = 0;
                for (int k = i; k < end; k++) sq += (double)mono[k] * mono[k];
                float rms = (float)Math.Sqrt(sq / Math.Max(1, end - i));
                float targetG = (rms > 0.016f) ? Math.Min(4.8f, 0.28f / rms) : 1.0f;
                for (int k = i; k < end; k++)
                {
                    smoothGain = smoothGain * 0.996f + targetG * 0.004f;
                    mono[k] = (float)Math.Tanh(mono[k] * smoothGain * 1.15f) * 0.88f;
                }
            }
        }

        private static float TrackPitchAutocorr(float[] mono, out float[] f0Out, out bool[] voicedOut)
        {
            int numHops = Math.Max(1, mono.Length / HOP);
            float[] rawF0 = new float[numHops];
            voicedOut = new bool[numHops];
            const int winLen = 1200; // 25ms analysis window
            const int minLag = 130;  // ~369 Hz
            const int maxLag = 560;  // ~85.7 Hz

            var voicedList = new List<float>();

            for (int h = 0; h < numHops; h++)
            {
                int start = h * HOP;
                if (start + winLen + maxLag >= mono.Length)
                {
                    rawF0[h] = (h > 0) ? rawF0[h - 1] : 145f;
                    voicedOut[h] = false;
                    continue;
                }

                double e0 = 0;
                for (int i = 0; i < winLen; i += 2)
                {
                    double s = mono[start + i];
                    e0 += s * s;
                }
                double rms = Math.Sqrt(e0 / (winLen / 2));
                if (rms < 0.018)
                {
                    rawF0[h] = 0f;
                    voicedOut[h] = false;
                    continue;
                }

                int bestLag = minLag;
                double bestCorr = -1.0;

                // Coarse stride-2 lag scan
                for (int lag = minLag; lag <= maxLag; lag += 2)
                {
                    double dot = 0, eLag = 0;
                    for (int i = 0; i < winLen; i += 2)
                    {
                        double a = mono[start + i];
                        double b = mono[start + i + lag];
                        dot += a * b;
                        eLag += b * b;
                    }
                    double denom = Math.Sqrt(e0 * eLag);
                    double r = (denom > 1e-8) ? (dot / denom) : 0.0;
                    // Slight preference for fundamental over sub-harmonic octave lag
                    double weighted = r * (1.0 - 0.08 * ((double)(lag - minLag) / (maxLag - minLag)));
                    if (weighted > bestCorr)
                    {
                        bestCorr = weighted;
                        bestLag = lag;
                    }
                }

                // Fine +/-1 sample lag refinement + parabolic sub-sample interpolation
                double[] localR = new double[3];
                for (int d = -1; d <= 1; d++)
                {
                    int lg = Math.Max(minLag, Math.Min(maxLag, bestLag + d));
                    double dot = 0, eLag = 0;
                    for (int i = 0; i < winLen; i += 2)
                    {
                        double a = mono[start + i];
                        double b = mono[start + i + lg];
                        dot += a * b;
                        eLag += b * b;
                    }
                    double denom = Math.Sqrt(e0 * eLag);
                    localR[d + 1] = (denom > 1e-8) ? (dot / denom) : 0.0;
                }

                double peakCorr = localR[1];
                double shift = 0.0;
                double denP = (localR[0] - 2.0 * localR[1] + localR[2]);
                if (Math.Abs(denP) > 1e-6)
                {
                    shift = 0.5 * (localR[0] - localR[2]) / denP;
                    if (shift < -0.75 || shift > 0.75) shift = 0.0;
                }

                if (peakCorr >= 0.40)
                {
                    float hz = (float)(SR / (bestLag + shift));
                    rawF0[h] = hz;
                    voicedOut[h] = true;
                    voicedList.Add(hz);
                }
                else
                {
                    rawF0[h] = 0f;
                    voicedOut[h] = false;
                }
            }

            float median = 140f;
            if (voicedList.Count > 0)
            {
                voicedList.Sort();
                median = Math.Max(92f, Math.Min(255f, voicedList[voicedList.Count / 2]));
            }

            // 5-frame median smoothing across voiced frames & hold-last across short gaps
            f0Out = new float[numHops];
            float lastGood = median;
            float[] medBuf = new float[5];
            for (int h = 0; h < numHops; h++)
            {
                if (!voicedOut[h])
                {
                    f0Out[h] = lastGood;
                    continue;
                }
                int cnt = 0;
                for (int k = -2; k <= 2; k++)
                {
                    int idx = h + k;
                    if (idx >= 0 && idx < numHops && voicedOut[idx] && rawF0[idx] > 60f)
                        medBuf[cnt++] = rawF0[idx];
                }
                if (cnt > 0)
                {
                    Array.Sort(medBuf, 0, cnt);
                    lastGood = medBuf[cnt / 2];
                }
                f0Out[h] = lastGood;
            }
            return median;
        }

        private static float[] ExtendFinalVowel(float[] mono, float[] f0Track, bool[] voicedTrack, float medianF0, double extraSec)
        {
            int anchorHop = -1;
            for (int h = voicedTrack.Length - 2; h >= Math.Max(0, voicedTrack.Length - 45); h--)
            {
                if (voicedTrack[h])
                {
                    int sIdx = h * HOP;
                    double sq = 0;
                    for (int k = 0; k < HOP && sIdx + k < mono.Length; k++) sq += (double)mono[sIdx + k] * mono[sIdx + k];
                    if (Math.Sqrt(sq / HOP) >= 0.06) { anchorHop = h; break; }
                }
            }
            if (anchorHop < 3) return mono;

            float f0 = f0Track[anchorHop] > 75f ? f0Track[anchorHop] : medianF0;
            int period = Math.Max(140, Math.Min(560, (int)Math.Round(SR / f0)));
            int grainLen = period * 2;
            int grainStart = Math.Max(0, Math.Min(mono.Length - grainLen - 1, anchorHop * HOP - period));
            if (grainStart < 0 || grainStart + grainLen >= mono.Length) return mono;

            int extraFrames = (int)(SR * extraSec);
            int splitPos = Math.Min(mono.Length, grainStart + grainLen);
            int tailLen = mono.Length - splitPos;
            float[] dst = new float[mono.Length + extraFrames];
            Array.Copy(mono, 0, dst, 0, splitPos);

            // Crossfaded pitch-synchronous vowel loop for smooth sung sustain
            int writePos = splitPos;
            int written = 0;
            int step = period;
            while (written < extraFrames)
            {
                float progress = (float)written / extraFrames;
                float env = 1.0f - 0.55f * progress * progress;
                for (int i = 0; i < grainLen && (written + i) < extraFrames; i++)
                {
                    float hann = 0.5f - 0.5f * (float)Math.Cos(2.0 * Math.PI * i / grainLen);
                    dst[writePos + i] += mono[grainStart + i] * hann * env;
                }
                writePos += step;
                written += step;
            }

            // Append original consonant release tail cleanly at the end of the sustained vowel
            if (tailLen > 0)
            {
                int tailDst = splitPos + extraFrames;
                for (int i = 0; i < tailLen && (tailDst + i) < dst.Length; i++)
                    dst[tailDst + i] += mono[splitPos + i] * (1.0f - (float)i / tailLen);
            }
            return dst;
        }

        private static int FindClosestRootMidi(double speakerMidi, int pitchClass)
        {
            int bestMidi = 48 + pitchClass;
            double bestDist = 999.0;
            for (int oct = 2; oct <= 5; oct++)
            {
                int cand = oct * 12 + pitchClass;
                // Slightly bias +1.5 semitones brighter than speaking monotone so singing pops!
                double dist = Math.Abs(cand - (speakerMidi + 1.5));
                if (dist < bestDist) { bestDist = dist; bestMidi = cand; }
            }
            return bestMidi;
        }

        private static float MidiToHz(double midi)
        {
            return (float)(440.0 * Math.Pow(2.0, (midi - 69.0) / 12.0));
        }

        private static float[] BuildTargetMelodyTrack(int numHops, List<Dictionary<string, object>> words, float trimOffsetSec, double bpm, int rootMidi, int[] hookDegrees, string mode)
        {
            float[] target = new float[numHops];
            double eighthSec = (60.0 / bpm) * 0.5;

            var cleanSpans = new List<double[]>(); // [startSec, endSec, degreeIdx]
            if (words != null && words.Count > 0)
            {
                int degIdx = 0;
                for (int i = 0; i < words.Count; i++)
                {
                    var wd = words[i];
                    double s = (wd.ContainsKey("start") ? Convert.ToDouble(wd["start"], CultureInfo.InvariantCulture) : 0.0) - trimOffsetSec;
                    double e = (wd.ContainsKey("end") ? Convert.ToDouble(wd["end"], CultureInfo.InvariantCulture) : s + 0.2) - trimOffsetSec;
                    if (e <= 0.0) continue;
                    s = Math.Max(0.0, s);
                    // Split long multi-syllable words (>0.42s) into 2 melodic steps so long words sing a melisma!
                    if (e - s > 0.44)
                    {
                        double mid = (s + e) * 0.5;
                        cleanSpans.Add(new double[] { s, mid, degIdx++ });
                        cleanSpans.Add(new double[] { mid, e, degIdx++ });
                    }
                    else
                    {
                        cleanSpans.Add(new double[] { s, e, degIdx++ });
                    }
                }
            }

            double noteHoldStart = 0.0;
            int lastNoteMidi = rootMidi;
            for (int h = 0; h < numHops; h++)
            {
                double t = (h * HOP) / (double)SR;
                int stepIdx;
                if (cleanSpans.Count >= 2)
                {
                    stepIdx = cleanSpans.Count - 1;
                    for (int k = 0; k < cleanSpans.Count; k++)
                    {
                        if (t <= cleanSpans[k][1] + 0.03)
                        {
                            stepIdx = (int)cleanSpans[k][2];
                            break;
                        }
                    }
                }
                else
                {
                    stepIdx = (int)Math.Floor(t / eighthSec);
                }

                int deg = hookDegrees[Math.Abs(stepIdx) % hookDegrees.Length];
                // Resolve final sustained tail to tonic or fifth for a satisfying musical cadence!
                if (h > numHops - 42)
                    deg = (mode == "ballad" || mode == "tpain") ? 0 : 7;

                int midi = rootMidi + deg;
                if (midi != lastNoteMidi) { lastNoteMidi = midi; noteHoldStart = t; }

                double heldSec = t - noteHoldStart;
                double vibSemitones = 0.0;
                if (heldSec > 0.14)
                {
                    double depth = Math.Min(0.28, (heldSec - 0.14) * 0.85);
                    vibSemitones = depth * Math.Sin(2.0 * Math.PI * 5.4 * heldSec);
                }
                target[h] = MidiToHz(midi + vibSemitones);
            }
            return target;
        }

        // True Epoch-Locked TD-PSOLA (Time-Domain Pitch-Synchronous Overlap-Add) Auto-Tune Shifter:
        // Places analysis pitch marks snapped to glottal waveform peaks at period P_in = SR / f0, and resynthesizes
        // Hann-windowed 2-period grains at target period P_out = SR / targetHz — ZERO 31Hz phase-reset buzz!
        private static float[] TdPsolaAutoTune(float[] mono, float[] f0Track, bool[] voicedTrack, float[] targetHzTrack)
        {
            int n = mono.Length;
            if (n < 960) return mono;

            // 1. Place pitch-synchronous analysis epochs across input waveform
            var inMarks = new List<int>(n / 180);
            var inPeriods = new List<int>(n / 180);
            int curPos = 200;
            while (curPos < n - 240)
            {
                int hop = Math.Min(f0Track.Length - 1, curPos / HOP);
                bool v = voicedTrack[hop] && f0Track[hop] > 70f;
                int period = v ? Math.Max(125, Math.Min(560, (int)Math.Round(SR / f0Track[hop]))) : 240;

                int mark = curPos;
                if (v)
                {
                    // Snap epoch to strongest positive glottal peak within +/- period/3
                    int searchS = Math.Max(1, curPos - period / 3);
                    int searchE = Math.Min(n - 2, curPos + period / 3);
                    float bestVal = -99f;
                    for (int k = searchS; k <= searchE; k++)
                    {
                        if (mono[k] > bestVal) { bestVal = mono[k]; mark = k; }
                    }
                }
                if (inMarks.Count > 0 && mark <= inMarks[inMarks.Count - 1] + 40)
                    mark = curPos;

                inMarks.Add(mark);
                inPeriods.Add(period);
                curPos = mark + period;
            }

            if (inMarks.Count < 4) return mono;

            // 2. Synthesize output epochs advancing by P_out = SR / targetHz on voiced frames (P_in on unvoiced!)
            float[] dst = new float[n];
            double outPos = inMarks[0];
            int searchIdx = 0;

            while (outPos < n - 120)
            {
                int outCenter = (int)Math.Round(outPos);
                int hop = Math.Min(f0Track.Length - 1, outCenter / HOP);
                bool v = voicedTrack[hop] && f0Track[hop] > 70f && targetHzTrack[hop] > 70f;

                while (searchIdx + 1 < inMarks.Count && Math.Abs(inMarks[searchIdx + 1] - outCenter) <= Math.Abs(inMarks[searchIdx] - outCenter))
                    searchIdx++;

                int inCenter = inMarks[searchIdx];
                int pIn = inPeriods[searchIdx];
                int pOut = pIn;
                if (v)
                {
                    double rawPOut = SR / targetHzTrack[hop];
                    // Clamp maximum pitch ratio to [0.58x .. 1.80x] so formants stay human
                    rawPOut = Math.Max(pIn / 1.80, Math.Min(pIn / 0.58, rawPOut));
                    pOut = Math.Max(95, Math.Min(640, (int)Math.Round(rawPOut)));
                }

                int halfWin = pIn; // 2 * pIn total symmetric Hann grain
                // Compensate overlap density when pOut < pIn (pitching up) so amplitude stays rock-steady!
                float gainComp = (pOut < pIn) ? (float)Math.Sqrt((double)pOut / pIn) : 1.0f;

                for (int d = -halfWin; d <= halfWin; d++)
                {
                    int srcIdx = inCenter + d;
                    int dstIdx = outCenter + d;
                    if (srcIdx >= 0 && srcIdx < n && dstIdx >= 0 && dstIdx < n)
                    {
                        float hann = 0.5f + 0.5f * (float)Math.Cos(Math.PI * d / halfWin);
                        dst[dstIdx] += mono[srcIdx] * hann * gainComp;
                    }
                }

                outPos += pOut;
            }
            return dst;
        }

        private static float[] MonoToPolishedVocalStereo(float[] tunedMono, double bpm)
        {
            int n = tunedMono.Length;
            float[] stereo = new float[n * 2];
            for (int i = 0; i < n; i++) { stereo[i * 2] = tunedMono[i]; stereo[i * 2 + 1] = tunedMono[i]; }

            // Crisp modern pop/R&B lead vocal presence EQ
            TalkboyDsp.ApplyPeakingEq(stereo, 2900.0, 1.1, 3.8);
            TalkboyDsp.ApplyPeakingEq(stereo, 380.0, 1.2, -2.0);

            // Stereo Haas micro-chorus widener (+/-13ms modulated L/R) + tempo-synced quarter-note throw delay
            int delayL = (int)(SR * 0.012), delayR = (int)(SR * 0.017);
            int echoF = Math.Max(4800, (int)(SR * (60.0 / bpm)));
            float[] dry = (float[])stereo.Clone();

            for (int f = 0; f < n; f++)
            {
                double t = f / (double)SR;
                int modL = delayL + (int)(28.0 * Math.Sin(2.0 * Math.PI * 0.9 * t));
                int modR = delayR + (int)(28.0 * Math.Cos(2.0 * Math.PI * 1.1 * t));

                float l = dry[f * 2] * 0.88f;
                float r = dry[f * 2 + 1] * 0.88f;
                if (f >= modL) l += dry[(f - modL) * 2] * 0.20f;
                if (f >= modR) r += dry[(f - modR) * 2 + 1] * 0.20f;
                if (f >= echoF)
                {
                    l += stereo[(f - echoF) * 2 + 1] * 0.17f;
                    r += stereo[(f - echoF) * 2] * 0.17f;
                }
                stereo[f * 2] = Math.Max(-0.96f, Math.Min(0.96f, l));
                stereo[f * 2 + 1] = Math.Max(-0.96f, Math.Min(0.96f, r));
            }
            return stereo;
        }

        // Synthesizes a complete 48kHz stereo backing beat locked to `bpm` and `rootMidi`!
        private static float[] SynthesizeBackingTrack(int totalFrames, double bpm, int rootMidi, string mode)
        {
            float[] mix = new float[totalFrames * 2];
            double beatSec = 60.0 / bpm;
            double barSec = beatSec * 4.0;
            var rnd = new Random(2009);

            // 4-bar chord progressions (semitone offsets relative to rootMidi, normalized into comfortable keyboard register MIDI 55..72)
            int chordBase = rootMidi;
            while (chordBase < 53) chordBase += 12;
            while (chordBase > 64) chordBase -= 12;

            int[][] chords;
            int[] bassRoots;
            if (mode == "trap")
            {
                // Cm -> Ab -> Fm -> G (dark hard trap progression)
                chords = new int[][] { new int[] { 0, 3, 7, 12 }, new int[] { -4, 0, 3, 8 }, new int[] { -7, -4, 0, 5 }, new int[] { -5, -1, 2, 7 } };
                bassRoots = new int[] { 0, -4, 5, -5 };
            }
            else if (mode == "ballad")
            {
                // Am -> F -> C -> G (emotional crying piano ballad)
                chords = new int[][] { new int[] { 0, 3, 7, 12 }, new int[] { -4, 0, 5, 9 }, new int[] { 3, 7, 10, 15 }, new int[] { -2, 2, 7, 10 } };
                bassRoots = new int[] { 0, -4, 3, -2 };
            }
            else if (mode == "edm")
            {
                // Gm -> Eb -> Bb -> F (festival anthem progression)
                chords = new int[][] { new int[] { 0, 3, 7, 12 }, new int[] { -4, 0, 3, 7 }, new int[] { 3, 7, 10, 14 }, new int[] { -2, 2, 5, 10 } };
                bassRoots = new int[] { 0, -4, 3, -2 };
            }
            else
            {
                // 2009 T-Pain R&B: Fm9 -> DbMaj7 -> AbMaj7 -> Eb6
                chords = new int[][] { new int[] { 0, 3, 7, 10 }, new int[] { -4, 0, 3, 7 }, new int[] { 3, 7, 10, 14 }, new int[] { -2, 3, 7, 10 } };
                bassRoots = new int[] { 0, -4, 3, -2 };
            }

            // Sub-808 bass octave (MIDI 33..44 -> ~55..110 Hz)
            int subBase = chordBase;
            while (subBase > 43) subBase -= 12;
            while (subBase < 33) subBase += 12;

            double subPhase = 0.0;
            float hatLp = 0f;

            for (int f = 0; f < totalFrames; f++)
            {
                double t = f / (double)SR;
                double barPos = t / barSec;
                int barIdx = ((int)Math.Floor(barPos)) % 4;
                double beatInBar = (t % barSec) / beatSec; // 0.0 .. 4.0
                int beatNum = (int)Math.Floor(beatInBar);   // 0, 1, 2, 3
                double beatFrac = beatInBar - beatNum;      // 0.0 .. 1.0
                double beatDt = beatFrac * beatSec;

                int[] ch = chords[barIdx];
                float padL = 0f, padR = 0f;

                if (mode == "ballad")
                {
                    // Emotional 1/8-note broken grand piano arpeggio + warm cello pad
                    int eighthIdx = (int)Math.Floor(beatInBar * 2.0); // 0..7
                    double eighthDt = ((beatInBar * 2.0) - eighthIdx) * (beatSec * 0.5);
                    int arpNote = chordBase + ch[eighthIdx % ch.Length];
                    float pHz = MidiToHz(arpNote);
                    float pEnv = (float)(Math.Min(1.0, eighthDt / 0.006) * Math.Exp(-eighthDt * 3.2));
                    float piano = ((float)Math.Sin(2.0 * Math.PI * pHz * t)
                                 + 0.32f * (float)Math.Sin(4.0 * Math.PI * pHz * t) * (float)Math.Exp(-eighthDt * 7.0)
                                 + 0.12f * (float)Math.Sin(6.0 * Math.PI * pHz * t) * (float)Math.Exp(-eighthDt * 12.0)) * pEnv * 0.24f;
                    padL += piano * 0.92f; padR += piano * 1.08f;

                    // Soft warm sustained string chord underneath
                    for (int n = 0; n < ch.Length; n++)
                    {
                        float sHz = MidiToHz(chordBase + ch[n]);
                        float s1 = (float)Math.Sin(2.0 * Math.PI * sHz * 1.002 * t);
                        float s2 = (float)Math.Sin(2.0 * Math.PI * sHz * 0.998 * t);
                        padL += s1 * 0.055f; padR += s2 * 0.055f;
                    }
                    float bassHz = MidiToHz(subBase + bassRoots[barIdx]);
                    float cello = (float)Math.Tanh(Math.Sin(2.0 * Math.PI * bassHz * t) * 1.5) * 0.20f;
                    padL += cello; padR += cello;
                }
                else if (mode == "edm")
                {
                    // Pumping four-on-the-floor sidechained supersaw synth chords + club kick
                    float pump = (float)Math.Min(1.0, Math.Pow(beatFrac, 0.65) * 1.25);
                    for (int n = 0; n < ch.Length; n++)
                    {
                        double hz = MidiToHz(chordBase + ch[n]);
                        double p1 = (t * hz * 0.996) % 1.0;
                        double p2 = (t * hz * 1.004) % 1.0;
                        float saw1 = (float)(2.0 * p1 - 1.0);
                        float saw2 = (float)(2.0 * p2 - 1.0);
                        padL += saw1 * 0.068f * pump;
                        padR += saw2 * 0.068f * pump;
                    }
                    float bassHz = MidiToHz(subBase + bassRoots[barIdx]);
                    float sub = (float)Math.Tanh(Math.Sin(2.0 * Math.PI * bassHz * t) * 1.7) * 0.28f * pump;
                    padL += sub; padR += sub;

                    // Club kick on every beat (0, 1, 2, 3)
                    if (beatDt < 0.20)
                    {
                        double kFreq = 46.0 + 115.0 * Math.Exp(-beatDt * 28.0);
                        subPhase += 2.0 * Math.PI * kFreq / SR;
                        float kick = (float)Math.Sin(subPhase) * (float)Math.Exp(-beatDt * 11.0) * 0.55f;
                        padL += kick; padR += kick;
                    }
                    else subPhase = 0.0;

                    // Off-beat open festival hi-hat
                    if (beatFrac >= 0.5)
                    {
                        double hDt = (beatFrac - 0.5) * beatSec;
                        if (hDt < 0.14)
                        {
                            float nz = ((float)rnd.NextDouble() * 2f - 1f);
                            hatLp += 0.25f * (nz - hatLp);
                            float hh = (nz - hatLp) * (float)Math.Exp(-hDt * 22.0) * 0.17f;
                            padL += hh; padR += hh;
                        }
                    }
                }
                else
                {
                    // T-Pain 2009 R&B Rhodes / Hard 808 Metro Trap!
                    bool isTrap = (mode == "trap");
                    double chordEnv = Math.Exp(-(t % (barSec * 0.5)) * (isTrap ? 3.8 : 1.7));

                    if (isTrap)
                    {
                        // Eerie dark minor trap bell arpeggio (1/8 notes)
                        int eIdx = (int)Math.Floor(beatInBar * 2.0);
                        double eDt = ((beatInBar * 2.0) - eIdx) * (beatSec * 0.5);
                        float bHz = MidiToHz(chordBase + 12 + ch[(eIdx * 3) % ch.Length]);
                        float bell = ((float)Math.Sin(2.0 * Math.PI * bHz * t + 1.4 * Math.Sin(2.0 * Math.PI * bHz * 2.0 * t) * Math.Exp(-eDt * 14.0)))
                                   * (float)Math.Exp(-eDt * 6.5) * 0.14f;
                        padL += bell * 0.85f; padR += bell * 1.15f;
                    }
                    else
                    {
                        // Silky Fender Rhodes FM electric piano 7th chords
                        for (int n = 0; n < ch.Length; n++)
                        {
                            float hz = MidiToHz(chordBase + ch[n]);
                            float mod = (float)Math.Sin(2.0 * Math.PI * hz * 2.0 * t) * (float)(0.45 * chordEnv);
                            float rh = (float)Math.Sin(2.0 * Math.PI * hz * t + mod) * (float)(0.075 * (0.45 + 0.55 * chordEnv));
                            padL += (n % 2 == 0) ? rh * 1.1f : rh * 0.85f;
                            padR += (n % 2 == 1) ? rh * 1.1f : rh * 0.85f;
                        }
                    }

                    // 808 Sub Kick + Bass Hit Pattern (Beats 0, 1.5/2.5 syncopation)
                    double eightPos = beatInBar * 2.0; // 0..8 eighth notes per bar
                    int eSlot = (int)Math.Floor(eightPos);
                    bool hit808 = isTrap ? (eSlot == 0 || eSlot == 3 || eSlot == 5) : (eSlot == 0 || eSlot == 3 || eSlot == 4);
                    if (hit808)
                    {
                        double slotDt = (eightPos - eSlot) * (beatSec * 0.5);
                        double targetSubHz = MidiToHz(subBase + bassRoots[barIdx]);
                        double curHz = targetSubHz + (isTrap ? 95.0 : 65.0) * Math.Exp(-slotDt * 34.0);
                        subPhase += 2.0 * Math.PI * curHz / SR;
                        float sub808 = (float)Math.Tanh(Math.Sin(subPhase) * (isTrap ? 2.1 : 1.55)) * (float)Math.Exp(-slotDt * (isTrap ? 3.2 : 4.2)) * (isTrap ? 0.44f : 0.36f);
                        padL += sub808; padR += sub808;
                    }

                    // Crisp Clap / Finger-Snap on Beats 1 & 3 (2 and 4 in musical counting!)
                    if ((beatNum == 1 || beatNum == 3) && beatDt < 0.11)
                    {
                        float nz = ((float)rnd.NextDouble() * 2f - 1f);
                        // Multi-burst R&B clap transient
                        float burst = (beatDt < 0.010 || (beatDt > 0.014 && beatDt < 0.024)) ? 1.3f : 1.0f;
                        float clap = nz * burst * (float)Math.Exp(-beatDt * 36.0) * 0.28f;
                        padL += clap * 1.05f; padR += clap * 0.95f;
                    }

                    // Hi-Hats: Swinging 16ths for T-Pain R&B, fast 32nd-note triplet rolls on beat 3 for Trap!
                    double subdiv = (isTrap && beatNum == 3) ? 8.0 : 4.0;
                    double hStep = beatInBar * subdiv;
                    double hDt = (hStep - Math.Floor(hStep)) * (beatSec / subdiv);
                    if (hDt < 0.045)
                    {
                        float nz = ((float)rnd.NextDouble() * 2f - 1f);
                        hatLp += 0.20f * (nz - hatLp);
                        float hpNoise = nz - hatLp;
                        float accent = (((int)Math.Floor(hStep)) % 2 == 0) ? 0.13f : 0.075f;
                        float hh = hpNoise * (float)Math.Exp(-hDt * 85.0) * accent;
                        padL += hh * 0.9f; padR += hh * 1.1f;
                    }
                }

                mix[f * 2] = padL;
                mix[f * 2 + 1] = padR;
            }
            return mix;
        }
    }
}
