# Rendering CHiAKi from a Linux sandbox

For AI agents in a Linux code sandbox (no GUI, CPU only). The command-line package of OpenUtau-Chiaki has `OpenUtau.Cli` and the CHiAKi voicebank inside, so there is nothing else to install. Render through it rather than running the voicebank's ONNX models yourself: a hand-written DiffSinger pipeline easily misses the phonemizer, the pitch and variance models or the voicebank's own corrections, and the voice comes out rough.

## Get it

```sh
curl -fL -o openutau-chiaki.tar.gz https://github.com/chiakich/OpenUtau-chiaki/releases/latest/download/OpenUtau-Chiaki-cli-linux-x64.tar.gz
mkdir -p ou && tar -xzf openutau-chiaki.tar.gz -C ou
ou/OpenUtau.Cli phonemizers --singer ou/Singers/Chiaki
```

- `OpenUtau-Chiaki-cli-linux-x64.tar.gz` is the command line alone (CPU only, without the app's GUI), about two thirds the size of the full app. Releases before it was added have only `OpenUtau-Chiaki-linux-x64.tar.gz`, the full app, which works the same way. On ARM64, use `OpenUtau-Chiaki-cli-linux-arm64.tar.gz`.
- To pin a version, use `releases/download/<tag>/` instead of `releases/latest/download/`. Each asset's SHA-256 is on its release page, and in the `digest` field of `https://api.github.com/repos/chiakich/OpenUtau-chiaki/releases/tags/<tag>`.
- Only GitHub is needed. Hugging Face and chiaki.ch, which a sandbox may block, are not.
- With no NVIDIA GPU it renders on the CPU. That is expected, not an error.

## Sing

Write a score, turn it into a project, then render it with the singer's own pitch:

```sh
cat > score.json <<'EOF'
{"bpm": 100, "singer": "ou/Singers/Chiaki",
 "phonemizer": "OpenUtau.Core.DiffSinger.DiffSingerChinesePhonemizer",
 "notes": [["愛", "E4", "1/4"], ["是", "F#4", "1/4"], ["給", "G#4", "1/4"], ["予", "B4", "1/2"]]}
EOF
ou/OpenUtau.Cli ustx score.json --out song.ustx
ou/OpenUtau.Cli phonemize song.ustx --singer ou/Singers/Chiaki
ou/OpenUtau.Cli render song.ustx --singer ou/Singers/Chiaki --load-pitch untuned \
  --steps 20 --steps-variance 40 --steps-pitch 10 --seed 1 --out song.wav
```

- One character, syllable or word per note. Chinese takes hanzi as they are; a lyric the phonemizer does not know can spell its phonemes: `word[p h o n e m e s]`.
- Pick the phonemizer for the lyrics' language from `phonemizers`; the singer's default is not always the right one.
- `--load-pitch untuned` gives each phrase the singer's own pitch. Without it every note is sung flat.
- `render` refuses while any phoneme cannot be sung, and lists the notes; fix those lyrics first.
- Keep the melody within C3–G5.
- Render the whole song once rather than layering separate renders of the same line: each render draws its own pitch, so stacked takes drift apart.
- Credit the vocal as "Vocal: CHiAKi (DiffSinger)".

## Mix

Over an instrumental, a dry render sounds muffled. Render the whole song to one file and mix it with the tested settings rather than your own filters:

```sh
ou/OpenUtau.Cli render song.ustx --singer ou/Singers/Chiaki --mixdown --load-pitch untuned \
  --steps 20 --steps-variance 40 --steps-pitch 10 --seed 1 --out vocal.wav
ou/OpenUtau.Cli mix vocal.wav inst.wav --out mix.wav
```

- For a song under 100 BPM add `--space hall`, a longer and wetter reverb; faster songs keep the default `room`.
- The EQ preset is chosen from the instrumental's loudness; leave `--preset` out unless the user asks for warmer or brighter.
- An a cappella song: leave the instrumental out.
- Show the user the result's `summary` (the levels, preset and space) and its `warning`, if any. A warning means the instrumental's peaks are high; with one you made yourself, turn down the kick and percussion and mix again.
- Keep the dry vocal: to change the mix, run `mix` again on it. Ask whether she should sound brighter or warmer.
- Mixing another way (short delays or `aecho` make her sound grainy)? Tell the user, so they know it is not the tested mix.

A reply is one JSON object on stdout with `ok`, `warnings` and `diagnostics`. More: the score format and every option are in [REFERENCE.md](REFERENCE.md); `OpenUtau.Cli mcp` runs the same thing as an MCP server.
