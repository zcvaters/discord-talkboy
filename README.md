# Discord Talkboy Studio

A **100% free, 0% GPU / 0% FPS-hit** Windows 11 audio studio, real-time voice changer, local AI character dialogue generator, AI soundboard auto-clipper, and instant-replay deck built for Discord & Counter-Strike 2.

## Highlights

- **Zero-Freeze Discord → CS2 `[ALL]` Text Chat Leaker (`Ctrl+Alt+T`, `=` / `F8`):** Automatically writes newly captured Discord Auto-Clip quotes into `<CS2>\game\csgo\cfg\talkboy_chat.cfg`, installs `F8` / `=` `exec talkboy_chat` binds into `autoexec.cfg`, and auto-posts your friends' wildest out-of-context Discord quotes straight into CS2 `[ALL]` or `[TEAM]` chat mid-round with zero `WASD` movement interruption (plus 1-click **`CS Chat`** buttons on every Auto-Clip & Mined Receipt).
- **Dual Squad + Your Own Mic Capture (`Squad + You` / `Them Only` / `You Only`):** Dedicated 26-second rolling buffer for your physical headset mic alongside Windows 11 `Discord.exe` `Process_Loopback` — zero CS2 gunshots or music bleed, automatic ground-truth **`You`** voiceprint profile alongside `Homie #1..#5`, and every hotkey, Auto-Clipper, Word Vault, Receipt Miner, and Real-Voice Clapback works seamlessly on **both your own voice and your teammates' voices**.
- **Live PC Game-Lore Detector & Smart Auto-Echo Gold Director (`Ctrl+Alt+K`):** Automatically detects the game you are actively playing via Steam's live `RunningAppID` registry key + Windows game processes (**Counter-Strike 2**, **Deadlock**, **Halo Infinite**, **The Division 2**, **Tape to Tape**, **Super Battle Golf**, **skate.**, **Factorio / Satisfactory**, **Stardew Valley**, **VALORANT**, **Helldivers 2**, **Escape from Tarkov**, **Call of Duty**, **Apex Legends**, **Marvel Rivals / OW2**, **Elden Ring**, **Rainbow Six Siege**, **Rocket League**, plus dynamic title detection for *any* Steam game). Boosts Auto-Clipper Gold scores on distinct in-game lore/callouts and replaces repetitive slow-mo echoes with a dynamic mix of **in-universe Game Lore faction comms**, **1.0x Dirty Auto-Bleep**, **1.0x Caught-in-4K Scratch+Boom**, **1.0x Last-Word Stadium Reverb Slam**, and **"Whatcha Say" 5-Part Tragedy Choir**.
- **AI Troll Lab — T-Pain Songifier, HuggingFace Real-Voice Clapbacks & Receipt Miner (`6x Local Neural AI`):**
  - **T-Pain Auto-Tune Songifier (`Ctrl+Alt+S`):** 10 ms autocorrelation vocal pitch tracker + 0 ms T-Pain hard auto-tune (keeping unvoiced consonants crisp at 1.0x) + final-vowel vibrato sustain + 4 synthesized stereo backing beat producers (**2009 T-Pain R&B Slow Jam**, **Hard 808 Metro Trap**, **Tragic Crying Piano Ballad**, **Festival EDM Drop**) — turns any teammate's live rage quote, saved Auto-Clip, or assembled sentence into a full song on beat (100% their real voice, zero voice cloning).
  - **HuggingFace `MiniLM-L6-v2` + `WeSpeaker CAM++` Real-Voice Squad Clapback (`Ctrl+Alt+H`):** Fingerprints each teammate's voiceprint (`512-D CAM++`) and embeds captured quotes (`384-D MiniLM` in ~3 ms) so you can immediately answer what a teammate just said using **another homie's actual recorded clip** (starting instant squad confusion) or **their own hypocritical past clip**.
  - **AI Out-of-Context Receipt Miner + Contiguous Phrase Coalescing:** Automatically mines funny out-of-context confessions, 1-splice natural sentence surgeries, CS2 self-owns, and fake 2-homie arguments built 100% from real words your squad actually said — coalescing adjacent words from the same clip into seamless continuous phrases, with optional **48kHz `DPDFNet2` Neural Studio Vocal Clean**.
  - **Dirty Auto-Bleep (`Ctrl+Alt+C`), Mocking SpongeBob (`Ctrl+Alt+G`), Reverb Slam, Caught-in-4K (`Ctrl+Alt+E`) & Open Hot-Mic Pranks:** Preserves the first ~38 ms leading consonant (`"k—[BLEEP]"`) on innocent action verbs, pitch-wobbles their real voice, or stages muffled Across-the-Room emergencies + Fake Discord Join/Leave chimes.
