using System;
using System.Collections.Generic;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using NAudio.Wave;

namespace DiscordTalkboy
{
    public static class TalkboySynth
    {
        public static float[] Concat(params float[][] parts)
        {
            int total = 0;
            foreach (var p in parts) if (p != null) total += p.Length;
            float[] dst = new float[total];
            int pos = 0;
            foreach (var p in parts)
            {
                if (p != null && p.Length > 0) { Array.Copy(p, 0, dst, pos, p.Length); pos += p.Length; }
            }
            return dst;
        }

        public static float[] Silence(double sec) { return new float[(int)(48000 * sec) * 2]; }

        public static float[] GenerateSfx(string name)
        {
            string k = (name ?? "beep").ToLowerInvariant();
            if (k == "beep") return GenCensorBeep(0.68);
            if (k == "scratch") return GenRecordScratch();
            if (k == "roger") return GenRadioRoger();
            if (k == "boom") return GenVineBoom();
            if (k == "airhorn") return GenAirhorn();
            if (k == "dc") return GenDisconnect();
            if (k == "join") return GenDiscordJoin();
            if (k == "leave") return GenDiscordLeave();
            if (k == "knock") return GenDoorKnock();
            if (k == "c4") return GameAudioStings.GenCs2C4Detonation();
            if (k == "hev") return GameAudioStings.GenSourceHevFlatline();
            if (k == "dink") return GameAudioStings.GenCs2HeadshotDink();
            if (k == "flashbang") return GameAudioStings.GenCs2FlashbangTinnitus();
            if (k == "votekick" || k == "kick") return GameAudioStings.GenCs2VoteKick();
            if (k == "defuse") return GameAudioStings.GenCs2DefuseKit();
            if (k == "awp") return GameAudioStings.GenCs2AwpShot();
            if (k == "zeus") return GameAudioStings.GenCs2ZeusZap();
            if (k == "roundloss" || k == "loss") return GameAudioStings.GenCs2RoundLoss();
            if (k == "metachime") return StudioMemeEdits.GenMetaGlassesChime();
            if (k == "metashutter") return StudioMemeEdits.GenMetaShutter();
            if (k == "phonkdrop" || k == "slop") return StudioMemeEdits.GenPhonkSlopDrop(1.95);
            if (k == "bell") return GameAudioStings.GenSoulsYouDiedBell();
            if (k == "shield") return GameAudioStings.GenHaloShieldBreak();
            return GenCensorBeep(0.55);
        }

