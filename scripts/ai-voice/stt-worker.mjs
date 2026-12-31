import fs from 'fs';
import path from 'path';
import os from 'os';
import { fileURLToPath } from 'url';
import { createRequire } from 'module';

const require = createRequire(import.meta.url);
const __dirname = path.dirname(fileURLToPath(import.meta.url));
const MODELS_DIR = path.join(__dirname, 'models');
const PARAKEET_DIR = path.join(MODELS_DIR, 'sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8');
const SPK_MODEL = path.join(MODELS_DIR, 'wespeaker_en_voxceleb_CAM++_LM.onnx');
const CED_DIR = path.join(MODELS_DIR, 'sherpa-onnx-ced-tiny-audio-tagging-2024-04-19');
const DPDF48_MODEL = path.join(MODELS_DIR, 'dpdfnet2_48khz_hr.onnx');

// Always yield CPU priority to foreground games (cs2.exe, Deadlock, Halo, etc.) so 0% FPS drop ever occurs!
try {
  os.setPriority(process.pid, os.constants.priority.PRIORITY_BELOW_NORMAL);
} catch {}

let sherpa = null;
let recognizer = null;
let speakerExtractor = null;
let audioTagger = null;
let denoiser48 = null;
let inferCount = 0;

function maybeRunGc() {
  inferCount++;
  if (typeof global.gc === 'function' && inferCount % 120 === 0) {
    // Defer GC to next tick AFTER native N-API OfflineStream handles have exited lexical scope!
    setImmediate(() => {
      try { global.gc(); } catch {}
    });
  }
}

function initModels() {
  const encPath = path.join(PARAKEET_DIR, 'encoder.int8.onnx');
  const decPath = path.join(PARAKEET_DIR, 'decoder.int8.onnx');
  const joiPath = path.join(PARAKEET_DIR, 'joiner.int8.onnx');
  const tokPath = path.join(PARAKEET_DIR, 'tokens.txt');

  if (!fs.existsSync(encPath) || !fs.existsSync(decPath) || !fs.existsSync(joiPath) || !fs.existsSync(tokPath)) {
    throw new Error('Parakeet TDT v2 model files not found in ' + PARAKEET_DIR);
  }

  sherpa = require('sherpa-onnx-node');
  // Cap to 2 background threads so 6-core gaming CPUs keep 4+ full cores completely uncontested for CS2!
  recognizer = new sherpa.OfflineRecognizer({
    featConfig: { sampleRate: 16000, featureDim: 80 },
    modelConfig: {
      transducer: {
        encoder: encPath,
        decoder: decPath,
        joiner: joiPath,
      },
      tokens: tokPath,
      numThreads: 2,
      provider: 'cpu',
      debug: 0,
      modelType: 'nemo_transducer',
    },
  });

  if (fs.existsSync(SPK_MODEL)) {
    try {
      speakerExtractor = new sherpa.SpeakerEmbeddingExtractor({
        model: SPK_MODEL,
        numThreads: 1,
        debug: 0,
        provider: 'cpu',
      });
    } catch {}
  }

  const cedPath = path.join(CED_DIR, 'model.int8.onnx');
  const cedLabels = path.join(CED_DIR, 'class_labels_indices.csv');
  if (fs.existsSync(cedPath) && fs.existsSync(cedLabels)) {
    try {
      audioTagger = new sherpa.AudioTagging({
        model: { ced: cedPath, numThreads: 1, debug: 0, provider: 'cpu' },
        labels: cedLabels,
        topK: 8,
      });
    } catch {}
  }
}

function ensureDenoiser48() {
  if (denoiser48) return denoiser48;
  if (!sherpa || !fs.existsSync(DPDF48_MODEL)) return null;
  try {
    denoiser48 = new sherpa.OfflineSpeechDenoiser({
      model: { dpdfnet: { model: DPDF48_MODEL }, numThreads: 2, debug: 0, provider: 'cpu' },
    });
  } catch {}
  return denoiser48;
}

function decodeAlignedFloat32(base64Str) {
  const raw = Buffer.from(base64Str, 'base64');
  const numFloats = Math.floor(raw.byteLength / 4);
  const byteLen = numFloats * 4;
  let arr;
  if (raw.byteOffset % 4 === 0) {
    arr = new Float32Array(raw.buffer, raw.byteOffset, numFloats);
  } else {
    const copy = new Uint8Array(byteLen);
    copy.set(raw.subarray(0, byteLen));
    arr = new Float32Array(copy.buffer);
  }
  for (let i = 0; i < arr.length; i++) {
    const v = arr[i];
    if (v !== v || v === Infinity || v === -Infinity) arr[i] = 0;
  }
  return arr;
}

