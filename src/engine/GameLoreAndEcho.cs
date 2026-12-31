using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DiscordTalkboy
{
    public class GameLoreLine
    {
        public string Tag;
        public string Text;
        public string Voice;
        public string Persona;
        public string Style;
        public string PostSting; // optional authentic game SFX tail ("c4", "hev", "bell", "shield", "dink")
        public string TriggerWords; // optional comma-separated situational match words
    }

    public class GameLoreProfile
    {
        public string Id;
        public string Title;
        public string ShortBadge;
        public int[] SteamAppIds;
        public string[] ProcessNames;
        public string[] LoreKeywords;
        public string[] Stings; // authentic procedural game audio edits on their real voice ("c4", "hev", "flashbang", "dink", "bell", "shield", "alert")
        public GameLoreLine[] Lines;
    }

    // Authentic Procedural In-Game Sound Design Stings (spliced directly onto real 1.0x voice clips — ZERO robot TTS!)
    public static class GameAudioStings
    {
        private const int SR = 48000;

        // 1. Half-Life / Valve Source Engine HEV Suit Death Flatline ("beep-beep-beep-BEEEEEEEEEEP")
        public static float[] GenSourceHevFlatline()
        {
            int frames = (int)(SR * 1.62);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                bool on = (t >= 0.02 && t < 0.11) ||
                          (t >= 0.18 && t < 0.27) ||
                          (t >= 0.34 && t < 0.43) ||
                          (t >= 0.51 && t < 1.56);
                if (!on) continue;

                float env = 1.0f;
                if (t >= 0.51)
                {
                    double dt = t - 0.51;
                    if (dt < 0.006) env = (float)(dt / 0.006);
                    else if (t > 1.38) env = (float)Math.Max(0.0, (1.56 - t) / 0.18);
                }
                // Authentic GoldSrc / Source 2 medical monitor tone (988 Hz B5 + subtle 2nd harmonic)
                float tone = ((float)Math.Sin(2.0 * Math.PI * 988.0 * t)
                            + 0.14f * (float)Math.Sin(2.0 * Math.PI * 1976.0 * t)) * 0.46f * env;
                s[f * 2] = tone;
                s[f * 2 + 1] = tone;
            }
            return s;
        }

        // 2. Counter-Strike C4 Accelerating Plant Beep -> Detonation Sub-Blast!
        public static float[] GenCs2C4Detonation()
        {
            double[] beepTimes = new double[] { 0.02, 0.29, 0.50, 0.66, 0.78, 0.87, 0.94, 1.00, 1.05 };
            int frames = (int)(SR * 2.05);
            float[] s = new float[frames * 2];
            var rnd = new Random(7355608); // 7355608 = iconic CS C4 bomb code!
            double boomPhase = 0.0;

            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;

                // Crisp 3160 Hz C4 piezo ticks accelerating into detonation
                for (int b = 0; b < beepTimes.Length; b++)
                {
                    double dt = t - beepTimes[b];
                    if (dt >= 0.0 && dt < 0.042)
                    {
                        float env = (dt < 0.002) ? (float)(dt / 0.002) : (float)Math.Exp(-dt * 42.0);
                        v += ((float)Math.Sin(2.0 * Math.PI * 3160.0 * dt)
                            + 0.22f * (float)Math.Sin(2.0 * Math.PI * 6320.0 * dt)) * env * 0.48f;
                    }
                }

                // C4 explosion at t = 1.10s
                if (t >= 1.10)
                {
                    double bt = t - 1.10;
                    double subFreq = 32.0 + 95.0 * Math.Exp(-bt * 16.0);
                    boomPhase += 2.0 * Math.PI * subFreq / SR;
                    float sub = (float)Math.Sin(boomPhase) * (float)Math.Exp(-bt * 3.1) * 1.15f;
                    float crunch = (((float)rnd.NextDouble() * 2f - 1f)) * (float)Math.Exp(-bt * 7.5) * 0.85f;
                    v += sub + crunch;
                }

                v = (float)Math.Tanh(v * 1.35f) * 0.88f;
                s[f * 2] = v;
                s[f * 2 + 1] = v;
            }
            return s;
        }

        // 3. CS2 Full-White Flashbang Concussion Pop + Underwater Muffled Voice + 2950 Hz Tinnitus Ring!
        public static float[] ApplyCs2FlashbangMuffle(float[] rawStereo)
        {
            if (rawStereo == null || rawStereo.Length < 9600) return GenSourceHevFlatline();
            float[] clean = TalkboyDsp.AutoTrimSilence(rawStereo, 0.014f);
            int inF = clean.Length / 2;
            int splitF = Math.Max(2400, Math.Min((int)(SR * 0.85), (int)(inF * 0.38)));
            int tailF = (int)(SR * 0.85);
            int totalF = inF + tailF;

            // Create low-passed underwater version of the second half of their real voice!
            int remF = inF - splitF;
            float[] muffledVoice = new float[Math.Max(2, remF * 2)];
            if (remF > 0)
            {
                Array.Copy(clean, splitF * 2, muffledVoice, 0, remF * 2);
                TalkboyDsp.ApplyLowPass(muffledVoice, 310.0, 0.75);
                TalkboyDsp.ApplyLowPass(muffledVoice, 360.0, 0.75);
            }

            float[] outBuf = new float[totalF * 2];
            Array.Copy(clean, 0, outBuf, 0, splitF * 2);

            var rnd = new Random(2950);
            for (int f = splitF; f < totalF; f++)
            {
                double dt = (f - splitF) / (double)SR;
                float l = 0f, r = 0f;

                int mf = f - splitF;
                if (mf < remF)
                {
                    l += muffledVoice[mf * 2] * 0.65f;
                    r += muffledVoice[mf * 2 + 1] * 0.65f;
                }

                // Sharp flashbang concussion snap at dt = 0..0.14s
                if (dt < 0.16)
                {
                    float pop = (((float)rnd.NextDouble() * 2f - 1f) * 0.9f
                               + (float)Math.Sin(2.0 * Math.PI * (140.0 * Math.Exp(-dt * 22.0) + 45.0) * dt) * 0.8f)
                               * (float)Math.Exp(-dt * 26.0);
                    l += pop; r += pop;
                }

                // Authentic CS flashbang 2945 Hz tinnitus ear-ring fading smoothly out
                double totalRemSec = (totalF - splitF) / (double)SR;
                float ringEnv = (float)(Math.Min(1.0, dt / 0.03) * Math.Exp(-dt * 1.35) * Math.Max(0.0, 1.0 - dt / totalRemSec));
                float ring = (float)Math.Sin(2.0 * Math.PI * 2945.0 * dt) * 0.24f * ringEnv;
                l += ring; r += ring;

                outBuf[f * 2] = (float)Math.Tanh(l * 1.15f) * 0.90f;
                outBuf[f * 2 + 1] = (float)Math.Tanh(r * 1.15f) * 0.90f;
            }
            return outBuf;
        }

        // 4. CS2 Helmet Headshot Double-Dink ("CRACK-DINK!") cutting a sentence clean off!
        public static float[] GenCs2HeadshotDink()
        {
            int frames = (int)(SR * 0.38);
            float[] s = new float[frames * 2];
            var rnd = new Random(1337);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                // Kevlar helmet metallic ring (2380 Hz + 3710 Hz + 5140 Hz inharmonic bell) + crisp impact transient
                float bell = ((float)Math.Sin(2.0 * Math.PI * 2380.0 * t) * 0.42f
                            + (float)Math.Sin(2.0 * Math.PI * 3715.0 * t) * 0.34f
                            + (float)Math.Sin(2.0 * Math.PI * 5140.0 * t) * 0.20f) * (float)Math.Exp(-t * 22.0);
                float crack = (t < 0.045) ? (((float)rnd.NextDouble() * 2f - 1f) * (float)Math.Exp(-t * 75.0) * 0.85f) : 0f;
                float thud = (float)Math.Sin(2.0 * Math.PI * 135.0 * t) * (float)Math.Exp(-t * 40.0) * 0.55f;
                float v = (float)Math.Tanh((bell + crack + thud) * 1.45f) * 0.86f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 5. Souls / Elden Ring "YOU DIED" Deep Cathedral Doom Bell + Sub Impact
        public static float[] GenSoulsYouDiedBell()
        {
            int frames = (int)(SR * 1.85);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float env = (float)(Math.Min(1.0, t / 0.008) * Math.Exp(-t * 1.85));
                // Dark D2 + A2 + F3 + inharmonic tubular bell strike
                float bell = (float)(
                    Math.Sin(2.0 * Math.PI * 73.42 * t) * 0.52 +
                    Math.Sin(2.0 * Math.PI * 146.83 * t) * 0.36 +
                    Math.Sin(2.0 * Math.PI * 220.00 * t) * 0.24 +
                    Math.Sin(2.0 * Math.PI * 408.50 * t) * Math.Exp(-t * 3.5) * 0.22 +
                    Math.Sin(2.0 * Math.PI * 622.25 * t) * Math.Exp(-t * 5.5) * 0.14
                );
                float sub = (float)Math.Sin(2.0 * Math.PI * (42.0 + 36.0 * Math.Exp(-t * 12.0)) * t) * (float)Math.Exp(-t * 3.2) * 0.55f;
                float v = (float)Math.Tanh((bell * env + sub) * 1.30f) * 0.86f;
                s[f * 2] = v * 0.96f;
                s[f * 2 + 1] = v * 1.04f;
            }
            return s;
        }

        // 6. Halo Mjolnir Low-Shield Warning ("beep-beep-beep-POP!")
        public static float[] GenHaloShieldBreak()
        {
            int frames = (int)(SR * 1.05);
            float[] s = new float[frames * 2];
            var rnd = new Random(117);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;
                if (t < 0.54)
                {
                    double cyc = t % 0.135;
                    if (cyc < 0.068)
                    {
                        float env = (float)Math.Sin(Math.PI * (cyc / 0.068));
                        v += ((float)Math.Sin(2.0 * Math.PI * 1568.0 * t) + 0.25f * (float)Math.Sin(2.0 * Math.PI * 3136.0 * t)) * env * 0.42f;
                    }
                }
                else
                {
                    double dt = t - 0.54;
                    float zap = (((float)rnd.NextDouble() * 2f - 1f) * 0.65f
                               + (float)Math.Sin(2.0 * Math.PI * (880.0 * Math.Exp(-dt * 9.0) + 90.0) * dt) * 0.60f)
                               * (float)Math.Exp(-dt * 7.5);
                    v += zap;
                }
                v = (float)Math.Tanh(v * 1.3f) * 0.84f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 7. Stealth "!" Alert Synth Hit
        public static float[] GenStealthAlertHit()
        {
            int frames = (int)(SR * 0.48);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                double sweep = (t < 0.07) ? (580.0 + 980.0 * (t / 0.07)) : 1560.0;
                float env = (float)(Math.Min(1.0, t / 0.004) * Math.Exp(-t * 7.2));
                float stab = (float)(Math.Sin(2.0 * Math.PI * sweep * t) * 0.45
                                   + Math.Sin(2.0 * Math.PI * sweep * 1.5 * t) * 0.32
                                   + Math.Sin(2.0 * Math.PI * sweep * 2.0 * t) * 0.20) * env;
                float v = (float)Math.Tanh(stab * 1.7f) * 0.84f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 8. Standalone CS2 Flashbang Concussion Pop + 2945 Hz Tinnitus Ear-Ring
        public static float[] GenCs2FlashbangTinnitus()
        {
            int frames = (int)(SR * 1.75);
            float[] s = new float[frames * 2];
            var rnd = new Random(2945);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;
                if (t < 0.16)
                {
                    v += (((float)rnd.NextDouble() * 2f - 1f) * 0.92f
                        + (float)Math.Sin(2.0 * Math.PI * (145.0 * Math.Exp(-t * 22.0) + 46.0) * t) * 0.82f)
                        * (float)Math.Exp(-t * 24.0);
                }
                float ringEnv = (float)(Math.Min(1.0, t / 0.025) * Math.Exp(-t * 1.15) * Math.Max(0.0, 1.0 - t / 1.75));
                v += (float)Math.Sin(2.0 * Math.PI * 2945.0 * t) * 0.28f * ringEnv;
                v = (float)Math.Tanh(v * 1.18f) * 0.86f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 9. Fake CS2 Vote-Kick Ballot Chime + Rapid F1 Yes Votes (instant Discord VC panic!)
        public static float[] GenCs2VoteKick()
        {
            int frames = (int)(SR * 1.65);
            float[] s = new float[frames * 2];
            // Vote popup chime at 0.02s, then 4 teammates slamming F1 (ascending crisp UI ticks!)
            double[] f1Times = new double[] { 0.42, 0.68, 0.88, 1.03 };
            double[] f1Freqs = new double[] { 784.0, 880.0, 987.77, 1174.66 };
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;

                // Source 2 vote popup double-tone alert
                if (t >= 0.02 && t < 0.13)
                {
                    double dt = t - 0.02;
                    v += ((float)Math.Sin(2.0 * Math.PI * 523.25 * dt) * 0.45f
                        + (float)Math.Sin(2.0 * Math.PI * 659.25 * dt) * 0.25f) * (float)Math.Exp(-dt * 18.0);
                }
                else if (t >= 0.14 && t < 0.30)
                {
                    double dt = t - 0.14;
                    v += ((float)Math.Sin(2.0 * Math.PI * 698.46 * dt) * 0.45f
                        + (float)Math.Sin(2.0 * Math.PI * 1046.5 * dt) * 0.20f) * (float)Math.Exp(-dt * 14.0);
                }

                // Rapid F1 "YES" ticks
                for (int k = 0; k < f1Times.Length; k++)
                {
                    double dt = t - f1Times[k];
                    if (dt >= 0.0 && dt < 0.085)
                    {
                        float env = (dt < 0.003) ? (float)(dt / 0.003) : (float)Math.Exp(-dt * 30.0);
                        v += ((float)Math.Sin(2.0 * Math.PI * f1Freqs[k] * dt)
                            + 0.24f * (float)Math.Sin(2.0 * Math.PI * f1Freqs[k] * 2.0 * dt)) * env * 0.50f;
                    }
                }

                // Vote passed boot chord at 1.24s
                if (t >= 1.24)
                {
                    double dt = t - 1.24;
                    float env = (float)(Math.Min(1.0, dt / 0.008) * Math.Exp(-dt * 5.2));
                    v += ((float)Math.Sin(2.0 * Math.PI * 196.0 * dt) * 0.45f
                        + (float)Math.Sin(2.0 * Math.PI * 146.83 * dt) * 0.40f
                        + (float)Math.Sin(2.0 * Math.PI * 587.33 * dt) * 0.18f) * env;
                }

                v = (float)Math.Tanh(v * 1.28f) * 0.85f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 10. CS2 Defusal Kit Wire-Snip Chirp -> Tension Pulse -> Defused Confirmation Chime
        public static float[] GenCs2DefuseKit()
        {
            int frames = (int)(SR * 1.35);
            float[] s = new float[frames * 2];
            var rnd = new Random(5050);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;

                // Crisp CT kit clip activate
                if (t >= 0.02 && t < 0.09)
                {
                    double dt = t - 0.02;
                    v += (float)Math.Sin(2.0 * Math.PI * 1240.0 * dt) * (float)Math.Exp(-dt * 38.0) * 0.42f;
                }
                if (t >= 0.08 && t < 0.14)
                {
                    double dt = t - 0.08;
                    v += (((float)rnd.NextDouble() * 2f - 1f) * 0.55f) * (float)Math.Exp(-dt * 65.0);
                }

                // Rapid kit wire-probe ticks
                double[] ticks = new double[] { 0.24, 0.40, 0.54, 0.67, 0.78 };
                for (int i = 0; i < ticks.Length; i++)
                {
                    double dt = t - ticks[i];
                    if (dt >= 0.0 && dt < 0.036)
                    {
                        v += (float)Math.Sin(2.0 * Math.PI * (2400.0 + i * 160.0) * dt) * (float)Math.Exp(-dt * 55.0) * 0.34f;
                    }
                }

                // Clean triumphant defuse confirm chord (C6 + E6 + G6)
                if (t >= 0.90)
                {
                    double dt = t - 0.90;
                    float env = (float)(Math.Min(1.0, dt / 0.008) * Math.Exp(-dt * 4.5));
                    v += ((float)Math.Sin(2.0 * Math.PI * 1046.5 * dt) * 0.34f
                        + (float)Math.Sin(2.0 * Math.PI * 1318.5 * dt) * 0.28f
                        + (float)Math.Sin(2.0 * Math.PI * 1568.0 * dt) * 0.24f) * env;
                }

                v = (float)Math.Tanh(v * 1.25f) * 0.85f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 11. CS2 AWP Boom Shot + Crisp Metallic Bolt-Action Re-Chamber ("BOOM ... chk-chk!")
        public static float[] GenCs2AwpShot()
        {
            int frames = (int)(SR * 1.28);
            float[] s = new float[frames * 2];
            var rnd = new Random(4750);
            double subPhase = 0.0;
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;

                // Supersonic crack + heavy cannon boom
                if (t < 0.62)
                {
                    double sf = 38.0 + 160.0 * Math.Exp(-t * 28.0);
                    subPhase += 2.0 * Math.PI * sf / SR;
                    float sub = (float)Math.Sin(subPhase) * (float)Math.Exp(-t * 6.5) * 1.15f;
                    float crack = ((float)rnd.NextDouble() * 2f - 1f) * (float)Math.Exp(-t * 14.0) * 0.95f;
                    float snap = (t < 0.028) ? ((float)rnd.NextDouble() * 2f - 1f) * 0.95f : 0f;
                    v += sub + crack * 0.72f + snap * 0.45f;
                }

                // Metallic bolt cycle at 0.72s & 0.89s
                double[] clicks = new double[] { 0.72, 0.89 };
                double[] cFreqs = new double[] { 2150.0, 2680.0 };
                for (int i = 0; i < clicks.Length; i++)
                {
                    double dt = t - clicks[i];
                    if (dt >= 0.0 && dt < 0.085)
                    {
                        float metal = (float)Math.Sin(2.0 * Math.PI * cFreqs[i] * dt) * 0.24f
                                    + (((float)rnd.NextDouble() * 2f - 1f) * 0.50f);
                        v += metal * (float)Math.Exp(-dt * 42.0) * 0.55f;
                    }
                }

                v = (float)Math.Tanh(v * 1.45f) * 0.88f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 12. CS2 Zeus x27 Electric Arc Zap
        public static float[] GenCs2ZeusZap()
        {
            int frames = (int)(SR * 0.58);
            float[] s = new float[frames * 2];
            var rnd = new Random(27);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float env = (float)(Math.Min(1.0, t / 0.005) * Math.Exp(-t * 5.8));
                float saw = (float)(2.0 * ((t * 140.0) - Math.Floor(t * 140.0 + 0.5)));
                float buzz = (float)Math.Sin(2.0 * Math.PI * 1950.0 * t + 4.5 * saw) * 0.45f;
                float arc = (((float)rnd.NextDouble() * 2f - 1f) * ((f % 31 < 8) ? 0.95f : 0.22f)) * 0.65f;
                float thud = (float)Math.Sin(2.0 * Math.PI * (120.0 * Math.Exp(-t * 16.0) + 45.0) * t) * 0.42f;
                float v = (float)Math.Tanh((buzz + arc + thud) * env * 1.65f) * 0.84f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // 13. CS2 Round-Loss Low Brass Defeat Sting
        public static float[] GenCs2RoundLoss()
        {
            int frames = (int)(SR * 1.35);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                double noteHz = (t < 0.34) ? 146.83 : ((t < 0.68) ? 138.59 : 110.00); // D3 -> C#3 -> A2 doom descent
                double localT = (t < 0.34) ? t : ((t < 0.68) ? (t - 0.34) : (t - 0.68));
                double dur = (t < 0.68) ? 0.34 : 0.67;
                float env = (float)(Math.Min(1.0, localT / 0.018) * Math.Exp(-localT * (t < 0.68 ? 2.4 : 2.9)) * Math.Max(0.0, 1.0 - (localT / dur) * 0.35));
                float saw1 = (float)(2.0 * ((t * noteHz) - Math.Floor(t * noteHz + 0.5)));
                float saw2 = (float)(2.0 * ((t * noteHz * 1.006) - Math.Floor(t * noteHz * 1.006 + 0.5)));
                float sub = (float)Math.Sin(2.0 * Math.PI * noteHz * 0.5 * t) * 0.55f;
                float v = (float)Math.Tanh(((saw1 + saw2) * 0.24f + sub) * env * 1.55f) * 0.84f;
                s[f * 2] = v * 0.96f; s[f * 2 + 1] = v * 1.04f;
            }
            return s;
        }

        public static float[] GenerateById(string stingId)
        {
            string k = (stingId ?? "").Trim().ToLowerInvariant();
            if (k == "c4") return GenCs2C4Detonation();
            if (k == "hev") return GenSourceHevFlatline();
            if (k == "dink") return GenCs2HeadshotDink();
            if (k == "flashbang") return GenCs2FlashbangTinnitus();
            if (k == "votekick" || k == "kick") return GenCs2VoteKick();
            if (k == "defuse") return GenCs2DefuseKit();
            if (k == "awp") return GenCs2AwpShot();
            if (k == "zeus") return GenCs2ZeusZap();
            if (k == "roundloss" || k == "loss") return GenCs2RoundLoss();
            if (k == "bell") return GenSoulsYouDiedBell();
            if (k == "shield") return GenHaloShieldBreak();
            if (k == "alert") return GenStealthAlertHit();
            return GenSourceHevFlatline();
        }

        // Splices a real 1.0x spoken clip straight into an authentic game audio sting (e.g. "I'm dead" -> Source HEV Flatline!)
        public static float[] RenderRealVoiceWithGameSting(float[] cleanVoiceStereo, string stingId, out string labelOut)
        {
            string k = (stingId ?? "hev").Trim().ToLowerInvariant();
            if (k == "flashbang")
            {
                labelOut = "CS2 FLASHBANG TINNITUS";
                return ApplyCs2FlashbangMuffle(cleanVoiceStereo);
            }

            // Cap voice setup to max 1.85s at crisp 1.0x speed so the punchline hits fast!
            float[] trimmed = TalkboyDsp.AutoTrimSilence(cleanVoiceStereo, 0.014f);
            int maxF = Math.Min(trimmed.Length / 2, (int)(SR * 1.85));
            if (maxF < 2400)
            {
                labelOut = "GAME STING: " + k.ToUpperInvariant();
                return GenerateById(k);
            }

            float[] voiceCut = new float[maxF * 2];
            Array.Copy(trimmed, 0, voiceCut, 0, maxF * 2);
            for (int f = 0; f < Math.Min(192, maxF / 4); f++)
            {
                int ef = maxF - 1 - f;
                float fade = f / 192f;
                voiceCut[ef * 2] *= fade;
                voiceCut[ef * 2 + 1] *= fade;
            }

            labelOut = (k == "c4") ? "CS2 C4 DETONATION CUT"
                     : (k == "hev") ? "SOURCE HEV FLATLINE CUT"
                     : (k == "dink") ? "CS2 DOUBLE-DINK CUT"
                     : (k == "votekick" || k == "kick") ? "CS2 VOTE-KICK F1 CUT"
                     : (k == "defuse") ? "CS2 DEFUSE KIT CUT"
                     : (k == "awp") ? "CS2 AWP BOLT CUT"
                     : (k == "zeus") ? "CS2 ZEUS ZAP CUT"
                     : (k == "roundloss" || k == "loss") ? "CS2 ROUND-LOSS CUT"
                     : (k == "bell") ? "YOU DIED DOOM CUT"
                     : (k == "shield") ? "MJOLNIR SHIELD-BREAK CUT"
                     : "CAUGHT ALERT (!) CUT";

            return TalkboySynth.Concat(voiceCut, GenerateById(k));
        }
    }

    // Zero-GPU Active PC Game Detector + Authentic Iconic Game Culture Lines & Game-SFX Stings.
    // Zero corny "AI telemetry audit" robot essays — strictly 1.0–2.4s iconic game lines, real CS/gaming memes,
    // and authentic procedural game audio stings spliced onto real 1.0x voice clips!
    public static class LiveGameLoreEngine
    {
        private static readonly object _lock = new object();
        private static readonly Random _rng = new Random();
        private static readonly List<GameLoreProfile> _profiles = BuildProfiles();
        private static readonly Dictionary<int, string> _steamManifestTitleCache = new Dictionary<int, string>();
        private static readonly List<string> _recentLoreLines = new List<string>();
        private static readonly List<string> _recentEchoStyles = new List<string>();

        private static DateTime _lastDetectUtc = DateTime.MinValue;
        private static GameLoreProfile _cachedActiveProfile = _profiles[0];
        private static bool _cachedIsLiveDetected = false;
        private static string _cachedDetectedProcess = "";

        public static List<Dictionary<string, object>> GetSupportedGamesList()
        {
            var list = new List<Dictionary<string, object>>();
            list.Add(new Dictionary<string, object> { { "id", "auto" }, { "title", "Auto-Detect Running PC Game" }, { "badge", "AUTO" } });
            foreach (var p in _profiles)
            {
                if (p.Id == "generic") continue;
                list.Add(new Dictionary<string, object>
                {
                    { "id", p.Id },
                    { "title", p.Title },
                    { "badge", p.ShortBadge }
                });
            }
            return list;
        }

        public static GameLoreProfile GetActiveGame(string overrideId, out bool isLiveProcessDetected, out string detectedSource)
        {
            string ov = (overrideId ?? "auto").Trim().ToLowerInvariant();
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(ov) && ov != "auto")
                {
                    var forced = _profiles.FirstOrDefault(p => string.Equals(p.Id, ov, StringComparison.OrdinalIgnoreCase));
                    if (forced != null)
                    {
                        isLiveProcessDetected = false;
                        detectedSource = "Manual";
                        return forced;
                    }
                }

                if ((DateTime.UtcNow - _lastDetectUtc).TotalSeconds >= 2.4)
                {
                    _lastDetectUtc = DateTime.UtcNow;
                    DetectRunningGameLocked(out _cachedActiveProfile, out _cachedIsLiveDetected, out _cachedDetectedProcess);
                }

                isLiveProcessDetected = _cachedIsLiveDetected;
                detectedSource = _cachedDetectedProcess;
                return _cachedActiveProfile ?? _profiles[_profiles.Count - 1];
            }
        }

        private static void DetectRunningGameLocked(out GameLoreProfile profile, out bool isLive, out string source)
        {
            profile = null;
            isLive = false;
            source = "";

            int runningAppId = 0;
            string steamPath = "";
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("RunningAppID");
                        if (val != null) runningAppId = Convert.ToInt32(val, CultureInfo.InvariantCulture);
                        object sp = key.GetValue("SteamPath");
                        if (sp != null) steamPath = Convert.ToString(sp) ?? "";
                    }
                }
            }
            catch { }

            if (runningAppId > 0)
            {
                foreach (var p in _profiles)
                {
                    if (p.SteamAppIds != null && p.SteamAppIds.Contains(runningAppId))
                    {
                        profile = p;
                        isLive = true;
                        source = "Steam AppID " + runningAppId.ToString(CultureInfo.InvariantCulture);
                        return;
                    }
                }

                string dynamicTitle = ResolveSteamAppTitleLocked(runningAppId, steamPath);
                if (!string.IsNullOrWhiteSpace(dynamicTitle))
                {
                    profile = BuildDynamicSteamProfile(runningAppId, dynamicTitle);
                    isLive = true;
                    source = "Steam: " + dynamicTitle;
                    return;
                }
            }

            Process[] procs = null;
            try
            {
                procs = Process.GetProcesses();
                var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < procs.Length; i++)
                {
                    try { runningNames.Add(procs[i].ProcessName); } catch { }
                }

                foreach (var p in _profiles)
                {
                    if (p.ProcessNames == null) continue;
                    for (int k = 0; k < p.ProcessNames.Length; k++)
                    {
                        if (runningNames.Contains(p.ProcessNames[k]))
                        {
                            profile = p;
                            isLive = true;
                            source = p.ProcessNames[k] + ".exe";
                            return;
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (procs != null)
                {
                    for (int i = 0; i < procs.Length; i++) { try { procs[i].Dispose(); } catch { } }
                }
            }

            profile = _profiles.First(p => p.Id == "generic");
            isLive = false;
            source = "Standby";
        }

        private static string ResolveSteamAppTitleLocked(int appId, string steamPath)
        {
            string cached;
            if (_steamManifestTitleCache.TryGetValue(appId, out cached)) return cached;
            if (string.IsNullOrWhiteSpace(steamPath)) return "";

            var libDirs = new List<string>();
            string baseSteam = steamPath.Replace('/', '\\').TrimEnd('\\');
            libDirs.Add(Path.Combine(baseSteam, "steamapps"));

            try
            {
                string vdf = Path.Combine(baseSteam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    string raw = File.ReadAllText(vdf);
                    var matches = Regex.Matches(raw, "\"path\"\\s+\"([^\"]+)\"");
                    foreach (Match m in matches)
                    {
                        string p = m.Groups[1].Value.Replace("\\\\", "\\");
                        string sa = Path.Combine(p, "steamapps");
                        if (!libDirs.Contains(sa)) libDirs.Add(sa);
                    }
                }

                string acfName = "appmanifest_" + appId.ToString(CultureInfo.InvariantCulture) + ".acf";
                foreach (var dir in libDirs)
                {
                    string full = Path.Combine(dir, acfName);
                    if (File.Exists(full))
                    {
                        string content = File.ReadAllText(full);
                        var nm = Regex.Match(content, "\"name\"\\s+\"([^\"]+)\"");
                        if (nm.Success)
                        {
                            string title = nm.Groups[1].Value.Trim();
                            _steamManifestTitleCache[appId] = title;
                            return title;
                        }
                    }
                }
            }
            catch { }

            _steamManifestTitleCache[appId] = "";
            return "";
        }

        private static GameLoreProfile BuildDynamicSteamProfile(int appId, string title)
        {
            string shortB = title.Length > 14 ? title.Substring(0, 14).Trim() : title;
            return new GameLoreProfile
            {
                Id = "steam_" + appId.ToString(CultureInfo.InvariantCulture),
                Title = title,
                ShortBadge = shortB,
                SteamAppIds = new int[] { appId },
                ProcessNames = new string[0],
                LoreKeywords = title.ToLowerInvariant().Split(new char[] { ' ', ':', '-' }, StringSplitOptions.RemoveEmptyEntries),
                Stings = new string[] { "hev", "bell", "alert" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Valve", Text = "Two hours past the Steam refund window, bro.", Voice = "brian", Persona = "clean", Style = "deadpan" },
                    new GameLoreLine { Tag = "CoD", Text = "Mission failed. We'll get 'em next time.", Voice = "k_george", Persona = "sas", Style = "natural" },
                    new GameLoreLine { Tag = "Bryz", Text = "It's only game. Why you heff to be mad?", Voice = "k_adam", Persona = "clean", Style = "natural" }
                }
            };
        }

        public static int ScoreActiveGameLore(GameLoreProfile game, string lowerQuote, out string matchedLoreTag)
        {
            matchedLoreTag = "";
            if (game == null || string.IsNullOrWhiteSpace(lowerQuote) || game.LoreKeywords == null || game.LoreKeywords.Length == 0)
                return 0;

            int hits = 0;
            string firstHit = "";
            for (int i = 0; i < game.LoreKeywords.Length; i++)
            {
                string kw = game.LoreKeywords[i];
                if (string.IsNullOrEmpty(kw)) continue;
                bool matched = kw.Contains(" ")
                    ? lowerQuote.Contains(kw)
                    : Regex.IsMatch(lowerQuote, "\\b" + Regex.Escape(kw) + "\\b");
                if (matched)
                {
                    hits++;
                    if (string.IsNullOrEmpty(firstHit)) firstHit = kw;
                }
            }

            if (hits <= 0) return 0;
            matchedLoreTag = game.ShortBadge + " (" + firstHit + ")";
            return Math.Min(36, 22 + (hits - 1) * 10);
        }

        // Picks the right authentic In-Game Audio Sting ("hev", "c4", "flashbang", "dink", "votekick", "defuse", "awp", "zeus", "roundloss", "bell", "shield", "alert") for a real voice clip!
        public static string PickContextualGameSting(GameLoreProfile game, string lowerQuote)
        {
            string gid = (game != null ? game.Id : "cs2") ?? "cs2";
            if (HasAny(lowerQuote, "flash", "flashed", "blind", "my eyes", "full white") && (gid == "cs2" || gid == "valorant" || gid == "cod" || gid == "siege"))
                return "flashbang";
            if (gid == "cs2" && HasAny(lowerQuote, "kick", "f1", "vote kick", "trolling", "throwing", "grief"))
                return "votekick";
            if (gid == "cs2" && HasAny(lowerQuote, "defuse", "no kit", "fake defuse", "ninja", "stick it", "ten seconds", "5 seconds"))
                return "defuse";
            if (gid == "cs2" && HasAny(lowerQuote, "zeus", "taser", "knife", "backstab"))
                return "zeus";
            if (gid == "cs2" && HasAny(lowerQuote, "awp", "whiff", "missed", "noscope", "scout", "missed him"))
                return "awp";
            if (gid == "cs2" && HasAny(lowerQuote, "eco", "save", "nice try", "choke", "lost", "we lose"))
                return "roundloss";
            if (HasAny(lowerQuote, "dead", "died", "dying", "killed", "kill me", "one hp", "he's low", "hes low", "one shot"))
            {
                if (gid == "eldenring") return "bell";
                if (gid == "halo") return "shield";
                return "hev"; // Iconic Source Engine HEV flatline!
            }
            if (HasAny(lowerQuote, "bomb", "plant", "rush b", "b site", "a site", "blow") && (gid == "cs2" || gid == "valorant" || gid == "helldivers2"))
                return "c4";
            if (HasAny(lowerQuote, "head", "dink", "deagle", "one tap", "peek") && (gid == "cs2" || gid == "valorant" || gid == "tarkov"))
                return "dink";

            string[] avail = (game != null && game.Stings != null && game.Stings.Length > 0)
                ? game.Stings
                : new string[] { "hev", "c4", "dink", "votekick" };
            lock (_lock)
            {
                return avail[_rng.Next(avail.Length)];
            }
        }

        // Smart Auto-Echo Gold Director:
        // Prioritizes 1.0x real-voice surgical cuts + authentic in-game audio stings (HEV flatline, C4 boom, Flashbang tinnitus, Vote Kick!)
        // + razor-short 1.5s iconic game lines!
        public static string PickSmartEchoStyle(
            string autoEchoMode,
            bool hasActiveGame,
            bool hitGameLore,
            double durSec,
            float peak,
            double laughProb,
            double screamProb,
            string lowerQuote,
            List<Dictionary<string, object>> words)
        {
            string m = (autoEchoMode ?? "smart").Trim().ToLowerInvariant();
            if (m == "slow" || m == "talkboy") return "talkboy";
            if (m == "slop" || m == "metaglasses")
            {
                int r = NextInt(100);
                if (r < 60) return "metaglasses";
                if (r < 84) return "brainrot";
                return (durSec >= 1.2) ? "whatchasay" : "caught4k";
            }
            if (m == "lore" || m == "cs2")
            {
                // Alternate between Real-Voice + Authentic Game Audio Sting (HEV / C4 / Flashbang / Vote-Kick / Defuse / AWP) and 1.5s Iconic Game Line!
                bool hasStingKw = HasAny(lowerQuote, "dead", "died", "flash", "blind", "my eyes", "bomb", "plant", "defuse", "no kit", "rush", "peek", "kick", "f1", "awp", "whiff", "zeus", "knife", "one hp", "eco", "save");
                return (hasStingKw || NextInt(100) < 58) ? "game_sting" : "lore_line";
            }

            bool onlyCuts = (m == "cuts");
            var candidates = new List<KeyValuePair<string, int>>();

            int bestBleepScore = 0;
            if (words != null && words.Count >= 3)
            {
                var bt = DirtyBleepSelector.SelectTargets(words);
                if (bt != null && bt.Count > 0) bestBleepScore = bt[0].Score;
            }

            bool isExcuse = HasAny(lowerQuote, "one hp", "he's low", "hes low", "lag", "ping", "subtick", "cheating", "walling", "aimbot", "how did", "no way");
            bool isDramatic = screamProb >= 0.14 || peak >= 0.34f || HasAny(lowerQuote, "why", "flash", "my eyes", "dead", "fuck", "holy shit", "oh my god");
            bool isLaugh = laughProb >= 0.12 || HasAny(lowerQuote, "hehe", "haha");

            // Authentic 1.0x Real-Voice + In-Game Audio Sting (Source HEV Flatline, CS2 C4 Boom, CS2 Flashbang Tinnitus, Souls Bell!)
            if (!isLaugh && durSec >= 0.5 && durSec <= 3.2)
                candidates.Add(new KeyValuePair<string, int>("game_sting", hitGameLore ? 44 : 32));

            if (!onlyCuts)
            {
                // Ultra-short 1.2s-2.2s iconic game quote / radio callout (zero robot essays!)
                candidates.Add(new KeyValuePair<string, int>("lore_line", hitGameLore ? 34 : (hasActiveGame ? 22 : 12)));
            }

            if (bestBleepScore >= 58 && !isLaugh)
                candidates.Add(new KeyValuePair<string, int>("bleep", 38));

            if (durSec >= 1.1 && !isLaugh)
                candidates.Add(new KeyValuePair<string, int>("caught4k", 32));

            if (durSec >= 0.75 && durSec <= 3.6)
                candidates.Add(new KeyValuePair<string, int>("reverbslam", 28));

            if (isDramatic && durSec >= 1.25 && durSec <= 4.2)
                candidates.Add(new KeyValuePair<string, int>("whatchasay", 32));

            if (isExcuse && durSec <= 3.6 && !isLaugh)
                candidates.Add(new KeyValuePair<string, int>("mocking", 26));

            if ((isLaugh || screamProb >= 0.18 || peak >= 0.42f) && durSec >= 1.1 && durSec <= 3.8)
                candidates.Add(new KeyValuePair<string, int>("brainrot", 24));

            if (!onlyCuts && !isLaugh && durSec <= 1.70 && peak >= 0.25f)
                candidates.Add(new KeyValuePair<string, int>("talkboy", 8));

            if (candidates.Count == 0)
                candidates.Add(new KeyValuePair<string, int>("reverbslam", 20));

            lock (_lock)
            {
                var weighted = new List<KeyValuePair<string, int>>();
                int totalW = 0;
                foreach (var kv in candidates)
                {
                    bool usedRecently = _recentEchoStyles.Contains(kv.Key);
                    int w = usedRecently ? Math.Max(1, kv.Value / 6) : kv.Value;
                    weighted.Add(new KeyValuePair<string, int>(kv.Key, w));
                    totalW += w;
                }

                int roll = _rng.Next(Math.Max(1, totalW));
                string chosen = weighted[0].Key;
                int acc = 0;
                foreach (var kv in weighted)
                {
                    acc += kv.Value;
                    if (roll < acc) { chosen = kv.Key; break; }
                }

                _recentEchoStyles.Add(chosen);
                while (_recentEchoStyles.Count > 3) _recentEchoStyles.RemoveAt(0);
                return chosen;
            }
        }

        // Picks a razor-short (1.0–2.3s), iconic authentic game culture / radio line — ZERO robotic prefixes or ChatGPT essays!
        public static GameLoreLine PickAuthenticLoreLine(GameLoreProfile game, string rawQuote)
        {
            GameLoreProfile g = game ?? _profiles.First(p => p.Id == "generic");
            string lower = (rawQuote ?? "").ToLowerInvariant();
            GameLoreLine[] all = (g.Lines != null && g.Lines.Length > 0) ? g.Lines : _profiles.First(p => p.Id == "generic").Lines;

            var matched = new List<GameLoreLine>();
            if (!string.IsNullOrWhiteSpace(lower))
            {
                for (int i = 0; i < all.Length; i++)
                {
                    string tw = all[i].TriggerWords;
                    if (string.IsNullOrEmpty(tw)) continue;
                    string[] parts = tw.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int k = 0; k < parts.Length; k++)
                    {
                        string term = parts[k].Trim().ToLowerInvariant();
                        if (term.Length >= 2 && lower.Contains(term))
                        {
                            matched.Add(all[i]);
                            break;
                        }
                    }
                }
            }

            var pool = matched.Count > 0 ? matched : all.ToList();
            lock (_lock)
            {
                var fresh = pool.Where(x => !_recentLoreLines.Contains(x.Text)).ToList();
                var src = fresh.Count > 0 ? fresh : pool;
                GameLoreLine pick = src[_rng.Next(src.Count)];
                _recentLoreLines.Add(pick.Text);
                while (_recentLoreLines.Count > 10) _recentLoreLines.RemoveAt(0);
                return pick;
            }
        }

        private static int NextInt(int max)
        {
            lock (_lock) { return _rng.Next(max); }
        }

        private static bool HasAny(string lower, params string[] terms)
        {
            if (string.IsNullOrEmpty(lower)) return false;
            for (int i = 0; i < terms.Length; i++) if (lower.Contains(terms[i])) return true;
            return false;
        }

        private static List<GameLoreProfile> BuildProfiles()
        {
            var list = new List<GameLoreProfile>();

            // 1. COUNTER-STRIKE 2 — 100% Real CS Radio Callouts & Legendary CS Community Lore (Tense1983, DOOR STUCK, Phoon, s1mple, Hiko pasta!)
            list.Add(new GameLoreProfile
            {
                Id = "cs2",
                Title = "Counter-Strike 2",
                ShortBadge = "CS2",
                SteamAppIds = new int[] { 730, 4465480 },
                ProcessNames = new string[] { "cs2", "csgo" },
                LoreKeywords = new string[]
                {
                    "mirage", "inferno", "nuke", "dust", "dust2", "anubis", "ancient", "vertigo", "overpass", "train", "cache",
                    "banana", "palace", "connector", "catwalk", "heaven", "apps", "apartments", "b site", "a site", "t spawn", "ct spawn",
                    "underpass", "jungle", "ticket", "boiler", "squeaky", "mid", "ramp", "vent",
                    "awp", "deagle", "ak", "m4", "zeus", "taser", "karambit", "molly", "molotov", "flash", "flashed", "pop flash", "team flash",
                    "smoke", "kit", "no kit", "defuse", "fake defuse", "ninja", "bomb", "eco", "force buy", "full buy", "half buy",
                    "premier", "faceit", "gaben", "valve", "subtick", "64 tick", "hitreg", "vac", "spinbot", "walling", "aimbot",
                    "silver", "global", "case", "clutch", "one tap", "wide swing", "ferrari peek", "prefire", "noscope", "wallbang",
                    "door stuck", "vote kick", "f1", "body block", "whiff", "whiffed", "baiting", "nice try", "rush b", "one hp", "he's low"
                },
                Stings = new string[] { "hev", "c4", "flashbang", "dink", "votekick", "defuse", "awp", "zeus", "roundloss" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "CS Lore • Tense1983", Text = "Green! Green, what is your problem Green?! Me say alone ramp!", Voice = "k_fenrir", Persona = "clean", Style = "rage", TriggerWords = "ramp,green,alone,troll,idiot,stupid" },
                    new GameLoreLine { Tag = "CS Lore • Door Stuck", Text = "Door stuck! Door stuck! Please! I beg you!", Voice = "k_puck", Persona = "clean", Style = "hype", TriggerWords = "stuck,block,blocking,move,get out,way,door" },
                    new GameLoreLine { Tag = "CS Lore • Valve Pasta", Text = "Shots one to five: clearly missed. Shots six to nine: missed due to recoil.", Voice = "brian", Persona = "clean", Style = "deadpan", TriggerWords = "miss,missed,whiff,subtick,shot,spray,how did,aim,reg,hitreg" },
                    new GameLoreLine { Tag = "CS Lore • Phoon", Text = "Admin, he's doing it sideways!", Voice = "k_puck", Persona = "clean", Style = "hype", TriggerWords = "cheat,hack,wall,walling,bhop,fast,ivy,connector,sideways" },
                    new GameLoreLine { Tag = "CS Lore • s1mple", Text = "Why you bully me, everyone asking?", Voice = "k_adam", Persona = "clean", Style = "natural", TriggerWords = "bitch,shut up,bully,mean,toxic,crying" },
                    new GameLoreLine { Tag = "CS Radio", Text = "Get out of there, it's gonna blow!", Voice = "k_michael", Persona = "radio", Style = "hype", PostSting = "c4", TriggerWords = "bomb,plant,site,run,blow,explosion" },
                    new GameLoreLine { Tag = "CS Announcer", Text = "Bomb has been defused.", Voice = "christopher", Persona = "radio", Style = "deadpan", PostSting = "defuse", TriggerWords = "defuse,ninja,stick,kit,fake defuse" },
                    new GameLoreLine { Tag = "CS2 • Vote Kick", Text = "Okay, that's an F1 from me.", Voice = "brian", Persona = "clean", Style = "deadpan", PostSting = "votekick", TriggerWords = "kick,f1,vote,throw,throwing,trolling,grief,my bad,sorry" },
                    new GameLoreLine { Tag = "CS2 • No Kit", Text = "Ten seconds. No kit. Good luck.", Voice = "k_george", Persona = "sas", Style = "deadpan", PostSting = "c4", TriggerWords = "kit,defuse,time,seconds,clutch" },
                    new GameLoreLine { Tag = "CS2 • Subtick", Text = "Gaben himself just deleted that bullet.", Voice = "k_adam", Persona = "clean", Style = "deadpan", PostSting = "awp", TriggerWords = "subtick,tick,hitreg,reg,awp,noscope,lag,ping,packet" },
                    new GameLoreLine { Tag = "CS Radio", Text = "Sector clear. Not clear! Not clear!", Voice = "k_george", Persona = "sas", Style = "hype", TriggerWords = "clear,push,behind,flank,rotate" },
                    new GameLoreLine { Tag = "CS Bot", Text = "Negative.", Voice = "k_michael", Persona = "radio", Style = "deadpan", TriggerWords = "drop,buy,boost,can you,save" },
                    new GameLoreLine { Tag = "CS Bot", Text = "Hold this position.", Voice = "k_michael", Persona = "radio", Style = "deadpan", TriggerWords = "push,rush,swing,peek,go in" },
                    new GameLoreLine { Tag = "CS Lore • Ruski Comms", Text = "Rush B, do not stop my friend!", Voice = "k_adam", Persona = "radio", Style = "hype", TriggerWords = "rush b,going b,b site,rush" },
                    new GameLoreLine { Tag = "CS2 • Dry Peek", Text = "Why are we dry peeking mid every round?", Voice = "k_lewis", Persona = "sas", Style = "deadpan", TriggerWords = "mid,peek,swing,dead,died,one tap" },
                    new GameLoreLine { Tag = "CS2 • Save AWP", Text = "Save the AWP, bro! Do not re-peek!", Voice = "k_fenrir", Persona = "radio", Style = "hype", PostSting = "awp", TriggerWords = "awp,save,eco,force,money" },
                    new GameLoreLine { Tag = "CS2 • Flashbang", Text = "Throwing flash — wait, sorry team.", Voice = "k_puck", Persona = "radio", Style = "hype", PostSting = "flashbang", TriggerWords = "flash,flashed,blind,my eyes,white" },
                    new GameLoreLine { Tag = "CS Announcer", Text = "Terrorists win.", Voice = "christopher", Persona = "radio", Style = "deadpan", PostSting = "roundloss", TriggerWords = "lost,lose,choke,eco,nt,nice try" }
                }
            });

            // 2. DEADLOCK — Official Valve Deadlock Lore & Iconic Callouts
            list.Add(new GameLoreProfile
            {
                Id = "deadlock",
                Title = "Deadlock",
                ShortBadge = "Deadlock",
                SteamAppIds = new int[] { 1422450 },
                ProcessNames = new string[] { "project8", "deadlock" },
                LoreKeywords = new string[]
                {
                    "patron", "midboss", "rejuvenator", "urn", "souls", "deny", "denied", "guardian", "walker", "shrine", "zipline", "parry",
                    "lash", "bebop", "abrams", "seven", "haze", "shiv", "infernus", "vindicta", "pocket", "warden", "yamato", "dynamo", "ivy", "viscous"
                },
                Stings = new string[] { "hev", "bell", "alert" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Deadlock Bio", Text = "Jacob Lash is an asshole.", Voice = "christopher", Persona = "clean", Style = "deadpan", TriggerWords = "lash,bitch,asshole,toxic" },
                    new GameLoreLine { Tag = "Deadlock Melee", Text = "Press F to parry, brother.", Voice = "k_fenrir", Persona = "clean", Style = "deadpan", TriggerWords = "abrams,punch,melee,dead,hit" },
                    new GameLoreLine { Tag = "The Patron", Text = "The Patron is not granting that wish.", Voice = "christopher", Persona = "spartan", Style = "deadpan" },
                    new GameLoreLine { Tag = "Deadlock Lane", Text = "Every single orange soul just got denied.", Voice = "brian", Persona = "clean", Style = "deadpan", TriggerWords = "soul,lane,miss" }
                }
            });

            // 3. HALO INFINITE — Authentic Jeff Steitzer Arena Medals, Sgt. Johnson & Arbiter
            list.Add(new GameLoreProfile
            {
                Id = "halo",
                Title = "Halo Infinite",
                ShortBadge = "Halo",
                SteamAppIds = new int[] { 1240440, 976730 },
                ProcessNames = new string[] { "HaloInfinite", "MCC-Win64-Shipping" },
                LoreKeywords = new string[] { "spartan", "overshield", "camo", "skewer", "hammer", "sword", "needler", "warthog", "oddball", "flag", "banished", "craig", "chief", "cortana", "br" },
                Stings = new string[] { "shield", "hev", "dink" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Halo Announcer", Text = "Betrayal.", Voice = "christopher", Persona = "spartan", Style = "deadpan", TriggerWords = "team,flash,block,fuck,bitch" },
                    new GameLoreLine { Tag = "Sgt. Johnson", Text = "For a brick, he flew pretty good!", Voice = "k_michael", Persona = "clean", Style = "hype", TriggerWords = "dead,jump,fall,fly,warthog" },
                    new GameLoreLine { Tag = "Arbiter", Text = "Were it so easy.", Voice = "christopher", Persona = "spartan", Style = "deadpan" },
                    new GameLoreLine { Tag = "Master Chief", Text = "Wake me when you need me.", Voice = "k_michael", Persona = "helmet", Style = "deadpan" }
                }
            });

            // 4. THE DIVISION 2
            list.Add(new GameLoreProfile
            {
                Id = "division2",
                Title = "The Division 2",
                ShortBadge = "Division 2",
                SteamAppIds = new int[] { 2221490 },
                ProcessNames = new string[] { "TheDivision2" },
                LoreKeywords = new string[] { "dark zone", "rogue", "isac", "shd", "hunter", "extract", "exotic", "black tusk", "hive", "reviver" },
                Stings = new string[] { "hev", "alert" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Division Meme", Text = "Piece of shit wristwatch!", Voice = "roger", Persona = "clean", Style = "rage" },
                    new GameLoreLine { Tag = "ISAC", Text = "Rogue Agent detected.", Voice = "k_michael", Persona = "radio", Style = "deadpan", TriggerWords = "rogue,bitch,troll,dark zone" },
                    new GameLoreLine { Tag = "ISAC", Text = "Agent vital signs: zero.", Voice = "k_michael", Persona = "radio", Style = "deadpan", PostSting = "hev", TriggerWords = "dead,down,help" }
                }
            });

            // 5. TAPE TO TAPE (Hockey Legends — Bryzgalov & Letterkenny!)
            list.Add(new GameLoreProfile
            {
                Id = "tapetotape",
                Title = "Tape to Tape",
                ShortBadge = "Tape2Tape",
                SteamAppIds = new int[] { 1566200 },
                ProcessNames = new string[] { "TapeToTape", "Tape to Tape" },
                LoreKeywords = new string[] { "puck", "goalie", "five hole", "one timer", "breakaway", "penalty", "ref", "icing", "crease", "slapshot", "check", "bench" },
                Stings = new string[] { "bell", "alert" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Hockey Legend • Bryz", Text = "It's only game. Why you heff to be mad?", Voice = "k_adam", Persona = "clean", Style = "natural", TriggerWords = "fuck,shit,mad,bitch,crying" },
                    new GameLoreLine { Tag = "Shoresy", Text = "Give your balls a tug, titfucker!", Voice = "k_puck", Persona = "clean", Style = "hype", TriggerWords = "make me,what are you,shut" },
                    new GameLoreLine { Tag = "Hockey", Text = "Wheel, snipe, celly boys!", Voice = "k_fenrir", Persona = "clean", Style = "hype", TriggerWords = "let's go,goal,nice" }
                }
            });

            // 6. SUPER BATTLE GOLF (Happy Gilmore!)
            list.Add(new GameLoreProfile
            {
                Id = "battlegolf",
                Title = "Super Battle Golf",
                ShortBadge = "Battle Golf",
                SteamAppIds = new int[] { 4069520 },
                ProcessNames = new string[] { "SuperBattleGolf", "Super Battle Golf" },
                LoreKeywords = new string[] { "putt", "birdie", "bogey", "par", "fairway", "bunker", "sand", "green", "driver", "wedge", "hole", "stroke", "water" },
                Stings = new string[] { "dink", "bell" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Happy Gilmore", Text = "Are you too good for your home?! Answer me!", Voice = "k_fenrir", Persona = "clean", Style = "rage", TriggerWords = "putt,hole,miss,fuck" },
                    new GameLoreLine { Tag = "Happy Gilmore", Text = "Just tap it in. Give it a little tappy.", Voice = "brian", Persona = "clean", Style = "natural" },
                    new GameLoreLine { Tag = "Caddy", Text = "Fore! Right into the pond.", Voice = "k_george", Persona = "clean", Style = "deadpan" }
                }
            });

            // 7. SKATE.
            list.Add(new GameLoreProfile
            {
                Id = "skate",
                Title = "skate.",
                ShortBadge = "skate.",
                SteamAppIds = new int[] { 3354750 },
                ProcessNames = new string[] { "Skate", "skate" },
                LoreKeywords = new string[] { "kickflip", "tre", "grind", "rail", "bail", "manual", "ollie", "line", "stair", "ledge", "board" },
                Stings = new string[] { "hev", "dink" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Eric Koston", Text = "Do a kickflip!", Voice = "k_fenrir", Persona = "clean", Style = "hype" },
                    new GameLoreLine { Tag = "Hall of Meat", Text = "Hall of Meat. Both ankles deleted.", Voice = "brian", Persona = "clean", Style = "deadpan", TriggerWords = "dead,bail,fall" }
                }
            });

            // 8. FACTORIO / SATISFACTORY
            list.Add(new GameLoreProfile
            {
                Id = "factory",
                Title = "Factorio / Satisfactory",
                ShortBadge = "FICSIT",
                SteamAppIds = new int[] { 427520, 526870 },
                ProcessNames = new string[] { "factorio", "FactoryGame", "FactoryGameSteam-Win64-Shipping" },
                LoreKeywords = new string[] { "belt", "conveyor", "spaghetti", "biter", "train", "bus", "copper", "iron", "coal", "power", "fuse", "ratio", "ficsit" },
                Stings = new string[] { "hev", "c4" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Factorio", Text = "The factory must grow.", Voice = "christopher", Persona = "spartan", Style = "deadpan" },
                    new GameLoreLine { Tag = "Mercer Sphere", Text = "Harvest. It. Comply.", Voice = "k_heart", Persona = "clean", Style = "deadpan" }
                }
            });

            // 9. STARDEW VALLEY
            list.Add(new GameLoreProfile
            {
                Id = "stardew",
                Title = "Stardew Valley",
                ShortBadge = "Stardew",
                SteamAppIds = new int[] { 413150 },
                ProcessNames = new string[] { "Stardew Valley" },
                LoreKeywords = new string[] { "pierre", "lewis", "joja", "skull cavern", "iridium", "parsnip", "crops", "keg", "wine", "fishing", "grandpa" },
                Stings = new string[] { "bell" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Pelican Town", Text = "It's two A.M. Pass out in the dirt.", Voice = "roger", Persona = "clean", Style = "deadpan" },
                    new GameLoreLine { Tag = "Grandpa", Text = "Grandpa lit zero candles for that.", Voice = "roger", Persona = "cowboy", Style = "deadpan" }
                }
            });

            // 10. VALORANT
            list.Add(new GameLoreProfile
            {
                Id = "valorant",
                Title = "VALORANT",
                ShortBadge = "Valorant",
                SteamAppIds = new int[0],
                ProcessNames = new string[] { "VALORANT-Win64-Shipping", "VALORANT" },
                LoreKeywords = new string[] { "jett", "reyna", "omen", "sage", "cypher", "vandal", "phantom", "operator", "spike", "defuse", "radiant" },
                Stings = new string[] { "flashbang", "dink", "c4" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Valorant Legend • Finest", Text = "Revive me, Jett! Please Jett, revive me!", Voice = "k_puck", Persona = "clean", Style = "hype", TriggerWords = "dead,heal,revive,help" },
                    new GameLoreLine { Tag = "Jett", Text = "Watch this!", Voice = "k_heart", Persona = "clean", Style = "hype", PostSting = "dink", TriggerWords = "watch,peek,go in" },
                    new GameLoreLine { Tag = "Announcer", Text = "Spike planted.", Voice = "k_emma", Persona = "clean", Style = "deadpan" }
                }
            });

            // 11. HELLDIVERS 2
            list.Add(new GameLoreProfile
            {
                Id = "helldivers2",
                Title = "Helldivers 2",
                ShortBadge = "Helldivers",
                SteamAppIds = new int[] { 553850 },
                ProcessNames = new string[] { "helldivers2" },
                LoreKeywords = new string[] { "stratagem", "eagle", "500kg", "orbital", "reinforce", "samples", "stalker", "charger", "bile titan", "hulk", "democracy" },
                Stings = new string[] { "c4", "hev" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Helldiver", Text = "Sweet Liberty, my leg!", Voice = "k_puck", Persona = "clean", Style = "rage", TriggerWords = "dead,hit,fuck,crying" },
                    new GameLoreLine { Tag = "Helldiver", Text = "How about a nice cup of Liber-Tea?!", Voice = "k_fenrir", Persona = "helmet", Style = "hype" },
                    new GameLoreLine { Tag = "Eagle-1", Text = "Calling in an Eagle!", Voice = "k_heart", Persona = "radio", Style = "hype", PostSting = "c4" }
                }
            });

            // 12. ESCAPE FROM TARKOV
            list.Add(new GameLoreProfile
            {
                Id = "tarkov",
                Title = "Escape from Tarkov",
                ShortBadge = "Tarkov",
                SteamAppIds = new int[0],
                ProcessNames = new string[] { "EscapeFromTarkov" },
                LoreKeywords = new string[] { "scav", "pmc", "head eyes", "dorms", "customs", "streets", "labs", "extract", "prapor", "roubles", "ledx" },
                Stings = new string[] { "dink", "hev" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Tarkov Death", Text = "Head, eyes. Seven millimeter buckshot.", Voice = "k_adam", Persona = "clean", Style = "deadpan", PostSting = "dink", TriggerWords = "dead,how,shot" },
                    new GameLoreLine { Tag = "Scav", Text = "Divide my cheeks, brother!", Voice = "k_fenrir", Persona = "clean", Style = "hype" }
                }
            });

            // 13. CALL OF DUTY
            list.Add(new GameLoreProfile
            {
                Id = "cod",
                Title = "Call of Duty",
                ShortBadge = "CoD",
                SteamAppIds = new int[] { 1938090, 2933620 },
                ProcessNames = new string[] { "cod", "ModernWarfare", "BlackOps6" },
                LoreKeywords = new string[] { "gulag", "loadout", "buy station", "uav", "plates", "kar98", "sniper", "slide", "warzone", "search" },
                Stings = new string[] { "flashbang", "dink", "c4" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Gaz / Ghost", Text = "Mission failed. We'll get 'em next time.", Voice = "k_george", Persona = "sas", Style = "deadpan" },
                    new GameLoreLine { Tag = "Captain Price", Text = "Bravo Six, going dark.", Voice = "k_george", Persona = "sas", Style = "natural" },
                    new GameLoreLine { Tag = "Warzone", Text = "Welcome to the Gulag.", Voice = "christopher", Persona = "spartan", Style = "deadpan", TriggerWords = "dead,died" }
                }
            });

            // 14. APEX / RIVALS / OW2 / ELDEN RING / SIEGE / ROCKET LEAGUE
            list.Add(new GameLoreProfile
            {
                Id = "apex",
                Title = "Apex Legends",
                ShortBadge = "Apex",
                SteamAppIds = new int[] { 1172470 },
                ProcessNames = new string[] { "r5apex", "r5apex_dx12" },
                LoreKeywords = new string[] { "wraith", "octane", "wingman", "kraber", "third party", "cracked", "knocked", "rez", "banner", "fragment" },
                Stings = new string[] { "shield", "dink" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Lifeline", Text = "Mozambique here!", Voice = "k_bella", Persona = "clean", Style = "hype" },
                    new GameLoreLine { Tag = "Apex", Text = "Whole squad wiped. Back to the lobby.", Voice = "k_michael", Persona = "clean", Style = "deadpan" }
                }
            });

            list.Add(new GameLoreProfile
            {
                Id = "rivals",
                Title = "Marvel Rivals / Overwatch 2",
                ShortBadge = "Hero Comms",
                SteamAppIds = new int[] { 2767030, 2357570 },
                ProcessNames = new string[] { "MarvelRivals-Win64-Shipping", "Overwatch" },
                LoreKeywords = new string[] { "heals", "pocket", "tank", "dive", "payload", "point", "jeff", "spiderman", "strange", "mercy", "genji", "c9" },
                Stings = new string[] { "bell", "alert" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Genji", Text = "I need healing! I need healing!", Voice = "k_puck", Persona = "clean", Style = "hype", TriggerWords = "dead,heal,help" },
                    new GameLoreLine { Tag = "Caster", Text = "C-Nine! Nobody touched the point!", Voice = "guy", Persona = "clean", Style = "hype" }
                }
            });

            list.Add(new GameLoreProfile
            {
                Id = "eldenring",
                Title = "Elden Ring",
                ShortBadge = "Elden Ring",
                SteamAppIds = new int[] { 1245620, 2622380 },
                ProcessNames = new string[] { "eldenring", "nightreign" },
                LoreKeywords = new string[] { "boss", "roll", "dodge", "flask", "runes", "malenia", "radahn", "mimic", "bleed", "grace", "maidens", "tarnished" },
                Stings = new string[] { "bell" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Margit", Text = "Put these foolish ambitions to rest.", Voice = "christopher", Persona = "spartan", Style = "deadpan", PostSting = "bell" },
                    new GameLoreLine { Tag = "Varre", Text = "No maidens?", Voice = "k_george", Persona = "clean", Style = "deadpan" },
                    new GameLoreLine { Tag = "Igon", Text = "Curse you, Bayle!", Voice = "k_fenrir", Persona = "spartan", Style = "rage" }
                }
            });

            list.Add(new GameLoreProfile
            {
                Id = "siege",
                Title = "Rainbow Six Siege",
                ShortBadge = "R6 Siege",
                SteamAppIds = new int[] { 359550 },
                ProcessNames = new string[] { "RainbowSix", "RainbowSix_DX12" },
                LoreKeywords = new string[] { "ash", "doc", "spawnpeek", "drone", "reinforce", "breach", "c4", "nitro", "clutch", "defuser", "kapkan", "fuze" },
                Stings = new string[] { "c4", "flashbang", "dink" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Border PA", Text = "Do not attempt to board the helicopter!", Voice = "k_michael", Persona = "megaphone", Style = "hype" },
                    new GameLoreLine { Tag = "Siege", Text = "Fuze just cluster-charged the hostage.", Voice = "k_lewis", Persona = "sas", Style = "deadpan", PostSting = "c4" }
                }
            });

            list.Add(new GameLoreProfile
            {
                Id = "rocketleague",
                Title = "Rocket League",
                ShortBadge = "Rocket League",
                SteamAppIds = new int[] { 252950 },
                ProcessNames = new string[] { "RocketLeague" },
                LoreKeywords = new string[] { "whiff", "open net", "save", "boost", "flip reset", "aerial", "demo", "own goal", "crossbar" },
                Stings = new string[] { "c4", "alert" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "Quick Chat", Text = "What a save! What a save! Chat disabled for three seconds.", Voice = "brian", Persona = "clean", Style = "deadpan" },
                    new GameLoreLine { Tag = "RLCS", Text = "This is Rocket League!", Voice = "guy", Persona = "clean", Style = "hype" }
                }
            });

            // Fallback Generic Gaming Legends (Bryzgalov, CoD Mission Failed, HEV Flatline!)
            list.Add(new GameLoreProfile
            {
                Id = "generic",
                Title = "Gaming Legends",
                ShortBadge = "Game Lore",
                SteamAppIds = new int[0],
                ProcessNames = new string[0],
                LoreKeywords = new string[0],
                Stings = new string[] { "hev", "bell", "alert", "dink" },
                Lines = new GameLoreLine[]
                {
                    new GameLoreLine { Tag = "CoD", Text = "Mission failed. We'll get 'em next time.", Voice = "k_george", Persona = "sas", Style = "deadpan" },
                    new GameLoreLine { Tag = "Bryzgalov", Text = "It's only game. Why you heff to be mad?", Voice = "k_adam", Persona = "clean", Style = "natural" },
                    new GameLoreLine { Tag = "CS Lore", Text = "Door stuck! Door stuck! Please, I beg you!", Voice = "k_puck", Persona = "clean", Style = "hype" },
                    new GameLoreLine { Tag = "Halo", Text = "Betrayal.", Voice = "christopher", Persona = "spartan", Style = "deadpan" }
                }
            });

            return list;
        }
    }
}
