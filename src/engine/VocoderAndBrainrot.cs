using System;
using System.Collections.Generic;

namespace DiscordTalkboy
{
    // True 24-Band Bark/ERB Polyphonic Studio Channel Vocoder & Imogen Heap "Hide and Seek" Prismizer Choir.
    // Runs both in <5ms real-time stereo on the live microphone AND offline on teammate voice clips.
    public class RealTimeVocoderCore
    {
        private const int SR = 48000;
        private const int NUM_BANDS = 24;

        private readonly double[] _b0 = new double[NUM_BANDS];
        private readonly double[] _b2 = new double[NUM_BANDS];
        private readonly double[] _a1 = new double[NUM_BANDS];
        private readonly double[] _a2 = new double[NUM_BANDS];
        private readonly float[] _bandBoost = new float[NUM_BANDS];

        // Analysis filter state (modulator = human voice)
        private readonly double[] _mx1 = new double[NUM_BANDS];
        private readonly double[] _mx2 = new double[NUM_BANDS];
        private readonly double[] _my1 = new double[NUM_BANDS];
        private readonly double[] _my2 = new double[NUM_BANDS];
        private readonly float[] _env = new float[NUM_BANDS];

        // Synthesis filter state L & R (carrier = stereo polyphonic supersaw/pulse choir)
        private readonly double[] _cx1L = new double[NUM_BANDS];
        private readonly double[] _cx2L = new double[NUM_BANDS];
        private readonly double[] _cy1L = new double[NUM_BANDS];
        private readonly double[] _cy2L = new double[NUM_BANDS];

        private readonly double[] _cx1R = new double[NUM_BANDS];
        private readonly double[] _cx2R = new double[NUM_BANDS];
        private readonly double[] _cy1R = new double[NUM_BANDS];
        private readonly double[] _cy2R = new double[NUM_BANDS];

        // High-pass sibilance bypass (> 4700 Hz) so "s", "sh", "t", "f", "k" stay 100% intelligible!
        private double _sibX1, _sibX2, _sibY1, _sibY2;
        private double _sibB0, _sibB1, _sibB2, _sibA1, _sibA2;

        // 5-voice stereo PolyBLEP carrier oscillators
        private readonly double[] _oscPhaseL = new double[5];
        private readonly double[] _oscPhaseR = new double[5];
        private readonly double[] _curFreq = new double[5];
        private readonly double[] _targetFreq = new double[5];
        private double _vibPhase = 0.0;

        // lush stereo shimmer reverb tank
        private readonly float[] _rev1L = new float[2713];
        private readonly float[] _rev1R = new float[2909];
        private readonly float[] _rev2L = new float[4421];
        private readonly float[] _rev2R = new float[4787];
        private int _r1L, _r1R, _r2L, _r2R;

        // Phrase-triggered chord progression stepper
        private int _chordIdx = 0;
        private float _speechEnv = 0f;
        private int _quietSamples = 0;
        private int _activeSamples = 0;
        private bool _wasActive = false;

        // Iconic Imogen Heap "Hide & Seek" ("Mmm Whatcha Say") lush 5-part Maj9 / Maj7 / Min11 chord progression (MIDI notes)
        private static readonly int[][] PrismizerChords = new int[][]
        {
            new int[] { 44, 51, 55, 58, 60 }, // AbMaj9  (Ab2, Eb3, G3, Bb3, C4)
            new int[] { 43, 51, 55, 58, 62 }, // EbMaj7/G(G2,  Eb3, G3, Bb3, D4)
            new int[] { 41, 48, 51, 55, 56 }, // Fm9     (F2,  C3,  Eb3, G3, Ab3)
            new int[] { 37, 44, 48, 51, 53 }, // DbMaj9  (Db2, Ab2, C3, Eb3, F3)
            new int[] { 39, 46, 49, 53, 56 }, // Eb7sus4 (Eb2, Bb2, Db3, F3, Ab3)
            new int[] { 44, 51, 56, 60, 63 }  // AbAdd9  (Ab2, Eb3, Ab3, C4, Eb4)
        };

        // Funky West Coast / Daft Punk Talkbox lead notes (C minor blues/funk riff)
        private static readonly int[] TalkboxLeadMidi = new int[] { 48, 51, 53, 55, 58, 55, 53, 51, 54, 53, 48, 46 };