- **Voice-Activated Auto-Reactions:** Powered by 90 ms Parakeet TDT — automatically Dirty-Bleeps, SpongeBob-mocks, fires Fake Discord Leave chimes on `"lag"`, or triggers custom rules when teammates say specific keywords (persisted in `config/triggers.json`).
- **Real-Time Live Captions + AI Soundboard Auto-Clipper:** Continuously listens to Discord comms at 0% GPU via native C++ **NVIDIA Parakeet TDT 0.6B v2 (`int8`, `sherpa-onnx-node`)** (~90–450ms CPU latency, 3-thread capped, automatic Whisper Small fallback), streams live captions onto the UI while teammates speak, scores yells/laughs/rage quotes + custom trigger words (0–100), and auto-saves searchable, 1-click **DJ-Remixable** 16-bit WAV soundboard clips. Includes optional **Auto-Echo Gold** to bounce 82+ screams back in Talkboy slow-mo.
- **Real-Time Live Voice Changer + Voicelab (`<15ms` Latency, 0% GPU):**
  - **13 Live Modes:** Clean Mic, Tactical Radio (with auto-PTT end-of-sentence roger chirp), 2009 Lobby Mic, Boss Choir, Deep Demon, Helium Pitch, Synth Choir, Bass Boosted, 900ms Packet Loss, Cyber Mod, Megaphone, Cavern Echo, and **7-slider Live Voicelab** (Pitch, Overdrive, Radio, Echo, Robot, Sub Bass, Packet Loss).
  - **Procedural Live Background Ambience:** Black Hawk Helicopter, Police Sirens, Hurricane & Thunder, Fast Food Fryer & Beeps, and CS2 Major Arena Crowd — synthesized in real time with zero audio files.
  - **Hear Myself** low-latency sidetone + **Hold-to-Beep** (1000 Hz TV censor).
- **Video Game Character Dialogue Studio (100% Free Local AI):**
  - Runs **Kokoro-82M (`q8` CPU ONNX)** locally + 13 free regional Microsoft Edge Neural voices via a warm localhost AI daemon (`127.0.0.1:42070`).
  - Built-in character presets & signature DSP chains: **Kratos & Atreus** (Spartan boom), **Dutch & Arthur** (Western grit), **Captain Price & Ghost** (SAS comms), **GLaDOS & Wheatley** (Aperture vocoder), **Master Chief & Cortana** (Mjolnir helmet & AI hologram), and **Solid Snake & Otacon** (stealth codec).
- **Smart Live Replay & Phrase Picker:** Rolling 25-second Discord timeline auto-segmented into spoken phrases with live Whisper quotes, ear-only preview, click-and-drag waveform trimming, 11 Tape DSP effects, and DJ Chaos Combos.
- **Local-First Security & Persistence:** Zero wildcard CORS, per-session `X-Talkboy-Token` authentication on all mutating endpoints, strict upload validation, and automatic persistence of all preferences to gitignored `config/settings.json`.

## Repository Structure

```text
discord-talkboy/
├── 1-Click-First-Time-Setup.bat         # Unblocks ZIP, installs VB-Cable + Node + AI models & Desktop shortcut
├── Launch-Talkboy.bat                   # Starts engine + local AI daemon (hidden) + Studio UI window
├── Fix-Discord-In.bat                   # 1-click "Discord In: 0%" auto-diagnostic & WASAPI audio route fixer
├── Package-For-Friend.bat               # Builds portable Discord-Talkboy-Studio-Windows-x64.zip locally
├── build.ps1                            # Compiles src/engine/*.cs -> bin/TalkboyEngine.exe (zero SDK needed)
├── README.md
├── .gitignore
├── src/
│   ├── engine/
│   │   ├── AudioRingBuffer.cs           # Thread-safe JSON helper, 25s ring buffer & phrase segmenter
│   │   ├── ProcessLoopback.cs           # Windows 11 WASAPI Process_Loopback COM interop & Discord PID tree
│   │   ├── LiveDsp.cs                   # Real-time mic voice changer, Voicelab, Ambience, Sidetone & Beep
│   │   ├── SynthAndPersonas.cs          # Built-in synth SFX, game character DSP chains & 16-bit WAV writer
│   │   ├── ReactiveStudio.cs            # Unnecessary Censorship scorer, Hot-Mic pranks & reactive trigger rules
│   │   ├── SongifyEngine.cs             # Epoch-locked TD-PSOLA Auto-Tune & stereo vocoder beat producers
│   │   ├── VocoderAndBrainrot.cs        # 24-band PolyBLEP Prismizer Choir, Brainrot Hyper-Edit & Gaslight Synth
│   │   ├── GameLoreAndEcho.cs           # Authentic in-game audio stings (HEV, C4, Flashbang) & iconic game lines
│   │   ├── Cs2ChatBridge.cs             # Zero-freeze Discord -> CS2 [ALL] text chat cfg writer & F8 auto-sender
│   │   ├── TrollLab.cs                  # WeSpeaker CAM++ homie + "You" profiler, phrase coalescer & Receipt Miner
│   │   ├── TalkboyAudioCore.cs          # Audio router, Auto-Clipper, 6x AI daemon bridge & persistent settings
│   │   └── Program.cs                   # Single-instance entry point, global hotkeys & authenticated HTTP API
│   └── ui/
│       └── index.html                   # Single-file modern Obsidian desktop Studio UI
├── scripts/
│   ├── Install-VBCable.bat              # Installs VB-Audio Virtual Cable (Admin)
│   ├── Install-VBCable.ps1
│   ├── Start-TalkboyEngine-Hidden.vbs   # Silent startup helper (Engine + AI Daemon)
│   ├── Download-ParakeetModel.ps1       # Downloads NVIDIA Parakeet TDT 0.6B v2 (int8) real-time STT model
│   └── ai-voice/
│       ├── package.json                 # Node dependencies (sherpa-onnx-node, kokoro-js, transformers, msedge-tts)
│       ├── ai-daemon.mjs                # Warm localhost CPU ONNX daemon (Parakeet TDT v2 + Kokoro-82M + Edge)
│       ├── speak.mjs                    # Standalone free Edge Neural TTS fallback
│       └── ai-writer.mjs                # Built-in character dialogue skit & CS2 roast picker
├── lib/                                 # NAudio managed DLLs (Core, Wasapi, WinMM)
├── assets/
│   └── sounds/                          # Soundboard audio clips (autoclips/ is gitignored)
└── config/
    └── settings.example.json            # Default settings template (runtime saves to config/settings.json)
```

