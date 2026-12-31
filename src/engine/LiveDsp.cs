using System;
using NAudio.Wave;

namespace DiscordTalkboy
{
    public class ClipPlaybackProvider : ISampleProvider
    {
        private readonly float[] _samples;
        private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        private readonly bool _loop;
        private float _volume;
        private volatile int _pos;
        private volatile bool _stopped;

        public event Action Finished;
        public WaveFormat WaveFormat { get { return _format; } }
        public float Progress { get { return _samples.Length > 0 ? (float)_pos / _samples.Length : 0f; } }
        public bool IsStopped { get { return _stopped; } }

        public ClipPlaybackProvider(float[] stereoFloat48k, float volume, bool loop)
        {
            _samples = stereoFloat48k; _volume = volume; _loop = loop;
        }

        public void Stop() { _stopped = true; }

        public int Read(float[] buffer, int offset, int count)
        {
            if (_stopped || _samples == null || _samples.Length == 0) return 0;
            int written = 0;
            while (written < count)
            {
                int rem = _samples.Length - _pos;
                if (rem <= 0)
                {
                    if (_loop && !_stopped) { _pos = 0; rem = _samples.Length; }
                    else { _stopped = true; Action cb = Finished; if (cb != null) cb(); break; }
                }
                int chunk = Math.Min(rem, count - written);
                float vol = _volume;
                int p = _pos;
                for (int i = 0; i < chunk; i++) buffer[offset + written + i] = _samples[p + i] * vol;
                _pos = p + chunk;
                written += chunk;
            }
            return written;
        }
    }

    public class LiveBeepProvider : ISampleProvider
    {
        private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public volatile bool Active = false;
        public volatile float Volume = 0.55f;
        private double _phase = 0;
        private float _env = 0f;
        public WaveFormat WaveFormat { get { return _format; } }

        public int Read(float[] buffer, int offset, int count)
        {
            bool on = Active; float vol = Volume;
            const double inc = 2.0 * Math.PI * 1000.0 / 48000.0;
            for (int i = 0; i < count; i += 2)
            {
                if (on) { _env += 0.008f; if (_env > 1f) _env = 1f; }
                else { _env -= 0.008f; if (_env < 0f) _env = 0f; }
                if (_env > 0.0001f)
                {
                    float s = (float)Math.Sin(_phase) * vol * _env;
                    _phase += inc; if (_phase > 6.283185307179586) _phase -= 6.283185307179586;
                    buffer[offset + i] = s; buffer[offset + i + 1] = s;
                }
                else { buffer[offset + i] = 0f; buffer[offset + i + 1] = 0f; }
            }
            return count;
        }
    }

    // Non-Ducking Stealth Overlay Mixer: plays psychological gaslight cues (smoke detector chirp, phantom ping,
    // binaural room knock, USB disconnect, phone buzz) UNDERNEATH the user's open mic so their voice never cuts out!
    public class OverlaySfxProvider : ISampleProvider
    {
        private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        private readonly object _lock = new object();
        private float[] _clip = null;
        private int _pos = 0;
        private float _gain = 0.8f;
        public WaveFormat WaveFormat { get { return _format; } }

        public void Trigger(float[] stereo48k, float gain)
        {
            if (stereo48k == null || stereo48k.Length < 4) return;
            lock (_lock)
            {
                _clip = stereo48k;
                _pos = 0;
                _gain = gain;
            }
        }