        public RealTimeVocoderCore()
        {
            // Logarithmically spaced formant bands from 115 Hz to 5800 Hz
            double fMin = 115.0, fMax = 5800.0;
            double ratio = Math.Pow(fMax / fMin, 1.0 / (NUM_BANDS - 1));
            const double q = 5.0;

            for (int b = 0; b < NUM_BANDS; b++)
            {
                double fc = fMin * Math.Pow(ratio, b);
                double w0 = 2.0 * Math.PI * fc / SR;
                double alpha = Math.Sin(w0) / (2.0 * q);
                double a0 = 1.0 + alpha;
                _b0[b] = alpha / a0;
                _b2[b] = -alpha / a0;
                _a1[b] = (-2.0 * Math.Cos(w0)) / a0;
                _a2[b] = (1.0 - alpha) / a0;
                // Tilt boost for upper vocal formants so words cut through like a real studio talkbox
                _bandBoost[b] = (float)(3.8 * Math.Pow((double)(b + 1) / NUM_BANDS, 0.55) + 1.4);
            }

            // 4700 Hz high-pass filter for crisp unvoiced consonant sibilance
            double sw0 = 2.0 * Math.PI * 4700.0 / SR;
            double scos = Math.Cos(sw0), salpha = Math.Sin(sw0) / (2.0 * 0.707), sa0 = 1.0 + salpha;
            _sibB0 = ((1.0 + scos) * 0.5) / sa0;
            _sibB1 = (-(1.0 + scos)) / sa0;
            _sibB2 = _sibB0;
            _sibA1 = (-2.0 * scos) / sa0;
            _sibA2 = (1.0 - salpha) / sa0;

            SetChordTargets(0, false);
            for (int v = 0; v < 5; v++) _curFreq[v] = _targetFreq[v];
        }

        public void Reset()
        {
            Array.Clear(_mx1, 0, NUM_BANDS); Array.Clear(_mx2, 0, NUM_BANDS);
            Array.Clear(_my1, 0, NUM_BANDS); Array.Clear(_my2, 0, NUM_BANDS);
            Array.Clear(_env, 0, NUM_BANDS);
            Array.Clear(_cx1L, 0, NUM_BANDS); Array.Clear(_cx2L, 0, NUM_BANDS);
            Array.Clear(_cy1L, 0, NUM_BANDS); Array.Clear(_cy2L, 0, NUM_BANDS);
            Array.Clear(_cx1R, 0, NUM_BANDS); Array.Clear(_cx2R, 0, NUM_BANDS);
            Array.Clear(_cy1R, 0, NUM_BANDS); Array.Clear(_cy2R, 0, NUM_BANDS);
            Array.Clear(_rev1L, 0, _rev1L.Length); Array.Clear(_rev1R, 0, _rev1R.Length);
            Array.Clear(_rev2L, 0, _rev2L.Length); Array.Clear(_rev2R, 0, _rev2R.Length);
            _sibX1 = _sibX2 = _sibY1 = _sibY2 = 0;
            _chordIdx = 0; _speechEnv = 0f; _quietSamples = 0; _activeSamples = 0; _wasActive = false;
            SetChordTargets(0, false);
            for (int v = 0; v < 5; v++) _curFreq[v] = _targetFreq[v];
        }

        public void SetChordIndex(int idx, bool talkboxMode)
        {
            _chordIdx = Math.Abs(idx);
            SetChordTargets(_chordIdx, talkboxMode);
        }

        private void SetChordTargets(int idx, bool talkboxMode)
        {
            if (talkboxMode)
            {
                int midi = TalkboxLeadMidi[idx % TalkboxLeadMidi.Length];
                double hz = 440.0 * Math.Pow(2.0, (midi - 69.0) / 12.0);
                _targetFreq[0] = hz * 0.5;   // Sub-octave funk body
                _targetFreq[1] = hz;         // Center talkbox tube lead
                _targetFreq[2] = hz * 1.004; // Thick detuned unison
                _targetFreq[3] = hz * 2.0;   // Bright talkbox reed harmonic
                _targetFreq[4] = hz * 0.996;
            }
            else
            {
                int[] ch = PrismizerChords[idx % PrismizerChords.Length];
                for (int v = 0; v < 5; v++)
                    _targetFreq[v] = 440.0 * Math.Pow(2.0, (ch[v] - 69.0) / 12.0);
            }
        }

        private static float PolyBlepSaw(double phase, double dt)
        {
            double v = 2.0 * phase - 1.0;
            if (phase < dt)
            {
                double t = phase / dt;
                v -= (t + t - t * t - 1.0);
            }
            else if (phase > 1.0 - dt)
            {
                double t = (phase - 1.0) / dt;
                v -= (t * t + t + t + 1.0);
            }
            return (float)v;
        }

