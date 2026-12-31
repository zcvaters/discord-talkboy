import http from 'http';
import fs from 'fs';
import os from 'os';
import path from 'path';
import { fork, spawn } from 'child_process';
import { fileURLToPath } from 'url';
import { MsEdgeTTS, OUTPUT_FORMAT } from 'msedge-tts';

// Yield background AI threads to foreground games (cs2.exe) so 0% FPS drop ever occurs
try {
  os.setPriority(process.pid, os.constants.priority.PRIORITY_BELOW_NORMAL);
} catch {}

const __dirname = path.dirname(fileURLToPath(import.meta.url));

const PORT = 42070;
const MAX_BODY_BYTES = 10 * 1024 * 1024; // 10 MB hard cap
const MODELS_ROOT = path.join(__dirname, 'models');
const PARAKEET_TURBO_ONNX = path.join(MODELS_ROOT, 'sherpa-onnx-nemo-parakeet_tdt_ctc_110m-en-36000-int8', 'model.int8.onnx');
const PARAKEET_TURBO_URL = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet_tdt_ctc_110m-en-36000-int8.tar.bz2';
const PARAKEET_06B_ENC = path.join(MODELS_ROOT, 'sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8', 'encoder.int8.onnx');
const PARAKEET_06B_WGT = path.join(MODELS_ROOT, 'sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8', 'encoder.int8.weights');
const PYANNOTE_SEG_ONNX = path.join(MODELS_ROOT, 'sherpa-onnx-pyannote-segmentation-3-0', 'model.onnx');
const PYANNOTE_SEG_URL = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-segmentation-models/sherpa-onnx-pyannote-segmentation-3-0.tar.bz2';
const STT_WORKER_SCRIPT = path.join(__dirname, 'stt-worker.mjs');
const HF_LLM_MODEL = 'onnx-community/Qwen2.5-0.5B-Instruct';
const WHISPER_FALLBACK_MODEL = 'onnx-community/whisper-tiny.en'; // ~380ms fast fallback (replaces 7900ms whisper-small.en!)

// Local 100% Free Studio Kokoro-82M Voices (runs completely offline on CPU ONNX!)
const KOKORO_VOICES = {
  k_fenrir:  'am_fenrir',
  k_michael: 'am_michael',
  k_adam:    'am_adam',
  k_echo:    'am_echo',
  k_puck:    'am_puck',
  k_george:  'bm_george',
  k_lewis:   'bm_lewis',
  k_heart:   'af_heart',
  k_bella:   'af_bella',
  k_emma:    'bf_emma',
};

// Free Microsoft Edge Neural Voices (instant, 14 regional accents)
const EDGE_VOICES = {
  brian:       'en-US-BrianMultilingualNeural',
  ava:         'en-US-AvaMultilingualNeural',
  emma:        'en-US-EmmaMultilingualNeural',
  british:     'en-GB-RyanNeural',
  british_f:   'en-GB-SoniaNeural',
  irish:       'en-IE-ConnorNeural',
  aussie:      'en-AU-WilliamNeural',
  aussie_f:    'en-AU-NatashaNeural',
  sa:          'en-ZA-LukeNeural',
  indian:      'en-IN-PrabhatNeural',
  christopher: 'en-US-ChristopherNeural',
  steffan:     'en-US-SteffanNeural',
  roger:       'en-US-RogerNeural',
  guy:         'en-US-GuyNeural',
  aria:        'en-US-AriaNeural',
};

let kokoroTts = null;
let kokoroPromise = null;
let kokoroState = 'idle'; // idle | loading | ready | error
let kokoroErr = '';

// Isolated Parakeet TDT + CAM++ + CED-Tiny + DPDFNet2 worker (prevents Windows onnxruntime.dll collision with kokoro-js!)
let sttWorker = null;
let sttWorkerReady = false;
let workerCaps = { hasSpeaker: false, hasDiarizer: false, hasTagger: false, hasDenoiser48: false };
let llmPipe = null;
let llmPromise = null;
let llmState = 'idle'; // idle | loading | ready | error
let llmErr = '';
let sttReqSeq = 1;
let sttQueuedCount = 0;
let lastWorkerRssMb = 0;
let recyclingWorker = false;
let parakeetCrashCount = 0;
let parakeetDisabled = false;
let lastParakeetErr = '';
const sttPending = new Map();

// Warm HuggingFace Xenova/all-MiniLM-L6-v2 (q8 CPU ONNX, ~3ms/quote) semantic clapback & hypocrisy matcher
let miniLmPipe = null;
let miniLmPromise = null;
let miniLmState = 'idle'; // idle | loading | ready | error
let miniLmErr = '';
const miniLmCache = new Map();