## Quick Start (1-Click Friend Install / GitHub Release)

1. Download **`Discord-Talkboy-Studio-Windows-x64.zip`** from **GitHub Releases** (or build locally via `Package-For-Friend.bat`) and **Extract All** to any folder.
2. Double-click **`1-Click-First-Time-Setup.bat`** — automatically unblocks extracted files, installs **VB-Audio Virtual Cable**, installs **Node.js 20+ LTS** (via `winget` if missing), runs `npm install`, downloads the local CPU ONNX voice/STT models, and adds a **Discord Talkboy Studio** shortcut to your Desktop.
3. Double-click **`Launch-Talkboy.bat`** (or the Desktop shortcut)!
4. **Discord / CS2 Audio Routing:**
   - **For Discord:** Set **Discord -> Voice & Video -> Input Device** to **`CABLE Output (VB-Audio Virtual Cable)`** (`Echo Cancellation = OFF`, `Noise Suppression = None`).
   - **For CS2 Only (keeping Discord clean):** Keep Discord on your physical headset mic, set **CS2 -> Settings -> Audio -> Audio Input Device** to **`CABLE Output (VB-Audio Virtual Cable)`**, and run `exec autoexec` once in CS2 console (`~`) to activate live Discord -> CS2 `[ALL]` chat quote leaks (`=` / `F8` / `Ctrl+Alt+T`).
5. **Troubleshooting `Discord In: 0%`:** Double-click **`Fix-Discord-In.bat`** (can be run from *any* folder, including `Downloads`). It automatically restores Windows Default Speakers if VB-Cable hijacked playback, inspects live Windows WASAPI sessions to find your exact `Chat` / headset endpoint hosting Discord, handles Admin-elevated Discord / Windows 10 / dual-endpoint headsets, and runs a live 8-second signal meter.

## Global In-Game Hotkeys

| Hotkey | Action |
|---|---|
| `Ctrl + Alt + T` | **Leak Last Discord Quote to CS2 `[ALL]` Chat** (or tap **`=`** / **`F8`** inside CS2!) |
| `Ctrl + Alt + S` | **"Whatcha Say" 5-Part Tragedy Choir** (blooms your or their rage into 5-voice Imogen Heap chords!) |
| `Ctrl + Alt + D` | **TikTok Brainrot Hyper-Edit** (stutter riser -> dead-air fakeout -> Vine Boom drop -> choir!) |
| `Ctrl + Alt + K` | **Active-Game Lore Comms Roast** (in-universe CS2 / Deadlock / Halo / etc. faction dispatch!) |
| `Ctrl + Alt + J` | **Ghost Discord Crossed-VC Stranger** (Join chime -> stranger quotes what was just yelled -> Leave!) |
| `Ctrl + Alt + H` | **HuggingFace Real-Voice Squad Clapback** (replies with another homie's real past clip!) |
| `Ctrl + Alt + C` | **Dirty Auto-Bleep Last Phrase** (Unnecessary Censorship on their real voice!) |
| `Ctrl + Alt + G` | **Mocking SpongeBob Voice Replay** (singsong pitch-wobble on their real voice!) |
| `Ctrl + Alt + E` | **Caught-in-4K Hard Cut** (cuts mid-sentence -> Vinyl Scratch -> Vine Boom) |
| `Ctrl + Alt + Q` | Blast **Last Spoken Discord Phrase** |
| `Ctrl + Alt + W` | Blast **2nd-to-Last Spoken Phrase** |
| `Ctrl + Alt + B` | Instant **1000 Hz Censor Beep** |
| `Ctrl + Alt + L` | Toggle **900ms Fake Lag** on live mic |
| `Ctrl + Alt + M` | Cycle **Live Voice Changer FX** |
| `Ctrl + Alt + 1..5` | Instant 5s Replay (`Normal` / `Talkboy` / `Chipmunk` / `Deep-Fried` / `Reverse`) |
| `Ctrl + Alt + R` | Toggle **Mic Self-Record** to deck |
| `Ctrl + Alt + P` | Replay loaded deck clip |
| `Ctrl + Alt + X` | **Panic Stop** all playback |