        // Processes a single 48kHz mono voice sample into lush stereo polyphonic Prismizer Choir or Talkbox Lead!
        public void ProcessSample(float monoIn, bool talkboxMode, bool autoStepChords, out float outL, out float outR)
        {
            // Pre-emphasize vocal input slightly (+6dB/oct high shelf feel) so formants pop clearly
            float mag = Math.Abs(monoIn);
            _speechEnv = (mag > _speechEnv) ? (_speechEnv * 0.90f + mag * 0.10f) : (_speechEnv * 0.9990f + mag * 0.0010f);

            // Auto-advance chord / talkbox riff note on syllable or phrase transitions!
            if (autoStepChords)
            {
                float gateThresh = talkboxMode ? 0.028f : 0.020f;
                int minPause = talkboxMode ? (int)(SR * 0.075) : (int)(SR * 0.19);
                int maxHold = talkboxMode ? (int)(SR * 0.34) : (int)(SR * 1.45);

                if (_speechEnv > gateThresh)
                {
                    if (!_wasActive && _quietSamples > minPause)
                    {
                        _chordIdx++;
                        SetChordTargets(_chordIdx, talkboxMode);
                    }
                    _wasActive = true;
                    _quietSamples = 0;
                    _activeSamples++;
                    if (_activeSamples > maxHold)
                    {
                        _activeSamples = 0;
                        _chordIdx++;
                        SetChordTargets(_chordIdx, talkboxMode);
                    }
                }
                else
                {
                    _quietSamples++;
                    if (_quietSamples > minPause) { _wasActive = false; _activeSamples = 0; }
                }
            }

            // Soft-compress input voice so every quiet word drives the vocoder bands strongly
            float normVoice = (_speechEnv > 0.008f)
                ? (float)Math.Tanh(monoIn * Math.Min(6.5f, 0.42f / _speechEnv))
                : (monoIn * 2.0f);

            // Synthesize 5-voice stereo anti-aliased PolyBLEP carrier with portamento glide & gentle choir vibrato
            _vibPhase += 2.0 * Math.PI * (talkboxMode ? 5.8 : 4.6) / SR;
            if (_vibPhase > 6.283185307179586) _vibPhase -= 6.283185307179586;
            double vib = 1.0 + (talkboxMode ? 0.006 : 0.0035) * Math.Sin(_vibPhase);
            double glide = talkboxMode ? 0.0022 : 0.0012; // ~30ms silky portamento glide

            float carL = 0f, carR = 0f;
            for (int v = 0; v < 5; v++)
            {
                _curFreq[v] += glide * (_targetFreq[v] - _curFreq[v]);
                double fL = _curFreq[v] * vib * (1.0 - 0.0022 * (v - 2));
                double fR = _curFreq[v] * vib * (1.0 + 0.0022 * (v - 2));
                double dtL = fL / SR, dtR = fR / SR;

                _oscPhaseL[v] += dtL; if (_oscPhaseL[v] >= 1.0) _oscPhaseL[v] -= 1.0;
                _oscPhaseR[v] += dtR; if (_oscPhaseR[v] >= 1.0) _oscPhaseR[v] -= 1.0;

                float sawL = PolyBlepSaw(_oscPhaseL[v], dtL);
                float sawR = PolyBlepSaw(_oscPhaseR[v], dtR);

                // Stereo spread across the 5 chord voices
                float panL = (v == 0) ? 0.30f : ((v == 1) ? 0.34f : ((v == 2) ? 0.16f : ((v == 3) ? 0.28f : 0.18f)));
                float panR = (v == 0) ? 0.30f : ((v == 1) ? 0.16f : ((v == 2) ? 0.34f : ((v == 3) ? 0.18f : 0.28f)));
                carL += sawL * panL;
                carR += sawR * panR;
            }

            // Add subtle breath noise into carrier during speech so whispers & aspirates sound human!
            float sumL = 0f, sumR = 0f;
            double xMod = normVoice;
            double xCarL = carL, xCarR = carR;

            for (int b = 0; b < NUM_BANDS; b++)
            {
                double b0 = _b0[b], b2 = _b2[b], a1 = _a1[b], a2 = _a2[b];

                // Analysis bandpass + envelope follower
                double my = b0 * xMod + b2 * _mx2[b] - a1 * _my1[b] - a2 * _my2[b];
                _mx2[b] = _mx1[b]; _mx1[b] = xMod; _my2[b] = _my1[b]; _my1[b] = my;

                float absM = (float)Math.Abs(my);
                float curE = _env[b];
                curE = (absM > curE) ? (curE * 0.965f + absM * 0.035f) : (curE * 0.9972f + absM * 0.0028f);
                _env[b] = curE;

                // Synthesis bandpass L & R
                double cyL = b0 * xCarL + b2 * _cx2L[b] - a1 * _cy1L[b] - a2 * _cy2L[b];
                _cx2L[b] = _cx1L[b]; _cx1L[b] = xCarL; _cy2L[b] = _cy1L[b]; _cy1L[b] = cyL;

                double cyR = b0 * xCarR + b2 * _cx2R[b] - a1 * _cy1R[b] - a2 * _cy2R[b];
                _cx2R[b] = _cx1R[b]; _cx1R[b] = xCarR; _cy2R[b] = _cy1R[b]; _cy1R[b] = cyR;

                float gain = curE * _bandBoost[b];
                sumL += (float)cyL * gain;
                sumR += (float)cyR * gain;
            }

            // Crisp unvoiced sibilance ("s", "t", "sh", "k", "f") mixed cleanly on top
            double sib = _sibB0 * normVoice + _sibB1 * _sibX1 + _sibB2 * _sibX2 - _sibA1 * _sibY1 - _sibA2 * _sibY2;
            _sibX2 = _sibX1; _sibX1 = normVoice; _sibY2 = _sibY1; _sibY1 = sib;
            float sibSample = (float)sib * 0.34f;

            float dryL = sumL * 1.65f + sibSample;
            float dryR = sumR * 1.65f + sibSample;

            // Lush stereo cathedral shimmer reverb (richer on Prismizer, tighter slap on Talkbox)
            float revSend = talkboxMode ? 0.16f : 0.36f;
            float fb = talkboxMode ? 0.30f : 0.56f;

            float t1L = _rev1L[_r1L], t1R = _rev1R[_r1R];
            float t2L = _rev2L[_r2L], t2R = _rev2R[_r2R];
            _rev1L[_r1L] = Math.Max(-0.95f, Math.Min(0.95f, dryL * 0.5f + t2R * fb));
            _rev1R[_r1R] = Math.Max(-0.95f, Math.Min(0.95f, dryR * 0.5f + t2L * fb));
            _rev2L[_r2L] = Math.Max(-0.95f, Math.Min(0.95f, dryR * 0.4f + t1L * fb));
            _rev2R[_r2R] = Math.Max(-0.95f, Math.Min(0.95f, dryL * 0.4f + t1R * fb));

            _r1L++; if (_r1L >= _rev1L.Length) _r1L = 0;
            _r1R++; if (_r1R >= _rev1R.Length) _r1R = 0;
            _r2L++; if (_r2L >= _rev2L.Length) _r2L = 0;
            _r2R++; if (_r2R >= _rev2R.Length) _r2R = 0;

            float wetL = (t1L + t2L) * revSend;
            float wetR = (t1R + t2R) * revSend;

            // Subtle natural voice fundamental blend (10% on Prismizer) gives extra human warmth
            float blendVoice = talkboxMode ? 0f : (monoIn * 0.12f);

            outL = (float)Math.Tanh((dryL + wetL + blendVoice) * 1.18f) * 0.92f;
            outR = (float)Math.Tanh((dryR + wetR + blendVoice) * 1.18f) * 0.92f;
        }
    }

