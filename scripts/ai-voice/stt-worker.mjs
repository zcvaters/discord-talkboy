import fs from 'fs';
import path from 'path';
import os from 'os';
import { fileURLToPath } from 'url';
import { createRequire } from 'module';

const require = createRequire(import.meta.url);
const __dirname = path.dirname(fileURLToPath(import.meta.url));
try { process.chdir(__dirname); } catch {}

// Prepend bundled sherpa-onnx-win-x64 directory so Windows loads ONNX Runtime 1.28.2 instead of System32\onnxruntime.dll (1.17)
const SHERPA_WIN_DIR = path.join(__dirname, 'node_modules', 'sherpa-onnx-win-x64');
if (fs.existsSync(SHERPA_WIN_DIR)) {
  process.env.PATH = `${SHERPA_WIN_DIR};${process.env.PATH || ''}`;
}

// Use relative ASCII paths from __dirname so native C++ std::ifstream works even on Windows usernames with Unicode characters!
const MODELS_DIR = './models';
const PARAKEET_TURBO_DIR = `${MODELS_DIR}/sherpa-onnx-nemo-parakeet_tdt_ctc_110m-en-36000-int8`;
const PARAKEET_06B_DIR = `${MODELS_DIR}/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8`;
const SPK_MODEL = `${MODELS_DIR}/wespeaker_en_voxceleb_CAM++_LM.onnx`;
const PYANNOTE_SEG_MODEL = `${MODELS_DIR}/sherpa-onnx-pyannote-segmentation-3-0/model.onnx`;
const CED_DIR = `${MODELS_DIR}/sherpa-onnx-ced-tiny-audio-tagging-2024-04-19`;
const DPDF48_MODEL = `${MODELS_DIR}/dpdfnet2_48khz_hr.onnx`;
const STT_THREADS = Math.min(4, Math.max(2, Math.floor(((os.cpus() && os.cpus().length) || 6) / 3)));

// NOTE: Keep normal scheduling priority so Windows 11 Intel ThreadDirector does NOT banish ONNX onto 1.8GHz E-cores (7900ms lag)!
let activeEngineName = 'parakeet-110m-turbo';

let sherpa = null;
let recognizer = null;
let speakerExtractor = null;
let speakerDiarizer = null;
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

function hasValidFile(p, minBytes) {
  try {
    const st = fs.statSync(p);
    return st.isFile() && st.size >= minBytes;
  } catch {
    return false;
  }
}