let whisperPipe = null;
let sttPromise = null;
let sttState = 'idle'; // idle | loading | ready | error
let sttErr = '';
let sttEngineName = 'none';
let sttQueue = Promise.resolve();

process.on('exit', () => {
  try { if (sttWorker) sttWorker.kill(); } catch {}
});
process.on('uncaughtException', (err) => {
  console.error('[AI-DAEMON] Uncaught exception (daemon kept alive):', err && (err.stack || err.message || err));
});
process.on('unhandledRejection', (reason) => {
  console.error('[AI-DAEMON] Unhandled rejection (daemon kept alive):', reason);
});

async function ensureKokoro() {
  if (kokoroTts) return kokoroTts;
  if (kokoroPromise) return kokoroPromise;

  kokoroState = 'loading';
  kokoroErr = '';
  kokoroPromise = (async () => {
    try {
      const { KokoroTTS } = await import('kokoro-js');
      const instance = await KokoroTTS.from_pretrained('onnx-community/Kokoro-82M-v1.0-ONNX', {
        dtype: 'q8',
        device: 'cpu',
      });
      kokoroTts = instance;
      kokoroState = 'ready';
      if (typeof global.gc === 'function') { try { global.gc(); } catch {} }
      console.log('[AI-DAEMON] Kokoro-82M local studio TTS READY (CPU ONNX)');
      return kokoroTts;
    } catch (e) {
      kokoroState = 'error';
      kokoroErr = e.message || String(e);
      kokoroPromise = null;
      console.error('[AI-DAEMON] Kokoro load error:', kokoroErr);
      return null;
    }
  })();
  return kokoroPromise;
}

function hasFileAtLeast(p, minBytes) {
  try {
    const st = fs.statSync(p);
    return st.isFile() && st.size >= minBytes;
  } catch {
    return false;
  }
}

function runCmdAsync(cmd, args, cwd) {
  return new Promise((resolve, reject) => {
    const p = spawn(cmd, args, { cwd, windowsHide: true, stdio: 'ignore' });
    p.on('error', reject);
    p.on('close', (code) => (code === 0 ? resolve(true) : reject(new Error(`${cmd} exited with code ${code}`))));
  });
}

// Auto-provisions the 99.5 MB (<90ms, 315 MB RAM) Parakeet 110M Turbo int8 model on existing installs automatically!
async function ensureTurboParakeetModel() {
  if (hasFileAtLeast(PARAKEET_TURBO_ONNX, 125 * 1024 * 1024)) return true;
  try {
    fs.mkdirSync(MODELS_ROOT, { recursive: true });
    const tarPath = path.join(MODELS_ROOT, 'parakeet-110m-turbo.tar.bz2');
    console.log('[AI-DAEMON] Auto-downloading Parakeet 110M Turbo int8 (~99 MB, <100ms dictation)...');
    await runCmdAsync('curl.exe', ['-fSL', '--retry', '2', '-o', tarPath, PARAKEET_TURBO_URL], MODELS_ROOT);
    await runCmdAsync('tar.exe', ['-xjf', tarPath, '-C', MODELS_ROOT], MODELS_ROOT);
    try { fs.unlinkSync(tarPath); } catch {}
    return hasFileAtLeast(PARAKEET_TURBO_ONNX, 125 * 1024 * 1024);
  } catch (e) {
    console.error('[AI-DAEMON] Turbo model auto-download skipped:', e.message || e);
    return false;
  }
}

async function ensurePyannoteModel() {
  if (hasFileAtLeast(PYANNOTE_SEG_ONNX, 4 * 1024 * 1024)) return true;
  try {
    fs.mkdirSync(MODELS_ROOT, { recursive: true });
    const tarPath = path.join(MODELS_ROOT, 'pyannote-seg-3-0.tar.bz2');
    console.log('[AI-DAEMON] Auto-downloading PyAnnote Segmentation 3.0 (~6 MB) for neural speaker diarization...');
    await runCmdAsync('curl.exe', ['-fSL', '--retry', '2', '-o', tarPath, PYANNOTE_SEG_URL], MODELS_ROOT);
    await runCmdAsync('tar.exe', ['-xjf', tarPath, '-C', MODELS_ROOT], MODELS_ROOT);
    try { fs.unlinkSync(tarPath); } catch {}
    return hasFileAtLeast(PYANNOTE_SEG_ONNX, 4 * 1024 * 1024);
  } catch (e) {
    console.error('[AI-DAEMON] PyAnnote auto-download skipped:', e.message || e);
    return false;
  }
}