    public static class StudioMemeEdits
    {
        private const int SR = 48000;

        // "Mmm Whatcha Say" Imogen Heap Tragedy Cut:
        // Plays the first ~38% of their rage clip completely raw & normal -> cinematic slow-stop impact ->
        // blooms the rest of THEIR OWN VOICE into giant 5-part stereo Prismizer Choir chords + 1.9s cathedral tail!
        public static float[] RenderWhatchaSayTragedy(float[] rawStereo)
        {
            if (rawStereo == null || rawStereo.Length < 9600) return rawStereo ?? new float[0];
            float[] clean = TalkboyDsp.AutoTrimSilence(rawStereo, 0.014f);
            clean = TalkboyDsp.Process(clean, 0f, 1f, "normal", 1.0f, false, "all");
            int totalF = clean.Length / 2;
            if (totalF < 9600) return clean;

            // Split point: max 1.35s of raw setup before the sudden angelic tragedy bloom!
            int splitF = Math.Min((int)(SR * 1.35), (int)(totalF * 0.38));
            if (totalF < (int)(SR * 1.6)) splitF = (int)(totalF * 0.25);

            float[] setupPart = new float[splitF * 2];
            Array.Copy(clean, 0, setupPart, 0, splitF * 2);

            int remF = totalF - splitF;
            float[] tailSrc = new float[remF * 2];
            Array.Copy(clean, splitF * 2, tailSrc, 0, remF * 2);

            // Gently slow-stretch the tragedy half to 0.84x so every emotional syllable lingers!
            float[] slowedTail = TalkboyDsp.Process(tailSrc, 0f, 1f, "normal", 0.84f, false, "all");
            int slowF = slowedTail.Length / 2;
            int shimmerTailF = (int)(SR * 1.95);

            var voc = new RealTimeVocoderCore();
            float[] choirPart = new float[(slowF + shimmerTailF) * 2];

            // Step cleanly through 4 emotional chords across the slowed vocal + hold final AbAdd9 chord into reverb tail!
            int chordHoldF = Math.Max((int)(SR * 0.55), slowF / 4);
            double impactPhase = 0.0;

            for (int f = 0; f < slowF + shimmerTailF; f++)
            {
                float mono = 0f;
                if (f < slowF)
                {
                    voc.SetChordIndex(f / chordHoldF, false);
                    mono = (slowedTail[f * 2] + slowedTail[f * 2 + 1]) * 0.5f;
                    // Hold a soft breath tail on the very last 0.25s so the final chord rings out majestically
                    if (f > slowF - (int)(SR * 0.15)) mono *= 1.15f;
                }

                float l, r;
                voc.ProcessSample(mono, false, false, out l, out r);

                // Subtle cinematic sub-impact thud right at frame 0 when the tragedy freezes!
                double dt = f / (double)SR;
                if (dt < 0.45)
                {
                    double freq = 36.0 + 62.0 * Math.Exp(-dt * 15.0);
                    impactPhase += 2.0 * Math.PI * freq / SR;
                    float thud = (float)Math.Sin(impactPhase) * (float)Math.Exp(-dt * 6.0) * 0.36f;
                    l += thud; r += thud;
                }

                if (f >= slowF)
                {
                    float fade = 1.0f - (float)(f - slowF) / shimmerTailF;
                    l *= fade; r *= fade;
                }

                choirPart[f * 2] = Math.Max(-0.95f, Math.Min(0.95f, l));
                choirPart[f * 2 + 1] = Math.Max(-0.95f, Math.Min(0.95f, r));
            }

            // Crossfade 15ms between raw setup and angelic choir bloom
            return CrossfadeConcat(setupPart, choirPart, (int)(SR * 0.018));
        }

