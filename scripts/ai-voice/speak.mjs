import fs from 'fs';
import { MsEdgeTTS, OUTPUT_FORMAT } from 'msedge-tts';

// 100% Free Microsoft Edge Neural Character Voices (fallback when local AI daemon is offline)
export const EDGE_VOICE_MAP = {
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
  // Map Kokoro keys cleanly to closest Edge voice when falling back
  k_fenrir:    'en-US-BrianMultilingualNeural',
  k_michael:   'en-US-ChristopherNeural',
  k_adam:      'en-US-SteffanNeural',
  k_echo:      'en-US-BrianMultilingualNeural',
  k_puck:      'en-US-GuyNeural',
  k_george:    'en-GB-RyanNeural',
  k_lewis:     'en-GB-RyanNeural',
  k_heart:     'en-US-AvaMultilingualNeural',
  k_bella:     'en-US-AriaNeural',
  k_emma:      'en-GB-SoniaNeural',
};

function resolveProsody(style, defaultRate, defaultPitch) {
  const s = (style || '').toLowerCase();
  if (s.includes('hype') || s.includes('yell') || s.includes('shout') || s.includes('excited')) {
    return { rate: '+20%', pitch: '+14Hz' };
  }
  if (s.includes('rage') || s.includes('angry') || s.includes('heated') || s.includes('frantic')) {
    return { rate: '+26%', pitch: '+10Hz' };
  }
  if (s.includes('deadpan') || s.includes('annoyed') || s.includes('bored') || s.includes('deep')) {
    return { rate: '-8%', pitch: '-12Hz' };
  }
  if (s.includes('sneaky') || s.includes('whisper') || s.includes('quiet') || s.includes('low')) {
    return { rate: '+4%', pitch: '-14Hz' };
  }
  if (s.includes('squeak') || s.includes('hyper') || s.includes('manic') || s.includes('chipmunk')) {
    return { rate: '+24%', pitch: '+26Hz' };
  }
  return { rate: defaultRate || '+8%', pitch: defaultPitch || '+0Hz' };
}

async function synthEdgeSingle(text, voiceKey, rate, pitch, outFile, timeoutMs = 12000) {
  const voiceName = EDGE_VOICE_MAP[(voiceKey || 'brian').toLowerCase()] || 'en-US-BrianMultilingualNeural';
  const tts = new MsEdgeTTS();
  let timer = null;
  try {
    await tts.setMetadata(voiceName, OUTPUT_FORMAT.AUDIO_24KHZ_48KBITRATE_MONO_MP3);
    const opts = {};
    if (rate) opts.rate = rate;
    if (pitch) opts.pitch = pitch;

    const { audioStream } = tts.toStream(text, opts);
    const chunks = [];
    await new Promise((resolve, reject) => {
      timer = setTimeout(() => reject(new Error('Edge TTS timeout')), timeoutMs);
      audioStream.on('data', c => chunks.push(c));
      audioStream.on('end', resolve);
      audioStream.on('error', reject);
    });
    const buf = Buffer.concat(chunks);
    if (buf.length < 128) throw new Error('Empty audio returned for voice ' + voiceName);
    fs.writeFileSync(outFile, buf);
    return { outFile, bytes: buf.length, voice: voiceName, provider: 'edge-neural' };
  } finally {
    if (timer) clearTimeout(timer);
    try { tts.close(); } catch {}
  }
}

async function synthWithFallback(job) {
  const prosody = resolveProsody(job.style, job.rate, job.pitch);
  try {
    return await synthEdgeSingle(job.text, job.voice, prosody.rate, prosody.pitch, job.outFile);
  } catch {
    return await synthEdgeSingle(job.text, 'brian', prosody.rate, prosody.pitch, job.outFile);
  }
}

async function main() {
  const args = process.argv.slice(2);
  if (args[0] === '--batch' && args[1]) {
    const jobs = JSON.parse(fs.readFileSync(args[1], 'utf8').replace(/^\uFEFF/, ''));
    const results = await Promise.all(jobs.map(j => synthWithFallback(j)));
    console.log(JSON.stringify({ ok: true, results }));
    process.exit(0);
  }

  if (args[0] === '--req' && args[1]) {
    const job = JSON.parse(fs.readFileSync(args[1], 'utf8').replace(/^\uFEFF/, ''));
    if (!job.outFile || !job.text) throw new Error('Missing outFile or text in request JSON');
    const res = await synthWithFallback(job);
    console.log(JSON.stringify({ ok: true, ...res }));
    process.exit(0);
  }

  throw new Error('Usage: speak.mjs --req <job.json> | --batch <jobs.json>');
}

main().catch(err => {
  console.error(JSON.stringify({ ok: false, error: err.message || String(err) }));
  process.exit(1);
});