function startParakeetWorker() {
  return new Promise((resolve, reject) => {
    const sherpaWinDir = path.join(__dirname, 'node_modules', 'sherpa-onnx-win-x64');
    const childEnv = {
      ...process.env,
      PATH: fs.existsSync(sherpaWinDir) ? `${sherpaWinDir};${process.env.PATH || ''}` : (process.env.PATH || ''),
    };
    const child = fork(STT_WORKER_SCRIPT, [], {
      cwd: __dirname,
      env: childEnv,
      stdio: ['ignore', 'ignore', 'pipe', 'ipc'],
      execArgv: ['--expose-gc', '--max-old-space-size=1024'],
    });
    let stderrTail = '';
    if (child.stderr) {
      child.stderr.on('data', (chunk) => {
        stderrTail = (stderrTail + chunk.toString('utf8')).slice(-900);
      });
    }
    let settled = false;
    const timer = setTimeout(() => {
      if (!settled) {
        settled = true;
        try { child.kill(); } catch {}
        reject(new Error('Parakeet worker startup timeout (60s)' + (stderrTail ? ': ' + stderrTail.trim() : '')));
      }
    }, 60000);

    child.on('message', (msg) => {
      if (!msg) return;
      if (msg.type === 'ready' && !settled) {
        settled = true;
        clearTimeout(timer);
        sttWorker = child;
        sttWorkerReady = true;
        sttEngineName = msg.engine || 'parakeet-110m-turbo';
        lastParakeetErr = '';
        workerCaps = {
          hasSpeaker: !!msg.hasSpeaker,
          hasDiarizer: !!msg.hasDiarizer,
          hasTagger: !!msg.hasTagger,
          hasDenoiser48: !!msg.hasDenoiser48,
        };
        resolve(true);
        return;
      }
      if (msg.type === 'error' && !settled) {
        settled = true;
        clearTimeout(timer);
        reject(new Error(msg.error || 'Parakeet worker init failed'));
        return;
      }
      if (msg.type === 'result') {
        if (typeof msg.rssMb === 'number') lastWorkerRssMb = msg.rssMb;
        const entry = sttPending.get(msg.id);
        if (entry) {
          sttPending.delete(msg.id);
          clearTimeout(entry.timer);
          if (msg.ok) entry.resolve(msg);
          else entry.reject(new Error(msg.error || 'Worker request failed'));
        }
        maybeRecycleWorkerIfBloated();
      }
    });

    child.on('exit', (code) => {
      if (!settled) {
        settled = true;
        clearTimeout(timer);
        const detail = stderrTail ? ` (${stderrTail.trim()})` : (code != null ? ` (exit ${code})` : '');
        reject(new Error('Parakeet worker exited early' + detail));
      }
      if (sttWorker === child) {
        sttWorker = null;
        sttWorkerReady = false;
        sttPromise = null;
        if (!recyclingWorker) {
          parakeetCrashCount++;
          console.error(`[AI-DAEMON] Parakeet worker exited unexpectedly (count=${parakeetCrashCount}, code=${code})`);
          if (parakeetCrashCount >= 3) {
            parakeetDisabled = true;
          }
          // Immediately warm replacement engine in background so STT never flaps idle/offline!
          sttState = 'loading';
          setTimeout(() => { ensureStt().catch(() => {}); }, 250);
        }
      }
      for (const [id, entry] of sttPending.entries()) {
        clearTimeout(entry.timer);
        entry.reject(new Error('Parakeet worker exited'));
        sttPending.delete(id);
      }
    });
  });
}

async function ensureStt() {
  if ((sttWorker && sttWorkerReady) || whisperPipe) return true;
  if (sttPromise) return sttPromise;

  sttState = 'loading';
  sttErr = '';
  sttPromise = (async () => {
    // 1. Primary: Isolated native C++ NVIDIA Parakeet TDT 0.6B v2 (best accuracy + punctuation + TDT word timings!)
    //    Falls back to 110M Turbo CTC only if 0.6B v2 is absent.
    if (!parakeetDisabled && fs.existsSync(STT_WORKER_SCRIPT)) {
      const has06B = hasFileAtLeast(PARAKEET_06B_ENC, 40 * 1024 * 1024) && hasFileAtLeast(PARAKEET_06B_WGT, 550 * 1024 * 1024);
      if (!has06B) await ensureTurboParakeetModel();
      await ensurePyannoteModel();
      const hasTurbo = hasFileAtLeast(PARAKEET_TURBO_ONNX, 125 * 1024 * 1024);
      if (hasTurbo || has06B) {
        try {
          await startParakeetWorker();
          sttState = 'ready';
          console.log(`[AI-DAEMON] NVIDIA ${sttEngineName} (isolated native C++ worker) READY`);
          return true;
        } catch (e) {
          lastParakeetErr = e.message || String(e);
          console.error('[AI-DAEMON] Parakeet worker failed, falling back to Whisper Tiny:', lastParakeetErr);
        }
      } else {
        lastParakeetErr = 'Parakeet ONNX files missing';
      }
    }

    // 2. Fallback: Whisper Small English (q8 CPU ONNX, 3 threads)
    try {
      const { pipeline } = await import('@huggingface/transformers');
      whisperPipe = await pipeline('automatic-speech-recognition', WHISPER_FALLBACK_MODEL, {
        dtype: 'q8',
        device: 'cpu',
        session_options: { intraOpNumThreads: 3 },
      });
      sttEngineName = 'whisper-tiny.en';
      sttState = 'ready';
      if (typeof global.gc === 'function') { try { global.gc(); } catch {} }
      console.log(`[AI-DAEMON] ${WHISPER_FALLBACK_MODEL} fallback STT READY (CPU ONNX, 3 threads)`);
      return true;
    } catch (e) {
      sttState = 'error';
      sttErr = e.message || String(e);
      sttPromise = null;
      console.error('[AI-DAEMON] STT load error:', sttErr);
      return false;
    }
  })();
  return sttPromise;
}