        // West Coast / Daft Punk 24-Band Talkbox Funk Lead + Funk Slap Sub Groove!
        public static float[] RenderDaftTalkbox(float[] rawStereo)
        {
            if (rawStereo == null || rawStereo.Length < 4800) return rawStereo ?? new float[0];
            float[] clean = TalkboyDsp.AutoTrimSilence(rawStereo, 0.014f);
            clean = TalkboyDsp.Process(clean, 0f, 1f, "normal", 0.96f, false, "all");
            int inF = clean.Length / 2;
            int tailF = (int)(SR * 0.45);

            var voc = new RealTimeVocoderCore();
            float[] outBuf = new float[(inF + tailF) * 2];
            double beatSec = 60.0 / 106.0; // 106 BPM West Coast G-Funk bounce
            var rnd = new Random(808);

            for (int f = 0; f < inF + tailF; f++)
            {
                float mono = (f < inF) ? ((clean[f * 2] + clean[f * 2 + 1]) * 0.5f) : 0f;
                float l, r;
                voc.ProcessSample(mono, true, true, out l, out r);

                // Tight, punchy West Coast kick + clap groove tucked -9dB underneath so the Talkbox lead shines!
                double t = f / (double)SR;
                double beatPos = (t % (beatSec * 2.0)) / beatSec; // 0..2
                int bNum = (int)Math.Floor(beatPos);
                double bDt = (beatPos - bNum) * beatSec;
                float drum = 0f;
                if (bNum == 0 && bDt < 0.14)
                {
                    drum += (float)Math.Sin(2.0 * Math.PI * (48.0 + 70.0 * Math.Exp(-bDt * 30.0)) * bDt) * (float)Math.Exp(-bDt * 14.0) * 0.30f;
                }
                else if (bNum == 1 && bDt < 0.09)
                {
                    drum += (((float)rnd.NextDouble() * 2f - 1f)) * (float)Math.Exp(-bDt * 42.0) * 0.20f;
                }

                float fade = (f >= inF) ? (1.0f - (float)(f - inF) / tailF) : 1.0f;
                outBuf[f * 2] = (float)Math.Tanh((l * 1.08f + drum) * fade) * 0.93f;
                outBuf[f * 2 + 1] = (float)Math.Tanh((r * 1.08f + drum) * fade) * 0.93f;
            }
            return outBuf;
        }