        public static float[] GenCensorBeep(double sec)
        {
            int frames = (int)(48000 * sec);
            float[] s = new float[frames * 2];
            int fade = Math.Min(240, frames / 4);
            for (int f = 0; f < frames; f++)
            {
                float env = (f < fade) ? ((float)f / fade) : ((f > frames - fade) ? ((float)(frames - f) / fade) : 1f);
                float v = (float)Math.Sin(2.0 * Math.PI * 1000.0 * f / 48000.0) * 0.65f * env;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenRadioRoger()
        {
            int frames = (int)(48000 * 0.22);
            float[] s = new float[frames * 2];
            var rnd = new Random(42);
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                float v = (t < 0.055) ? (float)Math.Sin(2.0 * Math.PI * 1850.0 * t) * 0.45f
                        : (t < 0.115) ? (float)Math.Sin(2.0 * Math.PI * 2450.0 * t) * 0.45f
                        : ((float)rnd.NextDouble() * 2f - 1f) * 0.24f * (float)Math.Max(0.0, 1.0 - (t - 0.115) / 0.105);
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenRadioPttStart()
        {
            int frames = (int)(48000 * 0.11);
            float[] s = new float[frames * 2];
            var rnd = new Random(7);
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                float v = (t < 0.045) ? (float)Math.Sin(2.0 * Math.PI * 1650.0 * t) * 0.35f
                        : ((float)rnd.NextDouble() * 2f - 1f) * 0.18f * (float)(1.0 - (t - 0.045) / 0.065);
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenRecordScratch()
        {
            int frames = (int)(48000 * 0.42);
            float[] s = new float[frames * 2];
            var rnd = new Random(99);
            double phase = 0;
            for (int f = 0; f < frames; f++)
            {
                double u = (double)f / frames;
                double freq = (u < 0.32) ? (220 + 1850 * (u / 0.32))
                            : (u < 0.55) ? (2070 - 1500 * ((u - 0.32) / 0.23))
                            : (1400 * Math.Pow(1.0 - (u - 0.55) / 0.45, 1.8) + 90);
                phase += 2.0 * Math.PI * freq / 48000.0;
                float env = (float)Math.Sin(Math.PI * Math.Min(1.0, u * 1.15)) * (float)(1.0 - 0.35 * u);
                float saw = (float)(2.0 * ((phase / (2.0 * Math.PI)) - Math.Floor(phase / (2.0 * Math.PI) + 0.5)));
                float grit = ((float)rnd.NextDouble() * 2f - 1f) * 0.18f;
                float v = (float)Math.Tanh((saw * 0.8f + grit) * 2.4f) * 0.72f * env;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenVineBoom()
        {
            int frames = (int)(48000 * 1.15);
            float[] s = new float[frames * 2];
            var rnd = new Random(101);
            double phase = 0;
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                double freq = 34.0 + 82.0 * Math.Exp(-t * 14.0);
                phase += 2.0 * Math.PI * freq / 48000.0;
                float sub = (float)Math.Sin(phase) * (float)Math.Exp(-t * 2.5);
                float hit = (t < 0.035) ? (((float)rnd.NextDouble() * 2f - 1f) * (float)(1.0 - t / 0.035) * 0.65f) : 0f;
                float v = (float)Math.Tanh((sub * 1.9f + hit) * 1.5f) * 0.86f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenAirhorn()
        {
            return Concat(GenHornNote(0.11), Silence(0.05), GenHornNote(0.11), Silence(0.05), GenHornNote(0.58));
        }

        private static float[] GenHornNote(double sec)
        {
            int frames = (int)(48000 * sec);
            float[] s = new float[frames * 2];
            double[] freqs = new double[] { 466.16, 471.0, 587.33, 932.33 };
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                double bend = (t < 0.04) ? (0.94 + 0.06 * (t / 0.04)) : 1.0;
                float acc = 0f;
                for (int k = 0; k < freqs.Length; k++)
                {
                    double p = t * freqs[k] * bend;
                    acc += (float)(2.0 * (p - Math.Floor(p + 0.5))) * (k == 3 ? 0.18f : 0.30f);
                }
                float env = (f < 200) ? (f / 200f) : ((f > frames - 800) ? (float)(frames - f) / 800f : 1f);
                float v = (float)Math.Tanh(acc * 2.2f) * 0.68f * env;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenDisconnect()
        {
            int frames = (int)(48000 * 0.36);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                float v = 0f;
                if (t < 0.14) v = (float)Math.Sin(2.0 * Math.PI * 520.0 * t) * 0.52f * (float)Math.Sin(Math.PI * t / 0.14);
                else if (t >= 0.16 && t < 0.34) v = (float)Math.Sin(2.0 * Math.PI * 330.0 * t) * 0.55f * (float)Math.Sin(Math.PI * (t - 0.16) / 0.18);
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenCodecBeep()
        {
            int frames = (int)(48000 * 0.16);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                double freq = (t < 0.055) ? 1480.0 : ((t < 0.08) ? 0.0 : 2120.0);
                float env = (freq > 0) ? (float)Math.Sin(Math.PI * ((t < 0.055 ? t / 0.055 : (t - 0.08) / 0.08))) : 0f;
                float v = (freq > 0) ? (float)Math.Sin(2.0 * Math.PI * freq * t) * 0.42f * env : 0f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenDiscordJoin()
        {
            int frames = (int)(48000 * 0.27);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                float v = 0f;
                if (t < 0.105)
                {
                    float env1 = (float)(Math.Sin(Math.PI * Math.Min(1.0, t / 0.012)) * Math.Exp(-t * 16.0));
                    v += ((float)Math.Sin(2.0 * Math.PI * 392.0 * t) + 0.22f * (float)Math.Sin(2.0 * Math.PI * 784.0 * t)) * env1 * 0.46f;
                }
                if (t >= 0.072)
                {
                    double u = t - 0.072;
                    float env2 = (float)(Math.Sin(Math.PI * Math.Min(1.0, u / 0.010)) * Math.Exp(-u * 13.5));
                    v += ((float)Math.Sin(2.0 * Math.PI * 523.25 * u) + 0.20f * (float)Math.Sin(2.0 * Math.PI * 1046.5 * u)) * env2 * 0.50f;
                }
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenDiscordLeave()
        {
            int frames = (int)(48000 * 0.29);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                float v = 0f;
                if (t < 0.105)
                {
                    float env1 = (float)(Math.Sin(Math.PI * Math.Min(1.0, t / 0.012)) * Math.Exp(-t * 16.0));
                    v += ((float)Math.Sin(2.0 * Math.PI * 493.88 * t) + 0.18f * (float)Math.Sin(2.0 * Math.PI * 987.77 * t)) * env1 * 0.44f;
                }
                if (t >= 0.076)
                {
                    double u = t - 0.076;
                    float env2 = (float)(Math.Sin(Math.PI * Math.Min(1.0, u / 0.012)) * Math.Exp(-u * 12.5));
                    v += ((float)Math.Sin(2.0 * Math.PI * 329.63 * u) + 0.22f * (float)Math.Sin(2.0 * Math.PI * 659.25 * u)) * env2 * 0.48f;
                }
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        public static float[] GenDoorKnock()
        {
            int frames = (int)(48000 * 0.52);
            float[] s = new float[frames * 2];
            var rnd = new Random(313);
            double[] hits = new double[] { 0.015, 0.175, 0.340 };
            for (int f = 0; f < frames; f++)
            {
                double t = f / 48000.0;
                float v = 0f;
                for (int h = 0; h < hits.Length; h++)
                {
                    double dt = t - hits[h];
                    if (dt >= 0.0 && dt < 0.13)
                    {
                        float thud = (float)Math.Sin(2.0 * Math.PI * (155.0 - 55.0 * Math.Min(1.0, dt * 18.0)) * dt) * (float)Math.Exp(-dt * 38.0);
                        float wood = (float)Math.Sin(2.0 * Math.PI * 285.0 * dt) * (float)Math.Exp(-dt * 55.0) * 0.55f;
                        float click = (((float)rnd.NextDouble() * 2f - 1f)) * (float)Math.Exp(-dt * 140.0) * 0.45f;
                        v += (thud + wood + click) * (h == 2 ? 0.72f : 0.62f);
                    }
                }
                v = (float)Math.Tanh(v * 1.35f) * 0.75f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            TalkboyDsp.ApplyRoommateDistance(s);
            return s;
        }

        public static float[] ApplyPersonaDsp(float[] raw, string persona)
        {
            if (raw == null || raw.Length < 480) return raw ?? new float[0];
            string p = (persona ?? "clean").ToLowerInvariant();
            if (p == "radio" || p == "sas")
            {
                TalkboyDsp.ApplyRadioPersona(raw, false);
                return Concat(GenRadioPttStart(), raw, GenRadioRoger());
            }
            if (p == "codec")
            {
                float[] pitched = TalkboyDsp.Process(raw, 0f, 1f, "normal", 0.89f, false, "all");
                TalkboyDsp.ApplyRadioPersona(pitched, false);
                return Concat(GenCodecBeep(), pitched);
            }
            if (p == "spartan")
            {
                return TalkboyDsp.Process(raw, 0f, 1f, "demon", 0.78f, false, "all");
            }
            if (p == "helmet")
            {
                float[] pitched = TalkboyDsp.Process(raw, 0f, 1f, "normal", 0.90f, false, "all");
                TalkboyDsp.ApplyHighPass(pitched, 220.0, 0.8);
                TalkboyDsp.ApplyLowPass(pitched, 4200.0, 0.8);
                TalkboyDsp.ApplyPeakingEq(pitched, 900.0, 1.4, 3.5);
                for (int i = 0; i < pitched.Length; i++) pitched[i] = (float)Math.Tanh(pitched[i] * 1.6f) * 0.90f;
                return pitched;
            }
            if (p == "holo")
            {
                float[] work = TalkboyDsp.Process(raw, 0f, 1f, "normal", 1.02f, false, "all");
                TalkboyDsp.ApplyHighPass(work, 180.0, 0.7);
                TalkboyDsp.ApplyPeakingEq(work, 3600.0, 1.0, 4.0);
                int d1 = 720, d2 = 1340, inF = work.Length / 2;
                float[] orig = (float[])work.Clone();
                for (int f = 0; f < inF; f++)
                {
                    float l = orig[f * 2] * 0.82f, r = orig[f * 2 + 1] * 0.82f;
                    if (f >= d1) { l += orig[(f - d1) * 2] * 0.28f; r += orig[(f - d1) * 2 + 1] * 0.14f; }
                    if (f >= d2) { l += orig[(f - d2) * 2] * 0.14f; r += orig[(f - d2) * 2 + 1] * 0.28f; }
                    work[f * 2] = Math.Max(-0.96f, Math.Min(0.96f, l));
                    work[f * 2 + 1] = Math.Max(-0.96f, Math.Min(0.96f, r));
                }
                return work;
            }
            if (p == "glados")
            {
                float[] work = TalkboyDsp.Process(raw, 0f, 1f, "normal", 0.98f, false, "all");
                int comb1 = 230, comb2 = 345;
                float[] b1 = new float[comb1], b2 = new float[comb2];
                int i1 = 0, i2 = 0;
                for (int i = 0; i < work.Length; i += 2)
                {
                    float m = (work[i] + work[i + 1]) * 0.5f;
                    float c1 = m + b1[i1] * 0.58f; b1[i1] = Math.Max(-1f, Math.Min(1f, c1)); i1 = (i1 + 1) % comb1;
                    float c2 = m + b2[i2] * 0.45f; b2[i2] = Math.Max(-1f, Math.Min(1f, c2)); i2 = (i2 + 1) % comb2;
                    float outS = (float)Math.Tanh((m * 0.48f + c1 * 0.34f + c2 * 0.26f) * 1.45f) * 0.88f;
                    work[i] = outS; work[i + 1] = outS;
                }
                TalkboyDsp.ApplyHighPass(work, 260.0, 0.8);
                TalkboyDsp.ApplyPeakingEq(work, 2900.0, 1.5, 4.5);
                return work;
            }
            if (p == "cowboy")
            {
                float[] work = TalkboyDsp.Process(raw, 0f, 1f, "normal", 0.93f, false, "all");
                TalkboyDsp.ApplyPeakingEq(work, 260.0, 1.0, 3.8);
                TalkboyDsp.ApplyPeakingEq(work, 2400.0, 1.2, 2.5);
                for (int i = 0; i < work.Length; i++) work[i] = (float)Math.Tanh(work[i] * 1.45f) * 0.90f;
                return work;
            }
            if (p == "xbox360") { TalkboyDsp.ApplyRadioPersona(raw, true); return raw; }
            if (p == "roommate") { TalkboyDsp.ApplyRoommateDistance(raw); return raw; }
            if (p == "robot") { TalkboyDsp.ApplyRobotPersona(raw); return raw; }
            if (p == "demon") return TalkboyDsp.Process(raw, 0f, 1f, "demon", 0.65f, false, "all");
            if (p == "chipmunk") return TalkboyDsp.Process(raw, 0f, 1f, "chipmunk", 1.38f, false, "all");
            if (p == "talkboy") return TalkboyDsp.Process(raw, 0f, 1f, "talkboy", 0.72f, false, "all");
            if (p == "deepfried") return TalkboyDsp.Process(raw, 0f, 1f, "deepfried", 1.0f, false, "all");
            if (p == "dying") return TalkboyDsp.Process(raw, 0f, 1f, "dying", 1.0f, false, "all");
            if (p == "mocking") return TalkboyDsp.Process(raw, 0f, 1f, "mocking", 1.0f, false, "all");
            if (p == "reverbslam") return TalkboyDsp.Process(raw, 0f, 1f, "reverbslam", 1.0f, false, "all");
            return TalkboyDsp.Process(raw, 0f, 1f, "normal", 1.0f, false, "all");
        }

        public static float[] SynthesizeOfflineSapi(string text, string voiceHint, string persona)
        {
            if (string.IsNullOrWhiteSpace(text)) return new float[0];
            if (text.Length > 260) text = text.Substring(0, 260);
            string p = (persona ?? "clean").ToLowerInvariant();

            float[] raw;
            using (var synth = new SpeechSynthesizer())
            using (var ms = new MemoryStream())
            {
                try
                {
                    string hint = (voiceHint ?? "david").ToLowerInvariant();
                    if (hint == "aria" || hint == "jenny" || hint == "kid" || hint == "k_heart" || hint == "k_bella" || hint == "k_emma") hint = "zira";
                    foreach (var v in synth.GetInstalledVoices())
                    {
                        if (v.Enabled && v.VoiceInfo.Name.ToLowerInvariant().Contains(hint))
                        {
                            synth.SelectVoice(v.VoiceInfo.Name);
                            break;
                        }
                    }
                }
                catch { }

                synth.Volume = 100;
                synth.Rate = (p == "chipmunk") ? 3 : (p == "demon" ? -2 : (p == "radio" ? 1 : 0));
                var fmt = new SpeechAudioFormatInfo(48000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                synth.SetOutputToAudioStream(ms, fmt);
                synth.Speak(text);
                synth.SetOutputToNull();

                byte[] pcm = ms.ToArray();
                int samples = pcm.Length / 2;
                raw = new float[samples * 2];
                for (int i = 0; i < samples; i++)
                {
                    float s = BitConverter.ToInt16(pcm, i * 2) / 32768f;
                    raw[i * 2] = s; raw[i * 2 + 1] = s;
                }
            }
            raw = TalkboyDsp.AutoTrimSilence(raw, 0.008f);
            return ApplyPersonaDsp(raw, p);
        }
    }

    public static class TalkboyDsp
    {
        public static void WritePcm16Wav(string path, float[] stereo48k)
        {
            using (var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 2)))
            {
                byte[] pcm = new byte[stereo48k.Length * 2];
                for (int i = 0; i < stereo48k.Length; i++)
                {
                    float s = stereo48k[i];
                    if (s > 1f) s = 1f; else if (s < -1f) s = -1f;
                    short v = (short)(s < 0f ? Math.Round(s * 32768f) : Math.Round(s * 32767f));
                    pcm[i * 2] = (byte)(v & 0xFF);
                    pcm[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                }
                writer.Write(pcm, 0, pcm.Length);
            }
        }

        public static float[] ConvertToStereo48k(byte[] rawBytes, int bytesRecorded, WaveFormat wf)
        {
            int ch = wf.Channels, sr = wf.SampleRate, frames = 0;
            float[] stereoSrc = null;
            bool isFloat32 = (wf.Encoding == WaveFormatEncoding.IeeeFloat && wf.BitsPerSample == 32);
            bool isPcm16 = (wf.Encoding == WaveFormatEncoding.Pcm && wf.BitsPerSample == 16);
            bool isPcm24 = (wf.Encoding == WaveFormatEncoding.Pcm && wf.BitsPerSample == 24);
            bool isPcm32 = (wf.Encoding == WaveFormatEncoding.Pcm && wf.BitsPerSample == 32);

            if (wf.Encoding == WaveFormatEncoding.Extensible)
            {
                WaveFormatExtensible wfe = wf as WaveFormatExtensible;
                Guid sub = (wfe != null) ? wfe.SubFormat : Guid.Empty;
                Guid ieeeGuid = new Guid("00000003-0000-0010-8000-00aa00389b71");
                Guid pcmGuid  = new Guid("00000001-0000-0010-8000-00aa00389b71");
                if (sub == ieeeGuid || (sub == Guid.Empty && wf.BitsPerSample == 32)) isFloat32 = true;
                else if (sub == pcmGuid || sub == Guid.Empty)
                {
                    if (wf.BitsPerSample == 16) isPcm16 = true;
                    else if (wf.BitsPerSample == 24) isPcm24 = true;
                    else if (wf.BitsPerSample == 32) isPcm32 = true;
                }
            }

            if (isFloat32 || isPcm16 || isPcm24 || isPcm32)
            {
                int bytesPerSample = isPcm16 ? 2 : (isPcm24 ? 3 : 4);
                frames = (bytesRecorded / bytesPerSample) / Math.Max(1, ch);
                stereoSrc = new float[frames * 2];
                for (int f = 0; f < frames; f++)
                {
                    int baseSample = f * ch;
                    float l = ReadNormalizedSample(rawBytes, baseSample, bytesPerSample, isFloat32, isPcm16, isPcm24);
                    float r = (ch >= 2) ? ReadNormalizedSample(rawBytes, baseSample + 1, bytesPerSample, isFloat32, isPcm16, isPcm24) : l;

                    // Multi-channel USB mixers & audio interfaces (3, 4, 6, 8+ ch: GoXLR, Rodecaster, Focusrite 4i4,
                    // Behringer UMC404, Yamaha AG06, Voicemeeter 8ch): fold auxiliary buses/inputs into L/R cleanly!
                    if (ch == 3)
                    {
                        float c = ReadNormalizedSample(rawBytes, baseSample + 2, bytesPerSample, isFloat32, isPcm16, isPcm24) * 0.707f;
                        l += c; r += c;
                    }
                    else if (ch == 4 || ch == 5)
                    {
                        l += ReadNormalizedSample(rawBytes, baseSample + 2, bytesPerSample, isFloat32, isPcm16, isPcm24) * 0.85f;
                        r += ReadNormalizedSample(rawBytes, baseSample + 3, bytesPerSample, isFloat32, isPcm16, isPcm24) * 0.85f;
                        if (ch == 5)
                        {
                            float c5 = ReadNormalizedSample(rawBytes, baseSample + 4, bytesPerSample, isFloat32, isPcm16, isPcm24) * 0.6f;
                            l += c5; r += c5;
                        }
                    }
                    else if (ch >= 6)
                    {
                        float c = ReadNormalizedSample(rawBytes, baseSample + 2, bytesPerSample, isFloat32, isPcm16, isPcm24) * 0.707f;
                        l += c; r += c;
                        for (int k = 4; k < ch; k++)
                        {
                            float extra = ReadNormalizedSample(rawBytes, baseSample + k, bytesPerSample, isFloat32, isPcm16, isPcm24) * 0.6f;
                            if ((k & 1) == 0) l += extra; else r += extra;
                        }
                    }

                    stereoSrc[f * 2] = Math.Max(-1f, Math.Min(1f, l));
                    stereoSrc[f * 2 + 1] = Math.Max(-1f, Math.Min(1f, r));
                }
            }
            else return new float[0];

            if (sr == 48000 || frames == 0) return stereoSrc;
            double ratio = (double)sr / 48000.0;
            int outFrames = (int)Math.Floor(frames / ratio);
            if (outFrames <= 0) return new float[0];
            float[] dst = new float[outFrames * 2];
            for (int i = 0; i < outFrames; i++)
            {
                double srcPos = i * ratio; int idx0 = (int)srcPos; int idx1 = Math.Min(idx0 + 1, frames - 1);
                float frac = (float)(srcPos - idx0);
                dst[i * 2] = stereoSrc[idx0 * 2] * (1f - frac) + stereoSrc[idx1 * 2] * frac;
                dst[i * 2 + 1] = stereoSrc[idx0 * 2 + 1] * (1f - frac) + stereoSrc[idx1 * 2 + 1] * frac;
            }
            return dst;
        }

        private static float ReadNormalizedSample(byte[] rawBytes, int sampleIndex, int bytesPerSample, bool isFloat32, bool isPcm16, bool isPcm24)
        {
            int byteOffset = sampleIndex * bytesPerSample;
            if (byteOffset < 0 || byteOffset + bytesPerSample > rawBytes.Length) return 0f;
            if (isFloat32)
            {
                float v = BitConverter.ToSingle(rawBytes, byteOffset);
                return (float.IsNaN(v) || float.IsInfinity(v)) ? 0f : v;
            }
            if (isPcm16) return BitConverter.ToInt16(rawBytes, byteOffset) / 32768f;
            if (isPcm24) return (rawBytes[byteOffset] | (rawBytes[byteOffset + 1] << 8) | ((sbyte)rawBytes[byteOffset + 2] << 16)) / 8388608f;
            return BitConverter.ToInt32(rawBytes, byteOffset) / 2147483648f;
        }

        public static float[] AutoTrimSilence(float[] stereo48k, float threshold)
        {
            if (stereo48k == null || stereo48k.Length < 4800) return stereo48k;
            int frames = stereo48k.Length / 2;
            int startF = -1, endF = -1;
            for (int f = 0; f < frames; f++)
            {
                if (Math.Max(Math.Abs(stereo48k[f * 2]), Math.Abs(stereo48k[f * 2 + 1])) >= threshold) { startF = f; break; }
            }
            if (startF < 0) return stereo48k; // entire clip below threshold — keep intact instead of collapsing to 1 sample
            for (int f = frames - 1; f >= startF; f--)
            {
                if (Math.Max(Math.Abs(stereo48k[f * 2]), Math.Abs(stereo48k[f * 2 + 1])) >= threshold) { endF = f; break; }
            }
            if (endF < startF) return stereo48k;
            int pad = 48000 * 65 / 1000;
            startF = Math.Max(0, startF - pad);
            endF = Math.Min(frames - 1, endF + pad);
            int lenF = endF - startF + 1;
            if (lenF < 2400) return stereo48k;
            float[] trimmed = new float[lenF * 2];
            Array.Copy(stereo48k, startF * 2, trimmed, 0, lenF * 2);
            return trimmed;
        }

        private static void ApplyBiquad(float[] stereo, double b0, double b1, double b2, double a1, double a2)
        {
            double x1L = 0, x2L = 0, y1L = 0, y2L = 0, x1R = 0, x2R = 0, y1R = 0, y2R = 0;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                double xL = stereo[i];
                double yL = b0 * xL + b1 * x1L + b2 * x2L - a1 * y1L - a2 * y2L;
                x2L = x1L; x1L = xL; y2L = y1L; y1L = yL; stereo[i] = (float)yL;

                double xR = stereo[i + 1];
                double yR = b0 * xR + b1 * x1R + b2 * x2R - a1 * y1R - a2 * y2R;
                x2R = x1R; x1R = xR; y2R = y1R; y1R = yR; stereo[i + 1] = (float)yR;
            }
        }

        public static void ApplyHighPass(float[] stereo, double freqHz, double q)
        {
            double w0 = 2.0 * Math.PI * freqHz / 48000.0, cosw = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q), a0 = 1.0 + alpha;
            ApplyBiquad(stereo, ((1.0 + cosw) / 2.0) / a0, (-(1.0 + cosw)) / a0, ((1.0 + cosw) / 2.0) / a0, (-2.0 * cosw) / a0, (1.0 - alpha) / a0);
        }

        public static void ApplyLowPass(float[] stereo, double freqHz, double q)
        {
            double w0 = 2.0 * Math.PI * freqHz / 48000.0, cosw = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q), a0 = 1.0 + alpha;
            ApplyBiquad(stereo, ((1.0 - cosw) / 2.0) / a0, (1.0 - cosw) / a0, ((1.0 - cosw) / 2.0) / a0, (-2.0 * cosw) / a0, (1.0 - alpha) / a0);
        }

        public static void ApplyPeakingEq(float[] stereo, double freqHz, double q, double gainDb)
        {
            double A = Math.Pow(10.0, gainDb / 40.0), w0 = 2.0 * Math.PI * freqHz / 48000.0, cosw = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q), a0 = 1.0 + alpha / A;
            ApplyBiquad(stereo, (1.0 + alpha * A) / a0, (-2.0 * cosw) / a0, (1.0 - alpha * A) / a0, (-2.0 * cosw) / a0, (1.0 - alpha / A) / a0);
        }

        public static void ApplyRoommateDistance(float[] stereo)
        {
            ApplyHighPass(stereo, 175.0, 0.707);
            ApplyLowPass(stereo, 6400.0, 0.707);
            ApplyPeakingEq(stereo, 1200.0, 0.9, -2.5);
            int inF = stereo.Length / 2;
            int d1 = 960, d2 = 1720, d3 = 2680;
            float[] orig = (float[])stereo.Clone();
            float lpL = 0f, lpR = 0f;
            for (int f = 0; f < inF; f++)
            {
                float wetL = 0f, wetR = 0f;
                if (f >= d1) { wetL += orig[(f - d1) * 2] * 0.11f; wetR += orig[(f - d1) * 2 + 1] * 0.09f; }
                if (f >= d2) { wetL += orig[(f - d2) * 2] * 0.08f; wetR += orig[(f - d2) * 2 + 1] * 0.10f; }
                if (f >= d3) { wetL += orig[(f - d3) * 2] * 0.05f; wetR += orig[(f - d3) * 2 + 1] * 0.05f; }
                lpL += 0.28f * (wetL - lpL);
                lpR += 0.28f * (wetR - lpR);
                stereo[f * 2] = Math.Max(-0.95f, Math.Min(0.95f, orig[f * 2] * 0.88f + lpL));
                stereo[f * 2 + 1] = Math.Max(-0.95f, Math.Min(0.95f, orig[f * 2 + 1] * 0.88f + lpR));
            }
        }

        public static void ApplyRadioPersona(float[] stereo, bool xbox360)
        {
            ApplyHighPass(stereo, xbox360 ? 420.0 : 350.0, 0.85);
            ApplyLowPass(stereo, xbox360 ? 2800.0 : 3200.0, 0.85);
            ApplyPeakingEq(stereo, 1750.0, 1.3, xbox360 ? 6.5 : 4.0);
            var rnd = new Random(17);
            float holdL = 0f, holdR = 0f, env = 0f;
            int step = xbox360 ? 5 : 1;
            float drive = xbox360 ? 6.5f : 2.8f, ceil = xbox360 ? 0.78f : 0.86f;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                if (((i / 2) % step) == 0) { holdL = stereo[i]; holdR = stereo[i + 1]; }
                float mag = Math.Max(Math.Abs(holdL), Math.Abs(holdR));
                env = (mag > env) ? (env * 0.85f + mag * 0.15f) : (env * 0.996f + mag * 0.004f);
                float noiseAmt = (env > 0.014f) ? (Math.Min(1f, env * 4f) * (xbox360 ? 0.014f : 0.009f)) : 0f;
                float noise = (noiseAmt > 0f) ? (((float)rnd.NextDouble() * 2f - 1f) * noiseAmt) : 0f;
                stereo[i] = (float)Math.Tanh((holdL + noise) * drive) * ceil;
                stereo[i + 1] = (float)Math.Tanh((holdR + noise) * drive) * ceil;
            }
        }

        public static void ApplyRobotPersona(float[] stereo)
        {
            int combLen = 400;
            float[] combL = new float[combLen], combR = new float[combLen];
            int cIdx = 0;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                double t = (i / 2) / 48000.0;
                float mod = 0.45f + 0.55f * (float)Math.Sin(2.0 * Math.PI * 72.0 * t);
                float l = stereo[i] * mod + combL[cIdx] * 0.64f;
                float r = stereo[i + 1] * mod + combR[cIdx] * 0.64f;
                combL[cIdx] = Math.Max(-1f, Math.Min(1f, l)); combR[cIdx] = Math.Max(-1f, Math.Min(1f, r));
                cIdx = (cIdx + 1) % combLen;
                stereo[i] = (float)Math.Tanh(l * 1.4f) * 0.86f;
                stereo[i + 1] = (float)Math.Tanh(r * 1.4f) * 0.86f;
            }
        }

        public static void ApplyVoiceFocusFilter(float[] stereo, string voiceBand)
        {
            if (stereo == null || stereo.Length < 4) return;
            string band = (voiceBand ?? "all").ToLowerInvariant();
            if (band == "deep") { ApplyHighPass(stereo, 85.0, 0.707); ApplyLowPass(stereo, 1800.0, 0.707); ApplyPeakingEq(stereo, 220.0, 1.0, 4.0); }
            else if (band == "high") { ApplyHighPass(stereo, 320.0, 0.8); ApplyLowPass(stereo, 4600.0, 0.707); ApplyPeakingEq(stereo, 1800.0, 1.1, 4.0); }
            else { ApplyHighPass(stereo, 95.0, 0.707); ApplyLowPass(stereo, 4200.0, 0.707); ApplyPeakingEq(stereo, 2200.0, 1.2, 2.5); }

            float env = 0f, gate = 1f, thresh = 0.012f;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                float mag = Math.Max(Math.Abs(stereo[i]), Math.Abs(stereo[i + 1]));
                env = (mag > env) ? (env * 0.85f + mag * 0.15f) : (env * 0.9992f + mag * 0.0008f);
                float targetGate = (env >= thresh) ? 1.0f : Math.Max(0.12f, (env / thresh) * (env / thresh));
                gate = gate * 0.985f + targetGate * 0.015f;
                stereo[i] *= gate; stereo[i + 1] *= gate;
            }
        }

        // Broadcast "Unnecessary Censorship" surgical bleep: preserves the first ~38ms leading consonant ("b-[BLEEP]")
        // and replaces the remainder of the word with a loudness-matched 1kHz broadcast bleep + cosine crossfades.
        public static void ApplySurgicalWordBleep(float[] stereo48k, double startSec, double endSec, bool keepFirstConsonant)
        {
            if (stereo48k == null || stereo48k.Length < 1920) return;
            int totalF = stereo48k.Length / 2;
            double totalDur = totalF / 48000.0;

            double sSec = Math.Max(0.0, startSec);
            double eSec = Math.Min(totalDur, endSec);
            if (eSec <= sSec + 0.02) return;

            if (keepFirstConsonant)
            {
                double wordDur = eSec - sSec;
                double keepSec = Math.Min(0.040, Math.Max(0.020, wordDur * 0.19));
                sSec += keepSec;
                eSec = Math.Min(totalDur, eSec + 0.028);
            }

            int sF = Math.Max(0, Math.Min(totalF - 480, (int)(sSec * 48000.0)));
            int eF = Math.Max(sF + 480, Math.Min(totalF, (int)(eSec * 48000.0)));
            int bleepF = eF - sF;
            if (bleepF < 3600) // minimum 75ms bleep so fast words still land clearly
            {
                eF = Math.Min(totalF, sF + 3600);
                bleepF = eF - sF;
            }
            if (bleepF < 480) return;

            int scanS = Math.Max(0, sF - 3600);
            int scanE = Math.Min(totalF, eF + 3600);
            float localPeak = 0f;
            for (int f = scanS; f < scanE; f++)
            {
                float m = Math.Max(Math.Abs(stereo48k[f * 2]), Math.Abs(stereo48k[f * 2 + 1]));
                if (m > localPeak) localPeak = m;
            }
            float amp = Math.Max(0.40f, Math.Min(0.76f, localPeak * 0.94f));
            int fadeF = Math.Min(288, bleepF / 4); // 6ms smooth cosine crossfade

            for (int i = 0; i < bleepF; i++)
            {
                int f = sF + i;
                double t = i / 48000.0;
                float tone = ((float)Math.Sin(2.0 * Math.PI * 1000.0 * t) + 0.08f * (float)Math.Sin(2.0 * Math.PI * 3000.0 * t)) * amp;
                float mix = 1.0f;
                if (i < fadeF) mix = 0.5f - 0.5f * (float)Math.Cos(Math.PI * i / fadeF);
                else if (i > bleepF - fadeF) mix = 0.5f - 0.5f * (float)Math.Cos(Math.PI * (bleepF - i) / fadeF);

                stereo48k[f * 2] = stereo48k[f * 2] * (1.0f - mix) + tone * mix;
                stereo48k[f * 2 + 1] = stereo48k[f * 2 + 1] * (1.0f - mix) + tone * mix;
            }
        }

        private static float[] ResampleMockingWobble(float[] src, double baseSpd)
        {
            int inF = src.Length / 2;
            if (inF < 16) return src;
            var outList = new List<float>((int)(inF * 2.4));
            double pos = 0.0;
            int outIdx = 0;
            int maxOut = Math.Min(48000 * 22, inF * 3);
            while (pos < inF - 2 && outIdx < maxOut)
            {
                double tOut = outIdx / 48000.0;
                // Irregular singsong SpongeBob pitch/tempo wobble (primary 3.7 Hz + secondary 1.6 Hz asymmetry)
                double wobble = 0.23 * Math.Sin(2.0 * Math.PI * 3.7 * tOut) + 0.07 * Math.Cos(2.0 * Math.PI * 1.6 * tOut);
                double instSpd = Math.Max(0.58, baseSpd * (1.04 + wobble));
                int idx = (int)pos;
                float frac = (float)(pos - idx);
                int i0 = Math.Max(0, idx - 1), i1 = Math.Min(inF - 1, idx), i2 = Math.Min(inF - 1, idx + 1), i3 = Math.Min(inF - 1, idx + 2);
                outList.Add(Cubic(src[i0 * 2], src[i1 * 2], src[i2 * 2], src[i3 * 2], frac));
                outList.Add(Cubic(src[i0 * 2 + 1], src[i1 * 2 + 1], src[i2 * 2 + 1], src[i3 * 2 + 1], frac));
                pos += instSpd;
                outIdx++;
            }
            return outList.ToArray();
        }

        private static float[] ApplyReverbSlam(float[] src)
        {
            int inF = src.Length / 2;
            if (inF < 480) return src;
            int slamWindow = Math.Min(inF, (int)(48000 * 0.36));
            int slamStart = Math.Max(0, inF - slamWindow);
            int tailF = (int)(48000 * 1.85);
            int totalF = inF + tailF;

            float[] dst = new float[totalF * 2];
            Array.Copy(src, dst, src.Length);

            // Feed ONLY the final word into a lush stereo stadium reverb tank + sub-bass impact drop
            float[] sendBuf = new float[totalF * 2];
            for (int f = slamStart; f < inF; f++)
            {
                float ramp = (f - slamStart < 360) ? ((f - slamStart) / 360f) : 1.0f;
                sendBuf[f * 2] = src[f * 2] * ramp;
                sendBuf[f * 2 + 1] = src[f * 2 + 1] * ramp;
                // Punch up the final dry word slightly
                dst[f * 2] = (float)Math.Tanh(dst[f * 2] * 1.35f) * 0.94f;
                dst[f * 2 + 1] = (float)Math.Tanh(dst[f * 2 + 1] * 1.35f) * 0.94f;
            }

            int d1 = 1789, d2 = 2903, d3 = 4211, d4 = 5879;
            float lpL = 0f, lpR = 0f;
            double subPhase = 0.0;

            for (int f = slamStart; f < totalF; f++)
            {
                float fbL = sendBuf[f * 2];
                float fbR = sendBuf[f * 2 + 1];
                if (f >= d1) { fbL += sendBuf[(f - d1) * 2 + 1] * 0.36f; fbR += sendBuf[(f - d1) * 2] * 0.34f; }
                if (f >= d2) { fbL += sendBuf[(f - d2) * 2] * 0.28f; fbR += sendBuf[(f - d2) * 2 + 1] * 0.30f; }
                if (f >= d3) { fbL += sendBuf[(f - d3) * 2 + 1] * 0.20f; fbR += sendBuf[(f - d3) * 2] * 0.19f; }
                if (f >= d4) { fbL += sendBuf[(f - d4) * 2] * 0.13f; fbR += sendBuf[(f - d4) * 2 + 1] * 0.14f; }

                lpL += 0.34f * (fbL - lpL);
                lpR += 0.34f * (fbR - lpR);
                sendBuf[f * 2] = Math.Max(-0.95f, Math.Min(0.95f, lpL));
                sendBuf[f * 2 + 1] = Math.Max(-0.95f, Math.Min(0.95f, lpR));

                // Subtle cinematic sub-bass thump right as the final word slams
                double dt = (f - slamStart) / 48000.0;
                float sub = 0f;
                if (dt < 0.55)
                {
                    double freq = 33.0 + 48.0 * Math.Exp(-dt * 12.0);
                    subPhase += 2.0 * Math.PI * freq / 48000.0;
                    sub = (float)Math.Sin(subPhase) * (float)Math.Exp(-dt * 5.2) * 0.34f;
                }

                float outL = dst[f * 2] + lpL * 0.52f + sub;
                float outR = dst[f * 2 + 1] + lpR * 0.52f + sub;
                dst[f * 2] = (float)Math.Tanh(outL * 1.08f) * 0.94f;
                dst[f * 2 + 1] = (float)Math.Tanh(outR * 1.08f) * 0.94f;
            }
            return dst;
        }

        private static float[] ResampleSpeedRamp(float[] src, double startSpd, double endSpd)
        {
            int inF = src.Length / 2;
            if (inF < 16) return src;
            var outList = new List<float>((int)(inF * 2.5));
            double pos = 0.0;
            int maxOut = Math.Min(48000 * 18, inF * 3), guard = 0;
            while (pos < inF - 2 && guard < maxOut)
            {
                double u = pos / (inF - 1);
                double spd = Math.Max(0.28, startSpd + (endSpd - startSpd) * u);
                int idx = (int)pos; float frac = (float)(pos - idx);
                int i0 = Math.Max(0, idx - 1), i1 = Math.Min(inF - 1, idx), i2 = Math.Min(inF - 1, idx + 1), i3 = Math.Min(inF - 1, idx + 2);
                outList.Add(Cubic(src[i0 * 2], src[i1 * 2], src[i2 * 2], src[i3 * 2], frac));
                outList.Add(Cubic(src[i0 * 2 + 1], src[i1 * 2 + 1], src[i2 * 2 + 1], src[i3 * 2 + 1], frac));
                pos += spd; guard++;
            }
            return outList.ToArray();
        }

        public static float[] Process(float[] rawStereo48k, float trimStart, float trimEnd, string fx, float speed, bool voiceFocus, string voiceBand)
        {
            if (rawStereo48k == null || rawStereo48k.Length < 4) return new float[0];
            int totalFrames = rawStereo48k.Length / 2;
            trimStart = Math.Max(0f, Math.Min(0.98f, trimStart));
            trimEnd = Math.Max(trimStart + 0.01f, Math.Min(1f, trimEnd));
            int sFrame = (int)(totalFrames * trimStart);
            int eFrame = Math.Max(sFrame + 1, (int)(totalFrames * trimEnd));
            int lenF = Math.Min(totalFrames - sFrame, eFrame - sFrame);

            float[] work = new float[lenF * 2];
            Array.Copy(rawStereo48k, sFrame * 2, work, 0, lenF * 2);

            if (voiceFocus) ApplyVoiceFocusFilter(work, voiceBand);

            string mode = (fx ?? "normal").ToLowerInvariant();
            float spd = Math.Max(0.40f, Math.Min(2.20f, speed));

            if (mode == "reverse")
            {
                int wf = work.Length / 2;
                float[] rev = new float[work.Length];
                for (int i = 0; i < wf; i++) { int src = wf - 1 - i; rev[i * 2] = work[src * 2]; rev[i * 2 + 1] = work[src * 2 + 1]; }
                work = rev;
            }
            if (mode == "stutter")
            {
                int wf = work.Length / 2, sliceF = Math.Min(wf, (int)(48000 * 0.17));
                if (sliceF > 1200)
                {
                    int repeats = 3;
                    float[] st = new float[(sliceF * repeats + wf) * 2];
                    int wp = 0;
                    for (int r = 0; r < repeats; r++)
                        for (int i = 0; i < sliceF; i++)
                        {
                            float env = (i > sliceF - 240) ? (float)(sliceF - i) / 240f : 1f;
                            st[wp++] = work[i * 2] * env; st[wp++] = work[i * 2 + 1] * env;
                        }
                    Array.Copy(work, 0, st, wp, work.Length);
                    work = st;
                }
            }

            if (mode == "dying") work = ResampleSpeedRamp(work, 1.05, 0.36);
            else if (mode == "ramp") work = ResampleSpeedRamp(work, 0.82, 1.88);
            else if (mode == "mocking")
            {
                work = ResampleMockingWobble(work, spd);
                ApplyHighPass(work, 195.0, 0.707);
                ApplyPeakingEq(work, 1650.0, 1.35, 5.5);
            }
            else if (Math.Abs(spd - 1.0f) > 0.005f)
            {
                int inF = work.Length / 2, outF = Math.Max(1, (int)(inF / spd));
                float[] resampled = new float[outF * 2];
                for (int i = 0; i < outF; i++)
                {
                    double pos = i * (double)spd; int idx = (int)pos; float frac = (float)(pos - idx);
                    int i0 = Math.Max(0, idx - 1), i1 = Math.Min(inF - 1, idx), i2 = Math.Min(inF - 1, idx + 1), i3 = Math.Min(inF - 1, idx + 2);
                    resampled[i * 2] = Cubic(work[i0 * 2], work[i1 * 2], work[i2 * 2], work[i3 * 2], frac);
                    resampled[i * 2 + 1] = Cubic(work[i0 * 2 + 1], work[i1 * 2 + 1], work[i2 * 2 + 1], work[i3 * 2 + 1], frac);
                }
                work = resampled;
            }

            if (mode == "fakelag")
            {
                int wf = work.Length / 2, pkt = 2640;
                var rnd = new Random(1337);
                float[] lag = new float[work.Length];
                for (int f = 0; f < wf; f += pkt)
                {
                    int len = Math.Min(pkt, wf - f);
                    double r = rnd.NextDouble();
                    if (r < 0.28) continue;
                    else if (r < 0.58 && f >= pkt) Array.Copy(work, (f - pkt) * 2, lag, f * 2, len * 2);
                    else Array.Copy(work, f * 2, lag, f * 2, len * 2);
                }
                work = lag;
            }

            if (mode == "talkboy" || mode == "dying")
            {
                float lpL = 0f, lpR = 0f, alpha = 0.52f;
                for (int i = 0; i < work.Length; i += 2)
                {
                    lpL += alpha * (work[i] - lpL); lpR += alpha * (work[i + 1] - lpR);
                    work[i] = (float)Math.Tanh(lpL * 1.25f) * 0.95f; work[i + 1] = (float)Math.Tanh(lpR * 1.25f) * 0.95f;
                }
            }
            if (mode == "demon")
            {
                float bassL = 0f, bassR = 0f, alpha = 0.045f;
                for (int i = 0; i < work.Length; i += 2)
                {
                    bassL += alpha * (work[i] - bassL); bassR += alpha * (work[i + 1] - bassR);
                    work[i] = (float)Math.Tanh((work[i] * 1.2f + bassL * 1.6f)) * 0.92f;
                    work[i + 1] = (float)Math.Tanh((work[i + 1] * 1.2f + bassR * 1.6f)) * 0.92f;
                }
                int d1 = 48000 * 145 / 1000, d2 = 48000 * 285 / 1000, inF = work.Length / 2;
                float[] rev = new float[(inF + d2 * 2) * 2];
                Array.Copy(work, rev, work.Length);
                for (int f = d1; f < inF + d2 * 2; f++)
                {
                    float eL = rev[(f - d1) * 2] * 0.34f + (f >= d2 ? rev[(f - d2) * 2] * 0.22f : 0f);
                    float eR = rev[(f - d1) * 2 + 1] * 0.34f + (f >= d2 ? rev[(f - d2) * 2 + 1] * 0.22f : 0f);
                    rev[f * 2] = Math.Max(-0.98f, Math.Min(0.98f, rev[f * 2] + eL));
                    rev[f * 2 + 1] = Math.Max(-0.98f, Math.Min(0.98f, rev[f * 2 + 1] + eR));
                }
                work = rev;
            }
            if (mode == "deepfried")
            {
                float bassL = 0f, bassR = 0f, alpha = 0.05f;
                for (int i = 0; i < work.Length; i += 2)
                {
                    bassL += alpha * (work[i] - bassL); bassR += alpha * (work[i + 1] - bassR);
                    work[i] = (float)Math.Tanh((work[i] + bassL * 2.5f) * 7.5f) * 0.76f;
                    work[i + 1] = (float)Math.Tanh((work[i + 1] + bassR * 2.5f) * 7.5f) * 0.76f;
                }
            }
            if (mode == "echo")
            {
                int delayF = 48000 * 230 / 1000, tailF = delayF * 4, inF = work.Length / 2;
                float[] echoed = new float[(inF + tailF) * 2];
                Array.Copy(work, echoed, work.Length);
                for (int f = delayF; f < inF + tailF; f++)
                {
                    echoed[f * 2] = Math.Max(-0.98f, Math.Min(0.98f, echoed[f * 2] + echoed[(f - delayF) * 2] * 0.50f));
                    echoed[f * 2 + 1] = Math.Max(-0.98f, Math.Min(0.98f, echoed[f * 2 + 1] + echoed[(f - delayF) * 2 + 1] * 0.50f));
                }
                work = echoed;
            }
            if (mode == "reverbslam")
            {
                work = ApplyReverbSlam(work);
            }

            if (mode != "deepfried")
            {
                float peak = 0f;
                for (int i = 0; i < work.Length; i++) { float a = Math.Abs(work[i]); if (a > peak) peak = a; }
                if (peak > 0.005f && peak < 0.85f)
                {
                    float gain = Math.Min(12.0f, 0.88f / peak);
                    for (int i = 0; i < work.Length; i++) work[i] *= gain;
                }
            }

            int fadeF = Math.Min(work.Length / 4, 240);
            for (int f = 0; f < fadeF; f++)
            {
                float k = (float)f / fadeF;
                work[f * 2] *= k; work[f * 2 + 1] *= k;
                int ef = (work.Length / 2) - 1 - f;
                work[ef * 2] *= k; work[ef * 2 + 1] *= k;
            }
            return work;
        }

        private static float Cubic(float y0, float y1, float y2, float y3, float mu)
        {
            float mu2 = mu * mu, a0 = y3 - y2 - y0 + y1, a1 = y0 - y1 - a0, a2 = y2 - y0, a3 = y1;
            float v = a0 * mu * mu2 + a1 * mu2 + a2 * mu + a3;
            return v > 1f ? 1f : (v < -1f ? -1f : v);
        }

        public static float[] ComputeWaveformPeaks(float[] stereo48k, int bars)
        {
            float[] peaks = new float[bars];
            if (stereo48k == null || stereo48k.Length < 2) return peaks;
            int frames = stereo48k.Length / 2, step = Math.Max(1, frames / bars);
            for (int b = 0; b < bars; b++)
            {
                int start = b * step, end = Math.Min(frames, start + step);
                float max = 0f;
                for (int f = start; f < end; f += Math.Max(1, step / 24))
                {
                    float v = Math.Max(Math.Abs(stereo48k[f * 2]), Math.Abs(stereo48k[f * 2 + 1]));
                    if (v > max) max = v;
                }
                peaks[b] = (float)Math.Round(Math.Min(1f, max), 3);
            }
            return peaks;
        }
    }
}