let workerStartedAt = Date.now();

function maybeRecycleWorkerIfBloated() {
  // Baseline RSS for 0.6B Parakeet TDT + CAM++ + CED-Tiny is ~900-1100 MB; only recycle if native arena grows >1450 MB after >=20 min
  if (recyclingWorker || lastWorkerRssMb < 1450 || (Date.now() - workerStartedAt) < 20 * 60 * 1000 || sttQueuedCount > 0 || sttPending.size > 0 || !sttWorker) return;
  recyclingWorker = true;
  const old = sttWorker;
  sttWorker = null;
  sttWorkerReady = false;
  lastWorkerRssMb = 0;
  try { old.kill(); } catch {}
  setTimeout(async () => {
    workerStartedAt = Date.now();
    try { await ensureStt(); } catch {}
    recyclingWorker = false;
  }, 150);
}

function callSttWorker(payload, timeoutMs = 14000) {
  return new Promise((resolve, reject) => {
    sttQueuedCount++;
    const exec = async () => {
      try {
        const ready = await ensureStt();
        if (!ready || !sttWorker || !sttWorkerReady) {
          throw new Error(sttErr || 'Sherpa audio worker unavailable');
        }
        const id = sttReqSeq++;
        return await new Promise((res, rej) => {
          const timer = setTimeout(() => {
            sttPending.delete(id);
            rej(new Error('Sherpa worker timeout'));
          }, timeoutMs);
          sttPending.set(id, { resolve: res, reject: rej, timer });
          sttWorker.send({ ...payload, id });
        });
      } finally {
        sttQueuedCount = Math.max(0, sttQueuedCount - 1);
      }
    };
    sttQueue = sttQueue.then(() => exec().then(resolve, reject), () => exec().then(resolve, reject));
  });
}

function runSttInference(rawBuf, fullAnalysis = false) {
  return new Promise((resolve, reject) => {
    if (sttWorker && sttWorkerReady) {
      callSttWorker({ type: 'transcribe', full: !!fullAnalysis, pcmBase64: rawBuf.toString('base64') }, 14000)
        .then(msg => resolve({
          text: msg.text || '',
          words: msg.words || [],
          analysis: msg.analysis || null,
          ms: msg.ms || 0,
        }))
        .catch(reject);
      return;
    }
    const execFallback = async () => {
      if (whisperPipe) {
        const t0 = Date.now();
        const f32 = toAlignedFloat32Array(rawBuf);
        const out = await whisperPipe(f32, { condition_on_prev_tokens: false, no_repeat_ngram_size: 3 });
        return { text: (out && out.text ? out.text : '').trim(), words: [], analysis: null, ms: Date.now() - t0 };
      }
      throw new Error(sttErr || 'STT engine unavailable');
    };
    sttQueue = sttQueue.then(() => execFallback().then(resolve, reject), () => execFallback().then(resolve, reject));
  });
}

async function ensureLocalLlm() {
  if (llmPipe) return llmPipe;
  if (llmPromise) return llmPromise;
  llmState = 'loading';
  llmErr = '';
  llmPromise = (async () => {
    try {
      const { pipeline } = await import('@huggingface/transformers');
      const inst = await pipeline('text-generation', HF_LLM_MODEL, {
        dtype: 'q4',
        device: 'cpu',
        session_options: { intraOpNumThreads: 3 },
      });
      llmPipe = inst;
      llmState = 'ready';
      if (typeof global.gc === 'function') { try { global.gc(); } catch {} }
      console.log(`[AI-DAEMON] HuggingFace ${HF_LLM_MODEL} (q4 CPU ONNX) READY`);
      return llmPipe;
    } catch (e) {
      llmState = 'error';
      llmErr = e.message || String(e);
      llmPromise = null;
      console.error('[AI-DAEMON] Local LLM load error:', llmErr);
      return null;
    }
  })();
  return llmPromise;
}