        // Viral TikTok / Brainrot Lobotomy Hyper-Edit:
        // Clean setup -> Accelerating pitch-rising EDM stutter build on loudest word -> 115ms dead-air fakeout ->
        // Vine Boom + Wide Dual-Octave Slam -> Angelic Prismizer Choir slow-mo outro!
        public static float[] RenderBrainrotHyperEdit(float[] rawStereo)
        {
            if (rawStereo == null || rawStereo.Length < 9600) return rawStereo ?? new float[0];
            float[] clean = TalkboyDsp.AutoTrimSilence(rawStereo, 0.014f);
            clean = TalkboyDsp.Process(clean, 0f, 1f, "normal", 1.0f, false, "all");
            int totalF = clean.Length / 2;

            // Locate loudest 0.26s syllable window in the clip for the stutter riser!
            int winF = Math.Min(totalF / 2, (int)(SR * 0.26));
            int bestStart = Math.Max(0, totalF / 3);
            double bestEnergy = -1.0;
            int step = Math.Max(480, winF / 6);
            for (int s = totalF / 6; s + winF < totalF - winF / 2; s += step)
            {
                double e = 0;
                for (int k = 0; k < winF; k += 8) e += clean[(s + k) * 2] * clean[(s + k) * 2];
                if (e > bestEnergy) { bestEnergy = e; bestStart = s; }
            }

            // 1. Clean intro up to peak word
            int introLen = Math.Max(2400, bestStart);
            float[] intro = new float[introLen * 2];
            Array.Copy(clean, 0, intro, 0, introLen * 2);

            // 2. Accelerating pitch-rising stutter riser (3x 110ms -> 4x 55ms -> 6x 26ms pitching up +1st per hit!)
            float[] grain = new float[winF * 2];
            Array.Copy(clean, bestStart * 2, grain, 0, winF * 2);

            var riserParts = new List<float[]>();
            int[] sliceMs = new int[] { 115, 115, 115, 58, 58, 58, 58, 28, 28, 28, 28, 28, 28 };
            for (int r = 0; r < sliceMs.Length; r++)
            {
                float pitch = 1.0f + r * 0.055f;
                int takeF = Math.Min(winF, (int)(SR * (sliceMs[r] / 1000.0) * pitch));
                if (takeF < 480) continue;
                float[] sub = new float[takeF * 2];
                Array.Copy(grain, 0, sub, 0, takeF * 2);
                float[] pitched = TalkboyDsp.Process(sub, 0f, 1f, "normal", pitch, false, "all");
                riserParts.Add(pitched);
            }
            float[] riser = TalkboySynth.Concat(riserParts.ToArray());

            // 3. 115ms dead-air fakeout silence
            float[] fakeout = TalkboySynth.Silence(0.115);

            // 4. Punchline Drop: remaining clip layered wide (Center punch + Left Demon 0.68x + Right Helium 1.42x) + Vine Boom!
            int remStart = bestStart;
            int remF = totalF - remStart;
            float[] remRaw = new float[remF * 2];
            Array.Copy(clean, remStart * 2, remRaw, 0, remF * 2);

            float[] lowLayer = TalkboyDsp.Process(remRaw, 0f, 1f, "demon", 0.72f, false, "all");
            float[] highLayer = TalkboyDsp.Process(remRaw, 0f, 1f, "chipmunk", 1.38f, false, "all");
            float[] boom = TalkboySynth.GenVineBoom();

            int dropF = Math.Min((int)(SR * 1.35), remF);
            int dropOutF = Math.Max(dropF, Math.Min(boom.Length / 2, (int)(SR * 1.15)));
            float[] drop = new float[dropOutF * 2];
            for (int f = 0; f < dropOutF; f++)
            {
                float l = 0f, r = 0f;
                if (f < remF) { l += remRaw[f * 2] * 0.78f; r += remRaw[f * 2 + 1] * 0.78f; }
                if (f * 2 + 1 < lowLayer.Length && f < dropF) { l += lowLayer[f * 2] * 0.34f; r += lowLayer[f * 2 + 1] * 0.16f; }
                if (f * 2 + 1 < highLayer.Length && f < dropF) { l += highLayer[f * 2] * 0.12f; r += highLayer[f * 2 + 1] * 0.30f; }
                if (f * 2 + 1 < boom.Length) { l += boom[f * 2] * 0.68f; r += boom[f * 2 + 1] * 0.68f; }
                drop[f * 2] = (float)Math.Tanh(l * 1.18f) * 0.94f;
                drop[f * 2 + 1] = (float)Math.Tanh(r * 1.18f) * 0.94f;
            }

            // 5. Angelic "Whatcha Say" Prismizer Choir slow-mo outro on the final ~0.85s of their clip!
            int endSliceF = Math.Min(totalF, (int)(SR * 0.92));
            float[] endRaw = new float[endSliceF * 2];
            Array.Copy(clean, (totalF - endSliceF) * 2, endRaw, 0, endSliceF * 2);
            float[] slowEnd = TalkboyDsp.Process(endRaw, 0f, 1f, "normal", 0.78f, false, "all");
            int seF = slowEnd.Length / 2;
            int tailF = (int)(SR * 1.45);
            var voc = new RealTimeVocoderCore();
            voc.SetChordIndex(5, false); // Radiant AbAdd9 cathedral chord!
            float[] outro = new float[(seF + tailF) * 2];
            for (int f = 0; f < seF + tailF; f++)
            {
                float m = (f < seF) ? ((slowEnd[f * 2] + slowEnd[f * 2 + 1]) * 0.5f) : 0f;
                float l, r;
                voc.ProcessSample(m, false, false, out l, out r);
                if (f >= seF) { float fd = 1f - (float)(f - seF) / tailF; l *= fd; r *= fd; }
                outro[f * 2] = l; outro[f * 2 + 1] = r;
            }

            return TalkboySynth.Concat(intro, riser, fakeout, drop, outro);
        }

        private static float[] CrossfadeConcat(float[] a, float[] b, int xfadeFrames)
        {
            int aF = a.Length / 2, bF = b.Length / 2;
            int xf = Math.Min(xfadeFrames, Math.Min(aF / 3, bF / 3));
            int outF = aF + bF - xf;
            float[] dst = new float[outF * 2];
            Array.Copy(a, 0, dst, 0, (aF - xf) * 2);
            for (int i = 0; i < xf; i++)
            {
                float w = 0.5f - 0.5f * (float)Math.Cos(Math.PI * i / xf);
                int ai = aF - xf + i;
                int oi = aF - xf + i;
                dst[oi * 2] = a[ai * 2] * (1f - w) + b[i * 2] * w;
                dst[oi * 2 + 1] = a[ai * 2 + 1] * (1f - w) + b[i * 2 + 1] * w;
            }
            Array.Copy(b, xf * 2, dst, aF * 2, (bF - xf) * 2);
            return dst;
        }
    }

    // Hyper-Realistic Psychological & Sensory Gaslight Illusions + Sitcom/Courtroom Punctuation SFX
    public static class GaslightSynth
    {
        private const int SR = 48000;

        public static float[] Generate(string kind)
        {
            string k = (kind ?? "chirp").Trim().ToLowerInvariant();
            if (k == "chirp" || k == "smoke") return GenSmokeDetectorChirp();
            if (k == "usb") return GenWin11UsbGlitch();
            if (k == "phone" || k == "buzz") return GenPhoneDeskBuzz();
            if (k == "mosquito") return GenEarMosquito();
            if (k == "dundun") return GenLawAndOrderDunDun();
            if (k == "crickets") return GenCrickets();
            if (k == "laugh") return GenSitcomChuckle();
            return GenSmokeDetectorChirp();
        }

