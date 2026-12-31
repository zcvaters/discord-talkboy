import fs from 'fs';

// Deadpan, non-cringe CS2 one-liners + believable accidental open-mic background exchanges
const OFFLINE_ROASTS = [
  "He has eighty-six health. You hit his ankle once.",
  "Your ping is twenty-four. Unplug the excuse generator.",
  "Four teammates blinded, zero enemies touched.",
  "Thirty bullets and not a single drop of blood.",
  "He isn't walling. You stomped down mid like a refrigerator.",
  "Put the sniper down and drop utility for the adults.",
  "Funny how your packet loss only happens after you whiff.",
  "Turn your monitor on before pistol round starts.",
  "Warning shots don't show up on the scoreboard.",
  "Nobody is cheating in this ELO, man."
];

const OFFLINE_SKITS = [
  {
    cA: 'michael', cB: 'fenrir', style: 'natural', gap: -25,
    lines: [
      { speaker: 'A', text: "Hey sorry to bug you man, is that your car rolling backwards into the intersection right now?" },
      { speaker: 'B', text: "Wait what? Oh god I didn't pull the handbrake, hold on—" }
    ]
  },
  {
    cA: 'heart', cB: 'fenrir', style: 'natural', gap: -25,
    lines: [
      { speaker: 'A', text: "Hey why is there a forty pound crate on the porch labeled life size silicone torso with your name on it?" },
      { speaker: 'B', text: "Chill chill put it in the garage, my Discord mic is literally unmuted!" }
    ]
  },
  {
    cA: 'bella', cB: 'fenrir', style: 'natural', gap: -20,
    lines: [
      { speaker: 'A', text: "Open up right now, water is literally pouring through my ceiling directly under your bathroom!" },
      { speaker: 'B', text: "Oh shit I left the bathtub running, give me ten seconds!" }
    ]
  },
  {
    cA: 'roger', cB: 'fenrir', style: 'natural', gap: -25,
    lines: [
      { speaker: 'A', text: "Bro did you seriously type a two cent tip on a forty dollar order and click hand it to me?" },
      { speaker: 'B', text: "It was a typo on the app man, stop yelling in my hallway!" }
    ]
  }
];

function readJsonSafe(path) {
  if (!path || !fs.existsSync(path)) return {};
  try { return JSON.parse(fs.readFileSync(path, 'utf8').replace(/^\uFEFF/, '')); } catch { return {}; }
}

async function main() {
  const args = process.argv.slice(2);
  let reqFile = '', mode = 'roast';
  for (let i = 0; i < args.length; i++) {
    if (args[i] === '--req') reqFile = args[++i];
    else if (args[i] === '--mode') mode = args[++i];
    else if (args[i] === '--topic') i++;
  }

  if (reqFile) {
    const req = readJsonSafe(reqFile);
    if (req.mode) mode = String(req.mode);
  }

  if (mode === 'skit') {
    const pick = OFFLINE_SKITS[Math.floor(Math.random() * OFFLINE_SKITS.length)];
    console.log(JSON.stringify({
      ok: true,
      source: 'builtin',
      cA: pick.cA,
      cB: pick.cB,
      style: pick.style,
      gap: pick.gap,
      lines: pick.lines
    }));
    return;
  }

  const pick = OFFLINE_ROASTS[Math.floor(Math.random() * OFFLINE_ROASTS.length)];
  console.log(JSON.stringify({ ok: true, source: 'builtin', text: pick }));
}

main().catch(err => {
  console.error(JSON.stringify({ ok: false, error: err.message || String(err) }));
  process.exit(1);
});