function initModels() {
  const turboModel = `${PARAKEET_TURBO_DIR}/model.int8.onnx`;
  const turboTokens = `${PARAKEET_TURBO_DIR}/tokens.txt`;

  const enc06 = `${PARAKEET_06B_DIR}/encoder.int8.onnx`;
  const wgt06 = `${PARAKEET_06B_DIR}/encoder.int8.weights`;
  const dec06 = `${PARAKEET_06B_DIR}/decoder.int8.onnx`;
  const joi06 = `${PARAKEET_06B_DIR}/joiner.int8.onnx`;
  const tok06 = `${PARAKEET_06B_DIR}/tokens.txt`;

  const forceTurbo = String(process.env.TALKBOY_STT_MODEL || '').toLowerCase() === 'turbo';
  const has06B =
    hasValidFile(enc06, 40 * 1024 * 1024) &&
    hasValidFile(wgt06, 550 * 1024 * 1024) &&
    hasValidFile(dec06, 6 * 1024 * 1024) &&
    hasValidFile(joi06, 1 * 1024 * 1024) &&
    hasValidFile(tok06, 4000);
  const hasTurbo = hasValidFile(turboModel, 125 * 1024 * 1024) && hasValidFile(turboTokens, 4000);

  // Prefer full 600M Parakeet TDT 0.6B v2 (vastly better accuracy, real punctuation & TDT durations!)
  // Fall back to 110M Turbo CTC only if 0.6B v2 is missing or explicitly forced via TALKBOY_STT_MODEL=turbo.
  const use06B = has06B && !forceTurbo;
  const useTurbo = !use06B && hasTurbo;

  if (!useTurbo && !use06B) {
    throw new Error('Parakeet int8 ONNX model files missing or incomplete in ' + path.resolve(MODELS_DIR));
  }

  sherpa = require('sherpa-onnx-node');
  if (useTurbo) {
    activeEngineName = 'parakeet-110m-turbo';
    recognizer = new sherpa.OfflineRecognizer({
      featConfig: { sampleRate: 16000, featureDim: 80 },
      modelConfig: {
        nemoCtc: { model: turboModel },
        tokens: turboTokens,
        numThreads: STT_THREADS,
        provider: 'cpu',
        debug: 0,
      },
    });
  } else {
    activeEngineName = 'parakeet-tdt-0.6b-v2';
    recognizer = new sherpa.OfflineRecognizer({
      featConfig: { sampleRate: 16000, featureDim: 80 },
      modelConfig: {
        transducer: { encoder: enc06, decoder: dec06, joiner: joi06 },
        tokens: tok06,
        numThreads: STT_THREADS,
        provider: 'cpu',
        debug: 0,
        modelType: 'nemo_transducer',
      },
    });
  }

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

  // Neural PyAnnote Segmentation 3.0 + WeSpeaker CAM++ multi-speaker diarizer (~25ms per clip!)
  if (fs.existsSync(PYANNOTE_SEG_MODEL) && fs.existsSync(SPK_MODEL) && typeof sherpa.OfflineSpeakerDiarization === 'function') {
    try {
      speakerDiarizer = new sherpa.OfflineSpeakerDiarization({
        segmentation: {
          pyannote: { model: PYANNOTE_SEG_MODEL },
          numThreads: 2,
          debug: 0,
          provider: 'cpu',
        },
        embedding: {
          model: SPK_MODEL,
          numThreads: 2,
          debug: 0,
          provider: 'cpu',
        },
        clustering: { numClusters: -1, threshold: 0.55 },
        minDurationOn: 0.28,
        minDurationOff: 0.18,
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

function computeEmbeddingForSlice(slice16k) {
  if (!speakerExtractor || !slice16k || slice16k.length < 4800) return [];
  try {
    const maxLen = Math.min(slice16k.length, 16000 * 5);
    const slice = slice16k.length > maxLen ? slice16k.subarray(0, maxLen) : slice16k;
    const voicedBuf = new Float32Array(slice.length);
    let vWrite = 0;
    for (let i = 0; i + 400 <= slice.length; i += 400) {
      let sq = 0;
      for (let k = 0; k < 400; k++) sq += slice[i + k] * slice[i + k];
      if (Math.sqrt(sq / 400) > 0.014) {
        voicedBuf.set(slice.subarray(i, i + 400), vWrite);
        vWrite += 400;
      }
    }
    const vSamples = vWrite >= 4800 ? voicedBuf.subarray(0, vWrite) : slice;
    const ss = speakerExtractor.createStream();
    ss.acceptWaveform({ sampleRate: 16000, samples: vSamples });
    ss.inputFinished();
    if (!speakerExtractor.isReady(ss)) return [];
    const rawEmb = speakerExtractor.compute(ss);
    let magSq = 0;
    for (let i = 0; i < rawEmb.length; i++) magSq += rawEmb[i] * rawEmb[i];
    const mag = Math.sqrt(magSq) || 1;
    const out = new Array(rawEmb.length);
    for (let i = 0; i < rawEmb.length; i++) out[i] = Math.round((rawEmb[i] / mag) * 10000) / 10000;
    return out;
  } catch {
    return [];
  }
}

// Runs PyAnnote 3.0 + WeSpeaker CAM++ diarization to separate overlapping/back-to-back Discord speakers!
function diarizeAudio(samples16k) {
  const t0 = Date.now();
  if (!speakerDiarizer || !samples16k || samples16k.length < 8000) {
    return { segments: [], uniqueSpeakers: 0, hasOverlap: false, dominantEmb: computeEmbeddingForSlice(samples16k), ms: Date.now() - t0 };
  }
  try {
    const rawSegs = speakerDiarizer.process(samples16k) || [];
    if (!rawSegs.length) {
      return { segments: [], uniqueSpeakers: 0, hasOverlap: false, dominantEmb: computeEmbeddingForSlice(samples16k), ms: Date.now() - t0 };
    }

    // Mark segments overlapping another speaker so we can exclude cross-talk from voiceprints & word vault!
    const segs = [];
    const durBySpk = new Map();
    let anyOverlap = false;
    for (let i = 0; i < rawSegs.length; i++) {
      const a = rawSegs[i];
      let overlap = false;
      for (let j = 0; j < rawSegs.length; j++) {
        if (i === j || rawSegs[j].speaker === a.speaker) continue;
        const ov = Math.min(a.end, rawSegs[j].end) - Math.max(a.start, rawSegs[j].start);
        if (ov > 0.14) { overlap = true; anyOverlap = true; break; }
      }
      const dur = Math.max(0, a.end - a.start);
      if (dur < 0.22) continue;
      durBySpk.set(a.speaker, (durBySpk.get(a.speaker) || 0) + dur);
      segs.push({
        start: Math.round(a.start * 1000) / 1000,
        end: Math.round(a.end * 1000) / 1000,
        speaker: a.speaker,
        overlap,
      });
    }

    // Pick dominant speaker and extract a PURE non-overlapping embedding from only their speech!
    let domSpk = -1, domDur = -1;
    for (const [sp, d] of durBySpk.entries()) {
      if (d > domDur) { domDur = d; domSpk = sp; }
    }

    // Collect pure samples belonging to dominant speaker
    let totalLen = 0;
    const domSlices = [];
    for (const sg of segs) {
      if (sg.speaker !== domSpk) continue;
      const s0 = Math.max(0, Math.floor(sg.start * 16000));
      const s1 = Math.min(samples16k.length, Math.floor(sg.end * 16000));
      if (s1 - s0 >= 3200) {
        domSlices.push(samples16k.subarray(s0, s1));
        totalLen += (s1 - s0);
      }
    }
    let dominantEmb = [];
    if (totalLen >= 4800) {
      const merged = new Float32Array(totalLen);
      let pos = 0;
      for (const sl of domSlices) { merged.set(sl, pos); pos += sl.length; }
      dominantEmb = computeEmbeddingForSlice(merged);
    } else {
      dominantEmb = computeEmbeddingForSlice(samples16k);
    }

    // Also compute per-speaker embeddings for multi-speaker turn splitting
    const speakerEmbs = {};
    if (durBySpk.size >= 2) {
      for (const [sp, d] of durBySpk.entries()) {
        if (d < 0.45) continue;
        let tLen = 0;
        const sls = [];
        for (const sg of segs) {
          if (sg.speaker !== sp) continue;
          const s0 = Math.max(0, Math.floor(sg.start * 16000));
          const s1 = Math.min(samples16k.length, Math.floor(sg.end * 16000));
          if (s1 - s0 >= 3200) { sls.push(samples16k.subarray(s0, s1)); tLen += (s1 - s0); }
        }
        if (tLen >= 4800) {
          const m = new Float32Array(tLen);
          let p = 0;
          for (const sl of sls) { m.set(sl, p); p += sl.length; }
          speakerEmbs[String(sp)] = computeEmbeddingForSlice(m);
        }
      }
    }

    return {
      segments: segs,
      uniqueSpeakers: durBySpk.size,
      dominantSpeaker: domSpk,
      hasOverlap: anyOverlap,
      dominantEmb,
      speakerEmbs,
      ms: Date.now() - t0,
    };
  } catch {
    return { segments: [], uniqueSpeakers: 0, hasOverlap: false, dominantEmb: computeEmbeddingForSlice(samples16k), ms: Date.now() - t0 };
  }
}

try {
  initModels();
  if (process.send) {
    process.send({
      type: 'ready',
      engine: activeEngineName,
      hasSpeaker: !!speakerExtractor,
      hasDiarizer: !!speakerDiarizer,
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
      if (!msg.tagOnly && speakerDiarizer && samples.length >= 12000) {
        const dia = diarizeAudio(samples);
        out.diarization = {
          uniqueSpeakers: dia.uniqueSpeakers,
          dominantSpeaker: dia.dominantSpeaker,
          hasOverlap: dia.hasOverlap,
          segments: dia.segments,
          ms: dia.ms,
        };
        // Use the PURE dominant-speaker voiceprint (strips secondary overlapping speakers!)
        if (dia.dominantEmb && dia.dominantEmb.length >= 64) {
          out.emb = dia.dominantEmb;
        }
        if (dia.speakerEmbs) out.speakerEmbs = dia.speakerEmbs;
      }
      maybeRunGc();
      if (process.send) process.send({ type: 'result', id, ok: true, ...out });
    } catch (err) {
      if (process.send) process.send({ type: 'result', id, ok: false, error: err.message || String(err) });
    }
    return;
  }

  if (msg.type === 'diarize') {
    try {
      const samples = decodeAlignedFloat32(msg.pcmBase64);
      const dia = diarizeAudio(samples);
      maybeRunGc();
      if (process.send) process.send({ type: 'result', id, ok: true, ...dia });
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