        // Authentic 3152 Hz Kidde / First-Alert 9V Low-Battery Smoke Detector Chirp + Drywall Hallway Reflections!
        public static float[] GenSmokeDetectorChirp()
        {
            int frames = (int)(SR * 0.24);
            float[] dry = new float[frames];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                if (t < 0.047)
                {
                    // Piezo crystal pitch micro-droop (3175 -> 3148 Hz) + sharp 0.7ms onset click
                    double freq = 3148.0 + 28.0 * Math.Exp(-t * 90.0);
                    float env = (t < 0.0008) ? (float)(t / 0.0008)
                              : (t > 0.043)  ? (float)((0.047 - t) / 0.004)
                              : 1.0f;
                    float piezo = ((float)Math.Sin(2.0 * Math.PI * freq * t)
                                 + 0.22f * (float)Math.Sin(2.0 * Math.PI * freq * 2.0 * t)) * env * 0.42f;
                    dry[f] = piezo;
                }
            }

            // Hallway ceiling / drywall early reflections (19ms, 37ms, 63ms) so it sounds external in the room!
            float[] stereo = new float[frames * 2];
            int d1 = (int)(SR * 0.019), d2 = (int)(SR * 0.037), d3 = (int)(SR * 0.063);
            for (int f = 0; f < frames; f++)
            {
                float l = dry[f] * 0.68f;
                float r = dry[f] * 0.56f;
                if (f >= d1) { l += dry[f - d1] * 0.22f; r += dry[f - d1] * 0.28f; }
                if (f >= d2) { l += dry[f - d2] * 0.14f; r += dry[f - d2] * 0.11f; }
                if (f >= d3) { l += dry[f - d3] * 0.07f; r += dry[f - d3] * 0.08f; }
                stereo[f * 2] = l;
                stereo[f * 2 + 1] = r;
            }
            return stereo;
        }

        // Exact Windows 11 Hardware USB Disconnect -> 1.45s panic pause -> USB Reconnect chime!
        public static float[] GenWin11UsbGlitch()
        {
            float[] down = GenFluentBellTriad(new double[] { 659.25, 493.88, 392.00 }, 0.082, 0.42);
            float[] up = GenFluentBellTriad(new double[] { 392.00, 493.88, 659.25 }, 0.078, 0.45);
            return TalkboySynth.Concat(down, TalkboySynth.Silence(1.35), up);
        }

        private static float[] GenFluentBellTriad(double[] notes, double stepSec, double durSec)
        {
            int frames = (int)(SR * durSec);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;
                for (int n = 0; n < notes.Length; n++)
                {
                    double dt = t - n * stepSec;
                    if (dt >= 0.0)
                    {
                        float env = (float)(Math.Min(1.0, dt / 0.005) * Math.Exp(-dt * 11.5));
                        v += ((float)Math.Sin(2.0 * Math.PI * notes[n] * dt)
                            + 0.18f * (float)Math.Sin(2.0 * Math.PI * notes[n] * 2.0 * dt) * (float)Math.Exp(-dt * 20.0)) * env * 0.34f;
                    }
                }
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // Smartphone vibrating on a wooden desk (152 Hz LRA motor + wood rattle harmonics: BZZZT... BZZZT)
        public static float[] GenPhoneDeskBuzz()
        {
            int frames = (int)(SR * 1.18);
            float[] s = new float[frames * 2];
            var rnd = new Random(152);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                bool on = (t >= 0.02 && t < 0.46) || (t >= 0.68 && t < 1.12);
                if (!on) continue;
                double localT = (t < 0.5) ? (t - 0.02) : (t - 0.68);
                float env = (localT < 0.025) ? (float)(localT / 0.025) : ((localT > 0.41) ? (float)((0.44 - localT) / 0.03) : 1f);
                float motor = (float)Math.Sin(2.0 * Math.PI * 152.0 * t) * 0.34f
                            + (float)Math.Sin(2.0 * Math.PI * 304.0 * t) * 0.22f
                            + (float)Math.Sin(2.0 * Math.PI * 456.0 * t) * 0.11f;
                // Subtle wooden desktop chatter synchronized to positive half-cycle impacts
                float chatter = (motor > 0.18f) ? (((float)rnd.NextDouble() * 2f - 1f) * 0.08f) : 0f;
                float v = (motor + chatter) * env;
                s[f * 2] = v * 0.85f; s[f * 2 + 1] = v * 0.95f;
            }
            TalkboyDsp.ApplyLowPass(s, 1450.0, 0.8);
            return s;
        }