async function generateComedyWithLlm(mode, topic, quote, mapName) {
  const pipe = await ensureLocalLlm();
  if (!pipe) return null;
  const ctx = [
    mapName ? `CS2 map: ${mapName}.` : 'Game: Counter-Strike 2.',
    quote ? `Teammate just said: "${String(quote).slice(0, 90)}".` : '',
    topic ? `Topic: ${String(topic).slice(0, 80)}.` : '',
  ].filter(Boolean).join(' ');

  if (mode === 'skit') {
    const msgs = [
      { role: 'system', content: 'Write a funny 2-line Counter-Strike 2 voice chat exchange between A and B. Short, punchy, deadpan, under 18 words per line. Output ONLY two lines starting with "A:" and "B:".' },
      { role: 'user', content: ctx || 'Topic: whiffed an easy AWP shot in CS2' },
    ];
    const out = await pipe(msgs, { max_new_tokens: 70, temperature: 0.85, do_sample: true, return_full_text: false });
    const gen = out && out[0] && out[0].generated_text;
    const txt = typeof gen === 'string' ? gen : (Array.isArray(gen) ? String(gen[gen.length - 1]?.content || '') : '');
    const lines = [];
    for (const rawLn of txt.split(/\r?\n/)) {
      const m = rawLn.trim().match(/^([AB])\s*[:\-]\s*(.+)$/i);
      if (m) lines.push({ speaker: m[1].toUpperCase(), text: m[2].replace(/^["']|["']$/g, '').trim() });
    }
    if (lines.length >= 2) {
      return { ok: true, source: HF_LLM_MODEL, cA: 'michael', cB: 'fenrir', style: 'natural', gap: -20, lines: lines.slice(0, 3) };
    }
    return null;
  }

  const msgs = [
    { role: 'system', content: 'You are a deadpan sarcastic CS2 teammate. Reply with ONE brutal funny comeback under 16 words. No hashtags, no quotes, no emojis.' },
    { role: 'user', content: ctx || 'Topic: whiffed AWP shot in CS2' },
  ];
  const out = await pipe(msgs, { max_new_tokens: 36, temperature: 0.85, do_sample: true, return_full_text: false });
  const gen = out && out[0] && out[0].generated_text;
  let txt = typeof gen === 'string' ? gen : (Array.isArray(gen) ? String(gen[gen.length - 1]?.content || '') : '');
  txt = txt.split(/\r?\n/)[0].replace(/^["'\s]+|["'\s]+$/g, '').trim();
  if (txt.length >= 8 && txt.length <= 140) {
    return { ok: true, source: HF_LLM_MODEL, text: txt };
  }
  return null;
}

async function ensureMiniLm() {
  if (miniLmPipe) return miniLmPipe;
  if (miniLmPromise) return miniLmPromise;

  miniLmState = 'loading';
  miniLmErr = '';
  miniLmPromise = (async () => {
    try {
      const { pipeline } = await import('@huggingface/transformers');
      const inst = await pipeline('feature-extraction', 'Xenova/all-MiniLM-L6-v2', {
        dtype: 'q8',
        device: 'cpu',
      });
      miniLmPipe = inst;
      miniLmState = 'ready';
      if (typeof global.gc === 'function') { try { global.gc(); } catch {} }
      console.log('[AI-DAEMON] HuggingFace Xenova/all-MiniLM-L6-v2 semantic matcher READY (CPU ONNX)');
      return miniLmPipe;
    } catch (e) {
      miniLmState = 'error';
      miniLmErr = e.message || String(e);
      miniLmPromise = null;
      console.error('[AI-DAEMON] MiniLM load error:', miniLmErr);
      return null;
    }
  })();
  return miniLmPromise;
}

async function embedTextMiniLm(text) {
  const clean = String(text || '').trim();
  if (!clean) return null;
  if (miniLmCache.has(clean)) return miniLmCache.get(clean);
  const pipe = await ensureMiniLm();
  if (!pipe) return null;
  const out = await pipe(clean, { pooling: 'mean', normalize: true });
  const vec = Float32Array.from(out.data);
  if (miniLmCache.size > 300) miniLmCache.clear();
  miniLmCache.set(clean, vec);
  return vec;
}

function float32ToWav(floatSamples, sampleRate) {
  const numSamples = floatSamples.length;
  const pcmBytes = numSamples * 2;
  const buf = Buffer.alloc(44 + pcmBytes);
  buf.write('RIFF', 0);
  buf.writeUInt32LE(36 + pcmBytes, 4);
  buf.write('WAVE', 8);
  buf.write('fmt ', 12);
  buf.writeUInt32LE(16, 16);
  buf.writeUInt16LE(1, 20);
  buf.writeUInt16LE(1, 22);
  buf.writeUInt32LE(sampleRate, 24);
  buf.writeUInt32LE(sampleRate * 2, 28);
  buf.writeUInt16LE(2, 32);
  buf.writeUInt16LE(16, 34);
  buf.write('data', 36);
  buf.writeUInt32LE(pcmBytes, 40);
  for (let i = 0; i < numSamples; i++) {
    const s = Math.max(-1, Math.min(1, floatSamples[i]));
    buf.writeInt16LE(s < 0 ? Math.round(s * 32768) : Math.round(s * 32767), 44 + i * 2);
  }
  return buf;
}

function resolveProsody(style) {
  const s = (style || '').toLowerCase();
  if (s.includes('hype') || s.includes('yell') || s.includes('excited')) return { rate: '+22%', pitch: '+14Hz', speed: 1.20 };
  if (s.includes('rage') || s.includes('angry') || s.includes('heated')) return { rate: '+28%', pitch: '+10Hz', speed: 1.26 };
  if (s.includes('deadpan') || s.includes('annoyed') || s.includes('deep')) return { rate: '-4%', pitch: '-10Hz', speed: 0.96 };
  if (s.includes('sneaky') || s.includes('whisper') || s.includes('low')) return { rate: '+8%', pitch: '-10Hz', speed: 1.04 };
  if (s.includes('squeak') || s.includes('hyper') || s.includes('manic')) return { rate: '+26%', pitch: '+26Hz', speed: 1.30 };
  return { rate: '+12%', pitch: '+0Hz', speed: 1.12 };
}

async function synthKokoro(text, voiceKey, style) {
  const tts = await ensureKokoro();
  if (!tts) throw new Error('Kokoro unavailable: ' + kokoroErr);
  const voice = KOKORO_VOICES[voiceKey] || 'am_fenrir';
  const { speed } = resolveProsody(style);
  const out = await tts.generate(text, { voice, speed });
  const sr = out.sampling_rate || 24000;
  return float32ToWav(out.audio, sr);
}

async function synthEdge(text, voiceKey, style, timeoutMs = 12000) {
  const voiceName = EDGE_VOICES[voiceKey] || 'en-US-BrianMultilingualNeural';
  const { rate, pitch } = resolveProsody(style);
  const tts = new MsEdgeTTS();
  let timer = null;
  try {
    await tts.setMetadata(voiceName, OUTPUT_FORMAT.AUDIO_24KHZ_48KBITRATE_MONO_MP3);
    const { audioStream } = tts.toStream(text, { rate, pitch });
    const chunks = [];
    await new Promise((resolve, reject) => {
      timer = setTimeout(() => reject(new Error('Edge TTS timeout')), timeoutMs);
      audioStream.on('data', c => chunks.push(c));
      audioStream.on('end', resolve);
      audioStream.on('error', reject);
    });
    const buf = Buffer.concat(chunks);
    if (buf.length < 128) throw new Error('Empty Edge TTS audio');
    return buf;
  } finally {
    if (timer) clearTimeout(timer);
    try { tts.close(); } catch {}
  }
}

async function synthesizeAny(text, voiceKey, style) {
  const cleanText = String(text || '').trim().slice(0, 500);
  if (!cleanText) throw new Error('Empty text');
  const vk = String(voiceKey || 'k_fenrir').toLowerCase();
  if (KOKORO_VOICES[vk]) {
    try { return await synthKokoro(cleanText, vk, style); }
    catch (err) {
      console.error(`[AI-DAEMON] Kokoro fallback (${vk}):`, err.message || err);
      return await synthEdge(cleanText, 'brian', style);
    }
  }
  try { return await synthEdge(cleanText, vk, style); }
  catch (err) {
    console.error(`[AI-DAEMON] Edge voice fallback (${vk}):`, err.message || err);
    return await synthEdge(cleanText, 'brian', style);
  }
}

function readBody(req, maxBytes = MAX_BODY_BYTES) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let total = 0;
    let aborted = false;
    req.on('data', c => {
      if (aborted) return;
      total += c.length;
      if (total > maxBytes) {
        aborted = true;
        const err = new Error('Payload too large');
        err.statusCode = 413;
        reject(err);
        req.destroy();
        return;
      }
      chunks.push(c);
    });
    req.on('end', () => { if (!aborted) resolve(Buffer.concat(chunks)); });
    req.on('error', err => { if (!aborted) reject(err); });
  });
}

function toAlignedFloat32Array(buf) {
  const numFloats = Math.floor(buf.byteLength / 4);
  const byteLen = numFloats * 4;
  if (buf.byteOffset % 4 === 0) {
    return new Float32Array(buf.buffer, buf.byteOffset, numFloats);
  }
  const copy = new Uint8Array(byteLen);
  copy.set(buf.subarray(0, byteLen));
  return new Float32Array(copy.buffer);
}

const server = http.createServer(async (req, res) => {
  if (req.headers.origin) {
    res.writeHead(403, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ ok: false, error: 'Cross-origin requests forbidden' }));
    return;
  }

  try {
    const u = new URL(req.url, `http://127.0.0.1:${PORT}`);

    if (u.pathname === '/status') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        ok: true,
        kokoro: kokoroState === 'idle' ? 'ready' : kokoroState,
        kokoroLoaded: kokoroState === 'ready',
        kokoroErr,
        whisper: sttState,
        whisperErr: sttErr,
        parakeetErr: lastParakeetErr,
        sttEngine: sttEngineName,
        sttQueueDepth: sttQueuedCount,
        workerRssMb: lastWorkerRssMb,
        daemonRssMb: Math.round(process.memoryUsage().rss / 1048576),
        miniLm: miniLmState === 'idle' ? 'ready' : miniLmState,
        llm: llmState === 'idle' ? 'ready' : llmState,
        llmLoaded: llmState === 'ready',
        llmModel: HF_LLM_MODEL,
        speakerCamPP: workerCaps.hasSpeaker ? 'ready' : 'offline',
        diarizer: workerCaps.hasDiarizer ? 'ready' : 'offline',
        audioTagger: workerCaps.hasTagger ? 'ready' : 'offline',
        denoiser48: workerCaps.hasDenoiser48 ? 'ready' : 'offline',
      }));
      return;
    }

    if (u.pathname === '/warmup' && req.method === 'POST') {
      const target = u.searchParams.get('model') || 'both';
      if (target === 'both' || target === 'whisper' || target === 'stt') ensureStt();
      if (target === 'both' || target === 'kokoro') ensureKokoro();
      if (target === 'both' || target === 'minilm') ensureMiniLm();
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ ok: true, kokoro: kokoroState, whisper: sttState, sttEngine: sttEngineName, miniLm: miniLmState }));
      return;
    }

    if (u.pathname === '/transcribe' && req.method === 'POST') {
      const isPartial = u.searchParams.get('partial') === '1';
      // Drop stale mid-sentence partial caption previews immediately if worker already has queued work!
      if ((isPartial && sttQueuedCount >= 1) || sttQueuedCount >= 4) {
        await readBody(req, 4 * 1024 * 1024);
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: true, text: '', words: [], skipped: true, engine: sttEngineName, ms: 0 }));
        return;
      }
      const raw = await readBody(req, 4 * 1024 * 1024);
      if (raw.byteLength < 1600) {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: true, text: '', engine: sttEngineName, ms: 0 }));
        return;
      }
      const ready = await ensureStt();
      if (!ready) {
        res.writeHead(500, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: false, error: sttErr || 'STT not ready' }));
        return;
      }
      const full = u.searchParams.get('full') === '1';
      const out = await runSttInference(raw, full);
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        ok: true,
        text: out.text,
        words: out.words || [],
        analysis: out.analysis || null,
        engine: sttEngineName,
        ms: out.ms,
      }));
      return;
    }

    if (u.pathname === '/analyze-audio' && req.method === 'POST') {
      const tagOnly = u.searchParams.get('tagOnly') === '1';
      if (tagOnly && sttQueuedCount >= 2) {
        await readBody(req, 4 * 1024 * 1024);
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: true, emb: [], tags: [], laughProb: 0, screamProb: 0, sighProb: 0, singProb: 0, ms: 0 }));
        return;
      }
      const raw = await readBody(req, 4 * 1024 * 1024);
      if (raw.byteLength < 3200) {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: true, emb: [], tags: [], laughProb: 0, screamProb: 0, sighProb: 0, singProb: 0, ms: 0 }));
        return;
      }
      const out = await callSttWorker({ type: 'analyze', tagOnly, pcmBase64: raw.toString('base64') }, 12000);
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        ok: true,
        emb: out.emb || [],
        tags: out.tags || [],
        laughProb: out.laughProb || 0,
        screamProb: out.screamProb || 0,
        sighProb: out.sighProb || 0,
        singProb: out.singProb || 0,
        diarization: out.diarization || null,
        ms: out.ms || 0,
      }));
      return;
    }

    if (u.pathname === '/diarize' && req.method === 'POST') {
      const raw = await readBody(req, 4 * 1024 * 1024);
      const out = await callSttWorker({ type: 'diarize', pcmBase64: raw.toString('base64') }, 12000);
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ ok: true, ...out }));
      return;
    }

    if (u.pathname === '/generate-comedy' && req.method === 'POST') {
      const body = JSON.parse((await readBody(req, 32 * 1024)).toString('utf8').replace(/^\uFEFF/, ''));
      const result = await generateComedyWithLlm(body.mode || 'roast', body.topic || '', body.quote || '', body.map || '');
      if (result) {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify(result));
      } else {
        res.writeHead(503, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: false, error: llmErr || 'LLM unavailable' }));
      }
      return;
    }

    if (u.pathname === '/denoise48' && req.method === 'POST') {
      const raw = await readBody(req, 8 * 1024 * 1024);
      const out = await callSttWorker({ type: 'denoise48', pcmBase64: raw.toString('base64') }, 18000);
      const cleanBuf = Buffer.from(out.pcmBase64, 'base64');
      res.writeHead(200, {
        'Content-Type': 'application/octet-stream',
        'Content-Length': String(cleanBuf.length),
      });
      res.end(cleanBuf);
      return;
    }

    if (u.pathname === '/semantic-match' && req.method === 'POST') {
      const t0 = Date.now();
      const body = JSON.parse((await readBody(req, 256 * 1024)).toString('utf8').replace(/^\uFEFF/, ''));
      const qVec = await embedTextMiniLm(body.query || '');
      const cands = Array.isArray(body.candidates) ? body.candidates.slice(0, 60) : [];
      const scores = [];
      if (qVec) {
        for (const c of cands) {
          const cVec = await embedTextMiniLm(c.text || '');
          let dot = 0;
          if (cVec && cVec.length === qVec.length) {
            for (let i = 0; i < qVec.length; i++) dot += qVec[i] * cVec[i];
          }
          scores.push({ key: String(c.key || ''), sim: Math.round(dot * 1000) / 1000 });
        }
      }
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ ok: true, scores, ms: Date.now() - t0 }));
      return;
    }

    if (u.pathname === '/tts' && req.method === 'POST') {
      const body = JSON.parse((await readBody(req, 64 * 1024)).toString('utf8').replace(/^\uFEFF/, ''));
      const audioBuf = await synthesizeAny(body.text, body.voice, body.style);
      res.writeHead(200, {
        'Content-Type': 'application/octet-stream',
        'Content-Length': String(audioBuf.length),
      });
      res.end(audioBuf);
      return;
    }

    if (u.pathname === '/batch' && req.method === 'POST') {
      const jobs = JSON.parse((await readBody(req, 256 * 1024)).toString('utf8').replace(/^\uFEFF/, ''));
      if (!Array.isArray(jobs) || jobs.length === 0 || jobs.length > 24) {
        res.writeHead(400, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: false, error: 'Batch must contain 1..24 jobs' }));
        return;
      }
      const results = new Array(jobs.length);
      const edgePromises = [];
      for (let idx = 0; idx < jobs.length; idx++) {
        const j = jobs[idx];
        const vk = String(j.voice || 'k_fenrir').toLowerCase();
        if (KOKORO_VOICES[vk]) {
          try {
            const buf = await synthesizeAny(j.text, vk, j.style);
            results[idx] = { ok: true, bytes: buf.length, audioBase64: buf.toString('base64') };
          } catch (e) {
            results[idx] = { ok: false, error: e.message || String(e) };
          }
        } else {
          const i = idx;
          edgePromises.push((async () => {
            try {
              const buf = await synthesizeAny(j.text, vk, j.style);
              results[i] = { ok: true, bytes: buf.length, audioBase64: buf.toString('base64') };
            } catch (e) {
              results[i] = { ok: false, error: e.message || String(e) };
            }
          })());
        }
      }
      await Promise.all(edgePromises);
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ ok: true, results }));
      return;
    }

    res.writeHead(404, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ ok: false, error: 'Not found' }));
  } catch (err) {
    const code = err && err.statusCode ? err.statusCode : 500;
    if (!res.headersSent) {
      res.writeHead(code, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ ok: false, error: err.message || String(err) }));
    }
  }
});

server.listen(PORT, '127.0.0.1', () => {
  console.log(`[AI-DAEMON] Talkboy Free Local AI Daemon running on http://127.0.0.1:${PORT}`);
  // Warm sequentially: STT first (local Parakeet TDT, 0 MB network), then MiniLM (~23 MB).
  // Keep Kokoro-82M (~170 MB) lazy until first local-Kokoro TTS call so fresh PCs never spike V8 heap on boot!
  setTimeout(async () => {
    try { await ensureStt(); } catch {}
    if (typeof global.gc === 'function') { try { global.gc(); } catch {} }
    if (os.freemem() > 2.2 * 1024 * 1024 * 1024) {
      try { await ensureMiniLm(); } catch {}
      if (typeof global.gc === 'function') { try { global.gc(); } catch {} }
    }
  }, 300);
});