        public void Clear()
        {
            lock (_lock) { _clip = null; _pos = 0; }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                if (_clip == null || _pos >= _clip.Length)
                {
                    for (int i = 0; i < count; i++) buffer[offset + i] = 0f;
                    return count;
                }
                int avail = Math.Min(count, _clip.Length - _pos);
                float g = _gain;
                for (int i = 0; i < avail; i++) buffer[offset + i] = _clip[_pos + i] * g;
                _pos += avail;
                if (_pos >= _clip.Length) _clip = null;
                for (int i = avail; i < count; i++) buffer[offset + i] = 0f;
                return count;
            }
        }
    }

    // Real-Time Sidetone Monitor Provider ("Hear Myself" for testing Live Voice Changer FX)
    public class SidetoneProvider : ISampleProvider
    {
        private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        private readonly float[] _ring = new float[48000 * 2 / 4];
        private int _r = 0, _w = 0, _c = 0;
        private readonly object _lock = new object();
        public volatile bool Enabled = false;
        public volatile float Volume = 0.55f;
        public WaveFormat WaveFormat { get { return _format; } }

        public void Push(float[] stereo, int offset, int count)
        {
            if (!Enabled) return;
            lock (_lock)
            {
                int cap = _ring.Length;
                int maxLat = 48000 * 2 * 60 / 1000;
                if (_c + count > maxLat)
                {
                    int drop = (_c + count) - (maxLat / 2); drop -= (drop % 2);
                    if (drop > _c) drop = _c;
                    _r = (_r + drop) % cap; _c -= drop;
                }
                for (int i = 0; i < count; i++)
                {
                    _ring[_w] = stereo[offset + i];
                    _w++; if (_w >= cap) _w = 0;
                    if (_c < cap) _c++; else { _r++; if (_r >= cap) _r = 0; }
                }
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (!Enabled)
            {
                for (int i = 0; i < count; i++) buffer[offset + i] = 0f;
                return count;
            }
            lock (_lock)
            {
                int toRead = Math.Min(count, _c); toRead -= (toRead % 2);
                float v = Volume; int cap = _ring.Length;
                for (int i = 0; i < toRead; i++)
                {
                    buffer[offset + i] = _ring[_r] * v;
                    _r++; if (_r >= cap) _r = 0;
                }
                _c -= toRead;
                for (int i = toRead; i < count; i++) buffer[offset + i] = 0f;
                return count;
            }
        }
    }

    // Real-Time Procedural Background Ambience Engine (zero files, 0% GPU)
    public class AmbienceProvider : ISampleProvider
    {
        private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public volatile string Mode = "off"; // off, helicopter, sirens, storm, drivethru, crowd
        public volatile float Volume = 0.34f;
        private double _t = 0.0;
        private double _p1 = 0.0;
        private float _lp1 = 0f, _lp2 = 0f, _bp1 = 0f;
        private uint _rng = 0xCAFEBABE;
        public WaveFormat WaveFormat { get { return _format; } }

        private float Rand()
        {
            _rng ^= _rng << 13; _rng ^= _rng >> 17; _rng ^= _rng << 5;
            return ((_rng & 0xFFFF) / 32768f) - 1f;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            string m = Mode ?? "off";
            if (m == "off" || Volume <= 0.001f)
            {
                for (int i = 0; i < count; i++) buffer[offset + i] = 0f;
                return count;
            }
            float vol = Volume;
            const double dt = 1.0 / 48000.0;
            for (int i = 0; i < count; i += 2)
            {
                _t += dt;
                if (_t >= 3600.0) _t -= 3600.0; // prevent floating-point drift over multi-day uptime
                float n = Rand();
                float s = 0f;

                if (m == "helicopter")
                {
                    _lp1 += 0.032f * (n - _lp1);
                    float chop = 0.35f + 0.65f * (float)Math.Pow(0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 13.5 * _t), 2.5);
                    float turbine = (float)Math.Sin(2.0 * Math.PI * 112.0 * _t) * 0.14f + (float)Math.Sin(2.0 * Math.PI * 224.0 * _t) * 0.07f;
                    s = (_lp1 * 2.8f * chop + turbine) * 0.82f;
                }
                else if (m == "sirens")
                {
                    double lfo = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 0.24 * _t);
                    double freq = 620.0 + 680.0 * lfo;
                    _p1 += 2.0 * Math.PI * freq * dt;
                    if (_p1 > 6.283185307179586) _p1 -= 6.283185307179586;
                    float swell = 0.45f + 0.55f * (float)(0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 0.08 * _t));
                    float wail = (float)Math.Tanh(Math.Sin(_p1) * 1.9) * 0.42f * swell;
                    _lp1 += 0.015f * (n - _lp1);
                    s = wail + _lp1 * 0.35f;
                }
                else if (m == "storm")
                {
                    _lp1 += 0.09f * (n - _lp1);
                    _lp2 += 0.008f * (n - _lp2);
                    float gust = 0.45f + 0.55f * (float)(0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 0.13 * _t));
                    double cycle = _t % 9.5;
                    float thunder = (cycle < 2.2) ? (_lp2 * 4.5f * (float)Math.Exp(-cycle * 1.4)) : 0f;
                    s = _lp1 * 0.75f * gust + thunder;
                }
                else if (m == "drivethru")
                {
                    _lp1 += 0.18f * (n - _lp1);
                    float sizzle = (n - _lp1) * 0.16f;
                    float hum = (float)Math.Sin(2.0 * Math.PI * 120.0 * _t) * 0.08f;
                    double cyc = _t % 5.2;
                    float beep = 0f;
                    if (cyc < 0.75)
                    {
                        double sub = cyc % 0.25;
                        if (sub < 0.11) beep = (float)Math.Sin(2.0 * Math.PI * 2650.0 * _t) * 0.30f;
                    }
                    s = sizzle + hum + beep;
                }
                else if (m == "crowd")
                {
                    _lp1 += 0.055f * (n - _lp1);
                    _bp1 += 0.16f * (_lp1 - _bp1);
                    float swell = 0.55f + 0.45f * (float)(0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 0.19 * _t));
                    s = (_lp1 - _bp1 * 0.4f) * 2.2f * swell;
                }

                float v = Math.Max(-0.92f, Math.Min(0.92f, s * vol));
                buffer[offset + i] = v;
                buffer[offset + i + 1] = v;
            }
            return count;
        }
    }

    // Real-Time Live Mic Voice Changer + Voicelab + Auto-PTT Tactical Radio
    public class MicPassthroughProvider : ISampleProvider
    {
        private readonly WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        private readonly float[] _ring;
        private readonly int _cap;
        private int _readPos, _writePos, _count;
        private readonly object _lock = new object();

        public volatile bool Enabled = true;
        public volatile bool Ducked = false;
        public volatile float Gain = 1.0f;
        public volatile string LiveFx = "off";
        public volatile string AutoPunctuate = "off"; // off | boom | dundun | crickets | rimshot | beep
        public SidetoneProvider Sidetone;
        public WaveFormat WaveFormat { get { return _format; } }

        // Volatile Live Voicelab sliders (active when LiveFx == "custom")
        public volatile float LabPitch = 0f;
        public volatile float LabCrunch = 0f;
        public volatile float LabRadio = 0f;
        public volatile float LabEcho = 0f;
        public volatile float LabRobot = 0f;
        public volatile float LabBass = 0f;
        public volatile float LabLag = 0f;

        private string _lastAppliedFx = "off";
        private double _hpX1, _hpX2, _hpY1, _hpY2;
        private double _lpX1, _lpX2, _lpY1, _lpY2;
        private double _ringPhase = 0;
        private int _decimCounter = 0;
        private float _decimHold = 0f;
        private readonly float[] _combBuf = new float[420];
        private readonly float[] _combBuf2 = new float[290];
        private int _combIdx = 0, _combIdx2 = 0;
        private readonly float[] _echoBuf = new float[48000];
        private int _echoIdx = 0;

        private const int PitchBufLen = 4096;
        private const int PitchWin = 2048;
        private readonly float[] _pitchBuf = new float[PitchBufLen];
        private int _pitchWrite = 0;
        private double _pitchPhaseA = 0.0, _pitchPhaseB = 0.0;
        private float _bassState = 0f;

        private float _vadEnv = 0f;
        private int _vadTalkSamples = 0;
        private int _vadQuietSamples = 0;
        private bool _vadWasTalking = false;
        private int _rogerPos = -1;
        private readonly float[] _rogerClip;
        private int _metaChimePos = -1;
        private int _metaShutterPos = -1;
        private int _metaWakeCooldown = 0;
        private readonly float[] _metaChimeClip;
        private readonly float[] _metaShutterClip;

        private readonly float[] _lagGrain = new float[2400];
        private int _lagWrite = 0, _lagRead = 0, _lagState = 0, _lagSamplesLeft = 0;
        private uint _rng = 0x1337BEEF;

        // 24-Band Polyphonic Studio Vocoder ("Whatcha Say" Prismizer Choir & West Coast Talkbox)
        private readonly RealTimeVocoderCore _vocoder = new RealTimeVocoderCore();

        // Live Reality-TV Auto-Censor Rant state ("tvbleep")
        private int _tvSpeechPassLeft = 24000;
        private int _tvConsonantLeadLeft = 0;
        private int _tvBleepLeft = 0;
        private double _tvBleepPhase = 0.0;
        private float _tvBleepMix = 0f;

        // Broken AUX Cable Short state ("auxshort")
        private int _auxState = 0;
        private int _auxSamplesLeft = 0;
        private double _auxHumPhase = 0.0;

        // Hands-free Sentence-End Auto-Punctuation state (Vine Boom / DUN-DUN / Crickets / Rimshot)
        private string _lastPunctMode = "off";
        private float[] _punctClip = null;
        private int _punctPos = -1;
        private float _punctEnv = 0f;
        private int _punctTalkSamples = 0;
        private int _punctQuietSamples = 0;
        private int _punctCooldownSamples = 0;
        private bool _punctArmed = false;

        public MicPassthroughProvider()
        {
            _cap = 48000 * 2 / 4;
            _ring = new float[_cap];
            _rogerClip = TalkboySynth.GenRadioRoger();
            _metaChimeClip = StudioMemeEdits.GenMetaGlassesChime();
            _metaShutterClip = StudioMemeEdits.GenMetaShutter();
        }

        public void SetPunctuationClip(string mode, float[] stereoClip)
        {
            lock (_lock)
            {
                AutoPunctuate = mode ?? "off";
                _lastPunctMode = AutoPunctuate;
                _punctClip = stereoClip;
                _punctPos = -1;
                _punctArmed = false;
                _punctTalkSamples = 0;
                _punctQuietSamples = 0;
            }
        }

        private void ResetFxState()
        {
            _hpX1 = _hpX2 = _hpY1 = _hpY2 = 0;
            _lpX1 = _lpX2 = _lpY1 = _lpY2 = 0;
            _bassState = 0f;
            _decimCounter = 0; _decimHold = 0f;
            _vadEnv = 0f; _vadTalkSamples = 0; _vadQuietSamples = 0; _vadWasTalking = false; _rogerPos = -1;
            _metaChimePos = -1; _metaShutterPos = -1; _metaWakeCooldown = 0;
            _lagState = 0; _lagSamplesLeft = 0;
            _tvSpeechPassLeft = 22000; _tvConsonantLeadLeft = 0; _tvBleepLeft = 0; _tvBleepMix = 0f;
            _auxState = 0; _auxSamplesLeft = 0;
            _vocoder.Reset();
            Array.Clear(_echoBuf, 0, _echoBuf.Length);
            Array.Clear(_combBuf, 0, _combBuf.Length);
            Array.Clear(_combBuf2, 0, _combBuf2.Length);
            Array.Clear(_lagGrain, 0, _lagGrain.Length);
        }

        private float NextRand()
        {
            _rng ^= _rng << 13; _rng ^= _rng >> 17; _rng ^= _rng << 5;
            return ((_rng & 0xFFFF) / 32768f) - 1f;
        }

        public void PushStereo48k(float[] data, int len)
        {
            lock (_lock)
            {
                int maxLatency = 48000 * 2 * 60 / 1000;
                if (_count + len > maxLatency)
                {
                    int drop = (_count + len) - (maxLatency / 2); drop -= (drop % 2);
                    if (drop > _count) drop = _count;
                    _readPos = (_readPos + drop) % _cap; _count -= drop;
                }
                for (int i = 0; i < len; i++)
                {
                    _ring[_writePos] = data[i];
                    _writePos++; if (_writePos >= _cap) _writePos = 0;
                    if (_count < _cap) _count++; else { _readPos++; if (_readPos >= _cap) _readPos = 0; }
                }
            }
        }

        private float BandpassRadio(float x)
        {
            const double hb0 = 0.963653, hb1 = -1.927306, hb2 = 0.963653, ha1 = -1.925983, ha2 = 0.928627;
            double hy = hb0 * x + hb1 * _hpX1 + hb2 * _hpX2 - ha1 * _hpY1 - ha2 * _hpY2;
            _hpX2 = _hpX1; _hpX1 = x; _hpY2 = _hpY1; _hpY1 = hy;

            const double lb0 = 0.028558, lb1 = 0.057116, lb2 = 0.028558, la1 = -1.471201, la2 = 0.585433;
            double ly = lb0 * hy + lb1 * _lpX1 + lb2 * _lpX2 - la1 * _lpY1 - la2 * _lpY2;
            _lpX2 = _lpX1; _lpX1 = hy; _lpY2 = _lpY1; _lpY1 = ly;
            return (float)ly;
        }

        private float PitchShiftTap(double pitchRatio, ref double phase)
        {
            phase += (1.0 - pitchRatio) / PitchWin;
            phase -= Math.Floor(phase);
            double ph1 = phase, ph2 = ph1 + 0.5; if (ph2 >= 1.0) ph2 -= 1.0;
            float s1 = ReadDelayInterp(ph1 * PitchWin);
            float s2 = ReadDelayInterp(ph2 * PitchWin);
            float w1 = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * ph1));
            float w2 = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * ph2));
            return s1 * w1 + s2 * w2;
        }

        private float ReadDelayInterp(double delaySamples)
        {
            double pos = _pitchWrite - delaySamples;
            while (pos < 0) pos += PitchBufLen;
            int i0 = ((int)pos) & (PitchBufLen - 1);
            int i1 = (i0 + 1) & (PitchBufLen - 1);
            float frac = (float)(pos - Math.Floor(pos));
            return _pitchBuf[i0] * (1f - frac) + _pitchBuf[i1] * frac;
        }

        private float ApplyFakeLag(float mono, float intensity)
        {
            if (_lagSamplesLeft <= 0)
            {
                float r = (NextRand() + 1f) * 0.5f;
                float dropCut = 0.45f - intensity * 0.15f;
                float repCut = 0.72f - intensity * 0.12f;
                if (r < dropCut) { _lagState = 0; _lagSamplesLeft = 3600 + (int)(r * 6500); }
                else if (r < repCut) { _lagState = 1; _lagSamplesLeft = 1800 + (int)(r * 3400); }
                else { _lagState = 2; _lagRead = 0; _lagSamplesLeft = 4200 + (int)(r * 4500); }
            }
            _lagSamplesLeft--;
            if (_lagState == 0) { _lagGrain[_lagWrite] = mono; _lagWrite = (_lagWrite + 1) % _lagGrain.Length; return mono; }
            if (_lagState == 1) return 0f;
            float s = _lagGrain[_lagRead]; _lagRead = (_lagRead + 1) % _lagGrain.Length; return s;
        }

        private float ProcessLiveSample(float mono, string fx)
        {
            _pitchBuf[_pitchWrite] = mono;
            float outVal = mono;

            if (fx == "demon")
            {
                float shifted = PitchShiftTap(0.72, ref _pitchPhaseA);
                _bassState += 0.045f * (shifted - _bassState);
                outVal = (float)Math.Tanh((shifted * 1.25f + _bassState * 1.6f)) * 0.92f;
            }
            else if (fx == "boss")
            {
                float p1 = PitchShiftTap(0.707, ref _pitchPhaseA);
                float p2 = PitchShiftTap(0.500, ref _pitchPhaseB);
                float mix = mono * 0.42f + p1 * 0.55f + p2 * 0.50f;
                _bassState += 0.04f * (mix - _bassState);
                int d1 = (_echoIdx - 7200 + _echoBuf.Length) % _echoBuf.Length;
                float wet = _echoBuf[d1] * 0.34f;
                _echoBuf[_echoIdx] = Math.Max(-0.95f, Math.Min(0.95f, mix + wet * 0.4f));
                _echoIdx = (_echoIdx + 1) % _echoBuf.Length;
                outVal = (float)Math.Tanh((mix + _bassState * 1.3f + wet) * 1.35f) * 0.90f;
            }
            else if (fx == "chipmunk")
            {
                outVal = Math.Max(-0.96f, Math.Min(0.96f, PitchShiftTap(1.44, ref _pitchPhaseA) * 1.15f));
            }
            else if (fx == "choir")
            {
                float up5 = PitchShiftTap(1.498, ref _pitchPhaseA);
                float dn4 = PitchShiftTap(0.749, ref _pitchPhaseB);
                float c1 = mono * 0.55f + up5 * 0.38f + dn4 * 0.36f;
                float comb = c1 + _combBuf2[_combIdx2] * 0.42f;
                _combBuf2[_combIdx2] = Math.Max(-1f, Math.Min(1f, comb));
                _combIdx2 = (_combIdx2 + 1) % _combBuf2.Length;
                outVal = (float)Math.Tanh(comb * 1.25f) * 0.88f;
            }
            else if (fx == "bass")
            {
                _bassState += 0.055f * (mono - _bassState);
                outVal = (float)Math.Tanh((mono * 1.6f + _bassState * 5.2f) * 2.8f) * 0.82f;
            }
            else if (fx == "radio")
            {
                float bp = BandpassRadio(mono);
                float sat = (float)Math.Tanh(bp * 3.6f) * 0.85f;
                float mag = Math.Abs(mono);
                _vadEnv = (mag > _vadEnv) ? (_vadEnv * 0.88f + mag * 0.12f) : (_vadEnv * 0.9985f + mag * 0.0015f);
                if (_vadEnv > 0.016f)
                {
                    sat += NextRand() * 0.012f;
                    _vadTalkSamples++;
                    _vadQuietSamples = 0;
                    if (_vadTalkSamples > 10500) _vadWasTalking = true;
                }
                else
                {
                    _vadQuietSamples++;
                    if (_vadWasTalking && _vadQuietSamples > 17500)
                    {
                        _vadWasTalking = false; _vadTalkSamples = 0; _rogerPos = 0;
                    }
                }
                if (_rogerPos >= 0 && _rogerPos < _rogerClip.Length)
                {
                    sat += _rogerClip[_rogerPos] * 0.65f;
                    _rogerPos += 2;
                    if (_rogerPos >= _rogerClip.Length) _rogerPos = -1;
                }
                outVal = Math.Max(-0.95f, Math.Min(0.95f, sat));
            }
            else if (fx == "metaglasses")
            {
                // Ray-Ban Meta Smart Glasses POV open-ear temple mic EQ + auto Wake Chime + POV Shutter Click!
                float bp = BandpassRadio(mono);
                float pov = (float)Math.Tanh((mono * 0.45f + bp * 1.35f) * 2.1f) * 0.86f;
                float mag = Math.Abs(mono);
                _vadEnv = (mag > _vadEnv) ? (_vadEnv * 0.88f + mag * 0.12f) : (_vadEnv * 0.9985f + mag * 0.0015f);
                if (_metaWakeCooldown > 0) _metaWakeCooldown--;
                if (_vadEnv > 0.017f)
                {
                    if (!_vadWasTalking && _vadQuietSamples > 48000 && _metaWakeCooldown <= 0 && _metaChimePos < 0)
                    {
                        _metaChimePos = 0;
                        _metaWakeCooldown = 48000 * 6;
                    }
                    _vadTalkSamples++;
                    _vadQuietSamples = 0;
                    if (_vadTalkSamples > 12000) _vadWasTalking = true;
                }
                else
                {
                    _vadQuietSamples++;
                    if (_vadWasTalking && _vadQuietSamples > 18000)
                    {
                        _vadWasTalking = false; _vadTalkSamples = 0; _metaShutterPos = 0;
                    }
                }
                if (_metaChimePos >= 0 && _metaChimePos < _metaChimeClip.Length)
                {
                    pov += _metaChimeClip[_metaChimePos] * 0.55f;
                    _metaChimePos += 2;
                    if (_metaChimePos >= _metaChimeClip.Length) _metaChimePos = -1;
                }
                if (_metaShutterPos >= 0 && _metaShutterPos < _metaShutterClip.Length)
                {
                    pov += _metaShutterClip[_metaShutterPos] * 0.65f;
                    _metaShutterPos += 2;
                    if (_metaShutterPos >= _metaShutterClip.Length) _metaShutterPos = -1;
                }
                outVal = Math.Max(-0.95f, Math.Min(0.95f, pov));
            }
            else if (fx == "xbox360")
            {
                _decimCounter++;
                if (_decimCounter >= 5) { _decimCounter = 0; _decimHold = BandpassRadio(mono); }
                float mag = Math.Abs(mono);
                _vadEnv = (mag > _vadEnv) ? (_vadEnv * 0.85f + mag * 0.15f) : (_vadEnv * 0.996f + mag * 0.004f);
                float hiss = (_vadEnv > 0.014f) ? (NextRand() * 0.014f) : 0f;
                outVal = (float)Math.Tanh((_decimHold + hiss) * 7.5f) * 0.78f;
            }
            else if (fx == "megaphone")
            {
                float bp = BandpassRadio(mono);
                float dist = (float)Math.Tanh(bp * 6.0f) * 0.85f;
                int idx = (_echoIdx - 580 + _echoBuf.Length) % _echoBuf.Length;
                float outS = dist * 0.85f + _echoBuf[idx] * 0.25f;
                _echoBuf[_echoIdx] = dist; _echoIdx = (_echoIdx + 1) % _echoBuf.Length;
                outVal = Math.Max(-0.95f, Math.Min(0.95f, outS));
            }
            else if (fx == "robot")
            {
                _ringPhase += 2.0 * Math.PI * 68.0 / 48000.0;
                if (_ringPhase > 6.283185307179586) _ringPhase -= 6.283185307179586;
                float mod = mono * (0.45f + 0.55f * (float)Math.Sin(_ringPhase));
                float comb = mod + _combBuf[_combIdx] * 0.62f;
                _combBuf[_combIdx] = Math.Max(-1f, Math.Min(1f, comb));
                _combIdx = (_combIdx + 1) % _combBuf.Length;
                outVal = (float)Math.Tanh(comb * 1.4f) * 0.88f;
            }
            else if (fx == "cave")
            {
                int d1 = (_echoIdx - 8800 + _echoBuf.Length) % _echoBuf.Length;
                int d2 = (_echoIdx - 16500 + _echoBuf.Length) % _echoBuf.Length;
                float wet = _echoBuf[d1] * 0.45f + _echoBuf[d2] * 0.32f;
                float outS = mono * 0.80f + wet;
                _echoBuf[_echoIdx] = Math.Max(-0.95f, Math.Min(0.95f, mono + wet * 0.52f));
                _echoIdx = (_echoIdx + 1) % _echoBuf.Length;
                outVal = Math.Max(-0.96f, Math.Min(0.96f, outS));
            }
            else if (fx == "fakelag")
            {
                outVal = ApplyFakeLag(mono, 0.8f);
            }
            else if (fx == "tvbleep")
            {
                // Live Reality-TV Auto-Censor Mic: passes ~0.48s of clean speech, then on the next syllable burst
                // keeps the first 38ms consonant and fires a 215ms loudness-matched 1kHz TV bleep!
                float mag = Math.Abs(mono);
                _vadEnv = (mag > _vadEnv) ? (_vadEnv * 0.90f + mag * 0.10f) : (_vadEnv * 0.9988f + mag * 0.0012f);

                if (_tvBleepLeft > 0)
                {
                    _tvBleepLeft--;
                    _tvBleepMix = Math.Min(1f, _tvBleepMix + 0.006f);
                    if (_tvBleepLeft == 0)
                    {
                        float r = (NextRand() + 1f) * 0.5f;
                        _tvSpeechPassLeft = 20000 + (int)(r * 13000); // ~0.42s..0.68s clean speech before next auto-bleep
                    }
                }
                else
                {
                    _tvBleepMix = Math.Max(0f, _tvBleepMix - 0.006f);
                    if (_tvConsonantLeadLeft > 0)
                    {
                        _tvConsonantLeadLeft--;
                        if (_tvConsonantLeadLeft == 0)
                        {
                            float r = (NextRand() + 1f) * 0.5f;
                            _tvBleepLeft = 9600 + (int)(r * 4200); // 200..285ms broadcast bleep
                        }
                    }
                    else if (_vadEnv > 0.022f)
                    {
                        _tvSpeechPassLeft--;
                        if (_tvSpeechPassLeft <= 0)
                        {
                            _tvConsonantLeadLeft = 1824; // preserve 38ms leading consonant!
                        }
                    }
                }

                if (_tvBleepMix > 0.001f)
                {
                    _tvBleepPhase += 2.0 * Math.PI * 1000.0 / 48000.0;
                    if (_tvBleepPhase > 6.283185307179586) _tvBleepPhase -= 6.283185307179586;
                    float amp = Math.Max(0.36f, Math.Min(0.68f, _vadEnv * 2.4f));
                    float tone = ((float)Math.Sin(_tvBleepPhase) + 0.08f * (float)Math.Sin(3.0 * _tvBleepPhase)) * amp;
                    outVal = mono * (1f - _tvBleepMix) + tone * _tvBleepMix;
                }
                else outVal = mono;
            }
            else if (fx == "auxshort")
            {
                // Broken Headset AUX Jack Troll: intermittent contact drops + 60Hz ground hum + plug static crackle!
                float mag = Math.Abs(mono);
                _vadEnv = (mag > _vadEnv) ? (_vadEnv * 0.88f + mag * 0.12f) : (_vadEnv * 0.9985f + mag * 0.0015f);
                if (_auxSamplesLeft <= 0)
                {
                    float r = (NextRand() + 1f) * 0.5f;
                    if (r < 0.60f) { _auxState = 0; _auxSamplesLeft = 6000 + (int)(r * 14000); }       // normal pass
                    else if (r < 0.84f) { _auxState = 1; _auxSamplesLeft = 1200 + (int)(r * 3000); }   // dead drop + hum
                    else { _auxState = 2; _auxSamplesLeft = 900 + (int)(r * 1800); }                   // plug static scratch
                }
                _auxSamplesLeft--;
                _auxHumPhase += 2.0 * Math.PI * 60.0 / 48000.0;
                if (_auxHumPhase > 6.283185307179586) _auxHumPhase -= 6.283185307179586;

                if (_vadEnv < 0.012f) outVal = mono;
                else if (_auxState == 0) outVal = mono;
                else if (_auxState == 1)
                {
                    float hum = ((float)Math.Sin(_auxHumPhase) * 0.12f + (float)Math.Sin(3.0 * _auxHumPhase) * 0.08f);
                    outVal = hum;
                }
                else
                {
                    float crack = (Math.Abs(NextRand()) > 0.72f) ? (NextRand() * 0.52f) : 0f;
                    outVal = (float)Math.Tanh((mono * 0.25f + crack) * 2.2f) * 0.78f;
                }
            }
            else if (fx == "custom")
            {
                float s = mono;
                float lp = LabPitch, lr = LabRadio, lrob = LabRobot, lb = LabBass, lc = LabCrunch, le = LabEcho, ll = LabLag;
                if (Math.Abs(lp) > 0.15f)
                {
                    double ratio = Math.Pow(2.0, lp / 12.0);
                    s = PitchShiftTap(ratio, ref _pitchPhaseA);
                }
                if (lr > 0.02f)
                {
                    float bp = BandpassRadio(s);
                    s = s * (1f - lr) + bp * lr * 1.3f;
                }
                if (lrob > 0.02f)
                {
                    _ringPhase += 2.0 * Math.PI * 70.0 / 48000.0;
                    if (_ringPhase > 6.283185307179586) _ringPhase -= 6.283185307179586;
                    float rob = s * (0.4f + 0.6f * (float)Math.Sin(_ringPhase)) + _combBuf[_combIdx] * 0.55f;
                    _combBuf[_combIdx] = Math.Max(-1f, Math.Min(1f, rob));
                    _combIdx = (_combIdx + 1) % _combBuf.Length;
                    s = s * (1f - lrob) + rob * lrob;
                }
                if (lb > 0.02f)
                {
                    _bassState += 0.05f * (s - _bassState);
                    s += _bassState * (lb * 3.8f);
                }
                if (lc > 0.02f)
                {
                    float drive = 1f + lc * 9.5f;
                    s = (float)Math.Tanh(s * drive) * (0.95f - lc * 0.14f);
                }
                if (le > 0.02f)
                {
                    int d1 = (_echoIdx - 8400 + _echoBuf.Length) % _echoBuf.Length;
                    float wet = _echoBuf[d1] * (le * 0.65f);
                    _echoBuf[_echoIdx] = Math.Max(-0.95f, Math.Min(0.95f, s + wet * 0.5f));
                    _echoIdx = (_echoIdx + 1) % _echoBuf.Length;
                    s += wet;
                }
                if (ll > 0.05f)
                {
                    s = ApplyFakeLag(s, ll);
                }
                outVal = Math.Max(-0.96f, Math.Min(0.96f, s));
            }

            _pitchWrite = (_pitchWrite + 1) & (PitchBufLen - 1);
            return outVal;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            bool pushSidetone = false;
            SidetoneProvider st = Sidetone;

            lock (_lock)
            {
                int toRead = Math.Min(count, _count); toRead -= (toRead % 2);
                bool active = Enabled && !Ducked;
                float g = Gain;
                string fx = LiveFx ?? "off";
                if (!string.Equals(fx, _lastAppliedFx, StringComparison.Ordinal))
                {
                    ResetFxState();
                    _lastAppliedFx = fx;
                }
                bool hasFx = (fx != "off");

                for (int i = 0; i < toRead; i += 2)
                {
                    float sL = _ring[_readPos]; _readPos++; if (_readPos >= _cap) _readPos = 0;
                    float sR = _ring[_readPos]; _readPos++; if (_readPos >= _cap) _readPos = 0;
                    if (active)
                    {
                        float monoIn = (sL + sR) * 0.5f * g;
                        float oL, oR;

                        if (fx == "prismizer" || fx == "talkbox")
                        {
                            _vocoder.ProcessSample(monoIn, fx == "talkbox", true, out oL, out oR);
                        }
                        else if (hasFx)
                        {
                            float proc = ProcessLiveSample(monoIn, fx);
                            oL = proc; oR = proc;
                        }
                        else
                        {
                            oL = sL * g; oR = sR * g;
                        }

                        // Hands-free Sentence-End Auto-Punctuation (Vine Boom / DUN-DUN / Crickets / Rimshot)
                        if (_punctClip != null && AutoPunctuate != "off")
                        {
                            if (_punctCooldownSamples > 0) _punctCooldownSamples--;
                            float magP = Math.Abs(monoIn);
                            _punctEnv = (magP > _punctEnv) ? (_punctEnv * 0.90f + magP * 0.10f) : (_punctEnv * 0.9988f + magP * 0.0012f);
                            if (_punctEnv > 0.020f)
                            {
                                _punctTalkSamples++;
                                _punctQuietSamples = 0;
                                if (_punctTalkSamples > 11000) _punctArmed = true; // >= 230ms real speech
                            }
                            else
                            {
                                _punctQuietSamples++;
                                if (_punctArmed && _punctQuietSamples > 13500 && _punctCooldownSamples <= 0) // 280ms end-of-phrase pause!
                                {
                                    _punctArmed = false;
                                    _punctTalkSamples = 0;
                                    _punctPos = 0;
                                    _punctCooldownSamples = 86000; // 1.8s anti-spam cooldown
                                }
                            }

                            if (_punctPos >= 0 && _punctPos + 1 < _punctClip.Length)
                            {
                                oL += _punctClip[_punctPos] * 0.78f;
                                oR += _punctClip[_punctPos + 1] * 0.78f;
                                _punctPos += 2;
                                if (_punctPos >= _punctClip.Length) _punctPos = -1;
                            }
                        }

                        if (oL > 0.98f) oL = 0.98f; else if (oL < -0.98f) oL = -0.98f;
                        if (oR > 0.98f) oR = 0.98f; else if (oR < -0.98f) oR = -0.98f;
                        buffer[offset + i] = oL; buffer[offset + i + 1] = oR;
                    }
                    else { buffer[offset + i] = 0f; buffer[offset + i + 1] = 0f; }
                }
                _count -= toRead;
                for (int i = toRead; i < count; i++) buffer[offset + i] = 0f;
                pushSidetone = (active && st != null && st.Enabled);
            }

            // Push to sidetone outside _lock to eliminate nested lock ordering
            if (pushSidetone) st.Push(buffer, offset, count);
            return count;
        }
    }

    // Downmixes 3+ channel audio (e.g. 5.1 / 7.1 imported files) cleanly to stereo before resampling
    public class MultiChannelToStereoProvider : ISampleProvider
    {
        private readonly ISampleProvider _src;
        private readonly int _srcCh;
        private readonly WaveFormat _outFmt;
        private float[] _tmp = new float[0];

        public MultiChannelToStereoProvider(ISampleProvider source)
        {
            _src = source;
            _srcCh = source.WaveFormat.Channels;
            _outFmt = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get { return _outFmt; } }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int need = frames * _srcCh;
            if (_tmp.Length < need) _tmp = new float[need];
            int read = _src.Read(_tmp, 0, need);
            int gotFrames = read / _srcCh;
            for (int f = 0; f < gotFrames; f++)
            {
                int b = f * _srcCh;
                float l = _tmp[b];
                float r = (_srcCh >= 2) ? _tmp[b + 1] : l;
                if (_srcCh >= 6)
                {
                    float c = _tmp[b + 2] * 0.707f;
                    l += c; r += c;
                    l += _tmp[b + 4] * 0.5f; r += _tmp[b + 5] * 0.5f;
                    if (_srcCh >= 8) { l += _tmp[b + 6] * 0.5f; r += _tmp[b + 7] * 0.5f; }
                }
                else if (_srcCh >= 3)
                {
                    float c = _tmp[b + 2] * 0.707f;
                    l += c; r += c;
                }
                buffer[offset + f * 2] = Math.Max(-1f, Math.Min(1f, l));
                buffer[offset + f * 2 + 1] = Math.Max(-1f, Math.Min(1f, r));
            }
            return gotFrames * 2;
        }
    }
}