        // Uncanny 2.3s 3D Mosquito Fly-By sweeping right past the earcup!
        public static float[] GenEarMosquito()
        {
            int frames = (int)(SR * 2.35);
            float[] s = new float[frames * 2];
            double phase = 0.0;
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                double u = t / 2.35;
                // Erratic insect flight Doppler pitch curve peaking as it darts past the ear at u=0.56
                double proximity = Math.Exp(-Math.Pow((u - 0.56) / 0.19, 2.0));
                double freq = 592.0 + 54.0 * proximity + 14.0 * Math.Sin(2.0 * Math.PI * 7.3 * t) + 8.0 * Math.Cos(2.0 * Math.PI * 12.1 * t);
                phase += 2.0 * Math.PI * freq / SR;
                if (phase > 6.283185307179586) phase -= 6.283185307179586;

                // Mosquito wing waveform is rich in 2nd, 3rd, and 4th harmonics
                float wing = (float)(Math.Sin(phase) * 0.40 + Math.Sin(2.0 * phase) * 0.34 + Math.Sin(3.0 * phase) * 0.18 + Math.Sin(4.0 * phase) * 0.09);
                float amp = (float)(0.04 + 0.34 * proximity) * (float)Math.Sin(Math.PI * u);
                float panR = (float)(0.35 + 0.60 * (0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 0.8 * t)));
                s[f * 2] = wing * amp * (1.15f - panR * 0.75f);
                s[f * 2 + 1] = wing * amp * (0.45f + panR * 0.75f);
            }
            return s;
        }

        // Courtroom "DUN-DUN" Double Gavel/Piano Impact for live mic punctuation!
        public static float[] GenLawAndOrderDunDun()
        {
            int frames = (int)(SR * 1.15);
            float[] s = new float[frames * 2];
            var rnd = new Random(911);
            double[] hits = new double[] { 0.005, 0.185 };
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;
                for (int h = 0; h < 2; h++)
                {
                    double dt = t - hits[h];
                    if (dt >= 0.0)
                    {
                        float env = (float)(Math.Min(1.0, dt / 0.003) * Math.Exp(-dt * (h == 1 ? 3.2 : 7.5)));
                        // Dark courtroom low C2 + F#2 tritone + metallic anvil transient
                        float body = (float)Math.Sin(2.0 * Math.PI * 65.41 * dt) * 0.52f
                                   + (float)Math.Sin(2.0 * Math.PI * 92.50 * dt) * 0.32f
                                   + (float)Math.Sin(2.0 * Math.PI * 130.81 * dt) * 0.24f;
                        float slap = (dt < 0.032) ? (((float)rnd.NextDouble() * 2f - 1f) * (float)Math.Exp(-dt * 95.0) * 0.55f) : 0f;
                        v += (body + slap) * env * 0.85f;
                    }
                }
                v = (float)Math.Tanh(v * 1.45f) * 0.84f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }

        // Awkward Dead-Silence Crickets ("chirp-chirp-chirp... chirp-chirp-chirp")
        public static float[] GenCrickets()
        {
            int frames = (int)(SR * 1.45);
            float[] s = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                bool bout = (t >= 0.04 && t < 0.56) || (t >= 0.82 && t < 1.34);
                if (!bout) continue;
                double bt = (t < 0.7) ? (t - 0.04) : (t - 0.82);
                double pulse = Math.Max(0.0, Math.Sin(2.0 * Math.PI * 16.5 * bt));
                float env = (float)Math.Pow(pulse, 3.0);
                float carrier = (float)Math.Sin(2.0 * Math.PI * 4320.0 * t) + 0.3f * (float)Math.Sin(2.0 * Math.PI * 8640.0 * t);
                float v = carrier * env * 0.26f;
                s[f * 2] = v * 0.9f; s[f * 2 + 1] = v * 1.1f;
            }
            return s;
        }

        public static float[] GenSitcomChuckle()
        {
            // Punchy rimshot ("Ba-Dum-Tss!") — classic instant deadpan bad-joke killer!
            int frames = (int)(SR * 1.05);
            float[] s = new float[frames * 2];
            var rnd = new Random(77);
            for (int f = 0; f < frames; f++)
            {
                double t = f / (double)SR;
                float v = 0f;
                // "Ba" (snare ruff at 0.01s)
                if (t >= 0.01 && t < 0.14)
                {
                    double dt = t - 0.01;
                    float sn = ((float)Math.Sin(2.0 * Math.PI * 185.0 * dt) * 0.5f + ((float)rnd.NextDouble() * 2f - 1f) * 0.65f) * (float)Math.Exp(-dt * 28.0);
                    v += sn * 0.62f;
                }
                // "Dum" (low floor tom at 0.145s)
                if (t >= 0.145 && t < 0.36)
                {
                    double dt = t - 0.145;
                    double freq = 96.0 + 48.0 * Math.Exp(-dt * 24.0);
                    v += (float)Math.Sin(2.0 * Math.PI * freq * dt) * (float)Math.Exp(-dt * 12.0) * 0.72f;
                }
                // "Tsss!" (bright splash cymbal at 0.33s)
                if (t >= 0.33)
                {
                    double dt = t - 0.33;
                    float nz = ((float)rnd.NextDouble() * 2f - 1f);
                    float metallic = (float)(Math.Sin(2.0 * Math.PI * 3410.0 * dt) + Math.Sin(2.0 * Math.PI * 5270.0 * dt) + Math.Sin(2.0 * Math.PI * 7190.0 * dt)) * 0.15f;
                    v += (nz * 0.65f + metallic) * (float)Math.Exp(-dt * 4.8) * 0.48f;
                }
                v = (float)Math.Tanh(v * 1.35f) * 0.82f;
                s[f * 2] = v; s[f * 2 + 1] = v;
            }
            return s;
        }
    }
}