// Assemble SentencePiece subword tokens + Parakeet TDT timestamps/durations into clean word spans
function extractWords(res, audioDurSec) {
  const tokens = Array.isArray(res && res.tokens) ? res.tokens : [];
  const times = Array.isArray(res && res.timestamps) ? res.timestamps : [];
  const durs = Array.isArray(res && res.durations) ? res.durations : [];
  if (!tokens.length || tokens.length !== times.length) return [];

  const words = [];
  let cur = null;

  const flush = () => {
    if (!cur) return;
    const cleaned = cur.text.trim().replace(/^[,.;:!?]+|[,.;:!?]+$/g, '');
    if (cleaned.length > 0 && cur.end > cur.start) {
      words.push({
        word: cleaned,
        start: Math.round(cur.start * 1000) / 1000,
        end: Math.round(Math.min(audioDurSec, cur.end) * 1000) / 1000,
      });
    }
    cur = null;
  };

  for (let i = 0; i < tokens.length; i++) {
    const rawTok = String(tokens[i] || '');
    const t = Number(times[i]) || 0;
    const d = Math.max(0.06, Number(durs[i]) || 0.08);
    const startsNew = rawTok.startsWith(' ') || rawTok.startsWith('\u2581');
    const piece = rawTok.replace(/^[\s\u2581]+/, '');
    const isPunctOnly = /^[,.;:!?]+$/.test(piece);

    if (startsNew) {
      flush();
      if (!piece) continue;
    }
    if (!piece || isPunctOnly) continue;

    if (!cur) {
      cur = { text: piece, start: t, end: t + d };
    } else {
      cur.text += piece;
      cur.end = Math.max(cur.end, t + d);
    }
  }
  flush();

  for (let i = 0; i < words.length; i++) {
    const nextStart = (i + 1 < words.length) ? words[i + 1].start : audioDurSec;
    const maxEnd = Math.min(nextStart, words[i].end + 0.06);
    if (maxEnd > words[i].end) words[i].end = Math.round(maxEnd * 1000) / 1000;
  }
  return words;
}

function analyzeSpeakerAndEvents(samples16k, skipSpeaker = false) {
  const t0 = Date.now();
  let embArr = [];
  let tagsOut = [];
  let laughProb = 0, screamProb = 0, sighProb = 0, singProb = 0;

  // 1. CED-Tiny 527-class neural acoustic event tagging (~8ms, 1 thread)
  if (audioTagger && samples16k.length >= 3200) {
    try {
      const capTag = samples16k.length > 16000 * 5 ? samples16k.subarray(0, 16000 * 5) : samples16k;
      const ts = audioTagger.createStream();
      ts.acceptWaveform({ sampleRate: 16000, samples: capTag });
      const rawTags = audioTagger.compute(ts, 8) || [];
      for (const ev of rawTags) {
        const nm = String(ev.name || '');
        const low = nm.toLowerCase();
        const p = Number(ev.prob) || 0;
        if (p >= 0.04) tagsOut.push({ name: nm, prob: Math.round(p * 1000) / 1000 });
        if (low.includes('laugh') || low.includes('giggle') || low.includes('snicker') || low.includes('chuckle') || low.includes('cackle')) {
          laughProb = Math.max(laughProb, p);
        }
        if (low.includes('scream') || low.includes('shout') || low.includes('yell') || low.includes('bellow') || low.includes('roar') || low.includes('groan')) {
          screamProb = Math.max(screamProb, p);
        }
        if (low.includes('sigh') || low.includes('gasp') || low.includes('pant') || low.includes('yawn') || low.includes('cough') || low.includes('throat') || low.includes('snort')) {
          sighProb = Math.max(sighProb, p);
        }
        if (low.includes('sing') || low.includes('chant') || low.includes('hum') || low.includes('beatbox')) {
          singProb = Math.max(singProb, p);
        }
      }
    } catch {}
  }

  // 2. Active voiced-frame RMS gating -> WeSpeaker CAM++ LM 512-D voiceprint (zero boxed JS arrays, zero GC churn!)
  if (!skipSpeaker && speakerExtractor && samples16k.length >= 6400) {
    try {
      const maxLen = Math.min(samples16k.length, 16000 * 5);
      const slice = samples16k.length > maxLen ? samples16k.subarray(0, maxLen) : samples16k;
      const voicedBuf = new Float32Array(slice.length);
      let vWrite = 0;
      for (let i = 0; i + 400 <= slice.length; i += 400) {
        let sq = 0;
        for (let k = 0; k < 400; k++) sq += slice[i + k] * slice[i + k];
        if (Math.sqrt(sq / 400) > 0.015) {
          voicedBuf.set(slice.subarray(i, i + 400), vWrite);
          vWrite += 400;
        }
      }
      const vSamples = vWrite >= 4800 ? voicedBuf.subarray(0, vWrite) : slice;
      const ss = speakerExtractor.createStream();
      ss.acceptWaveform({ sampleRate: 16000, samples: vSamples });
      ss.inputFinished();
      if (speakerExtractor.isReady(ss)) {
        const rawEmb = speakerExtractor.compute(ss);
        let magSq = 0;
        for (let i = 0; i < rawEmb.length; i++) magSq += rawEmb[i] * rawEmb[i];
        const mag = Math.sqrt(magSq) || 1;
        embArr = new Array(rawEmb.length);
        for (let i = 0; i < rawEmb.length; i++) embArr[i] = Math.round((rawEmb[i] / mag) * 10000) / 10000;
      }
    } catch {}
  }

  return {
    emb: embArr,
    tags: tagsOut,
    laughProb: Math.round(laughProb * 1000) / 1000,
    screamProb: Math.round(screamProb * 1000) / 1000,
    sighProb: Math.round(sighProb * 1000) / 1000,
    singProb: Math.round(singProb * 1000) / 1000,
    ms: Date.now() - t0,
    rssMb: Math.round(process.memoryUsage().rss / 1048576),
  };
}

try {
  initModels();
  if (process.send) {
    process.send({
      type: 'ready',
      engine: 'parakeet-tdt-0.6b-v2',
      hasSpeaker: !!speakerExtractor,
      hasTagger: !!audioTagger,
      hasDenoiser48: fs.existsSync(DPDF48_MODEL),
    });
  }
} catch (err) {
  if (process.send) process.send({ type: 'error', error: err.message || String(err) });
  process.exit(1);
}

process.on('message', (msg) => {
  if (!msg) return;
  const id = msg.id;

  if (msg.type === 'transcribe') {
    try {
      const samples = decodeAlignedFloat32(msg.pcmBase64);
      const t0 = Date.now();
      const stream = recognizer.createStream();
      stream.acceptWaveform({ sampleRate: 16000, samples });
      recognizer.decode(stream);
      const res = recognizer.getResult(stream);
      const text = (res && res.text ? res.text : '').trim();
      const words = extractWords(res, samples.length / 16000);
      const payload = {
        type: 'result',
        id,
        ok: true,
        text,
        words,
        ms: Date.now() - t0,
        rssMb: Math.round(process.memoryUsage().rss / 1048576),
      };
      if (msg.full) {
        payload.analysis = analyzeSpeakerAndEvents(samples, false);
      }
      maybeRunGc();
      if (process.send) process.send(payload);
    } catch (err) {
      if (process.send) process.send({ type: 'result', id, ok: false, error: err.message || String(err) });
    }
    return;
  }

  if (msg.type === 'analyze') {
    try {
      const samples = decodeAlignedFloat32(msg.pcmBase64);
      const out = analyzeSpeakerAndEvents(samples, !!msg.tagOnly);
      maybeRunGc();
      if (process.send) process.send({ type: 'result', id, ok: true, ...out });
    } catch (err) {
      if (process.send) process.send({ type: 'result', id, ok: false, error: err.message || String(err) });
    }
    return;
  }

  if (msg.type === 'denoise48') {
    try {
      const den = ensureDenoiser48();
      if (!den) throw new Error('DPDFNet2 48kHz denoiser not installed');
      const samples = decodeAlignedFloat32(msg.pcmBase64);
      const t0 = Date.now();
      const clean = den.run({ samples, sampleRate: 48000 });
      const outBytes = Buffer.from(clean.samples.buffer, clean.samples.byteOffset, clean.samples.byteLength);
      maybeRunGc();
      if (process.send) process.send({ type: 'result', id, ok: true, pcmBase64: outBytes.toString('base64'), ms: Date.now() - t0 });
    } catch (err) {
      if (process.send) process.send({ type: 'result', id, ok: false, error: err.message || String(err) });
    }
  }
});
