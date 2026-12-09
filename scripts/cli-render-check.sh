#!/usr/bin/env bash
# Renders a short phrase with a packed command line and fails unless it comes out clean.
# usage: cli-render-check.sh <dir holding OpenUtau.Cli and Singers/Chiaki>
set -euo pipefail

DIR="$(cd "${1:?usage: cli-render-check.sh <cli-dir>}" && pwd)"
py="$(command -v python3 || command -v python)"
cli="$DIR/OpenUtau.Cli"
if [ -f "$cli.exe" ]; then cli="$cli.exe"; fi
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

cat > "$work/score.json" <<EOF
{"bpm": 100, "singer": "$DIR/Singers/Chiaki",
 "phonemizer": "OpenUtau.Core.DiffSinger.DiffSingerChinesePhonemizer",
 "notes": [["愛", "E4", "1/4"], ["是", "F#4", "1/4"], ["給", "G#4", "1/4"], ["予", "B4", "1/2"]]}
EOF
"$cli" ustx "$work/score.json" --prefs default --out "$work/song.ustx" > /dev/null
# --prefs default: a runner's own prefs.json must not change what is checked
"$cli" render "$work/song.ustx" --singer "$DIR/Singers/Chiaki" --prefs default --load-pitch untuned \
  --steps 20 --steps-variance 40 --steps-pitch 10 --seed 1 --out "$work/song.wav" > "$work/render.json" || true

"$py" - "$work/render.json" "$work/song.wav" <<'EOF'
import json, os, sys
# A failed render exits non-zero with an empty stdout; the reason is on stderr above
if os.path.getsize(sys.argv[1]) == 0:
    sys.exit("render check failed: no reply on stdout")
r = json.load(open(sys.argv[1]))
print(json.dumps({k: r.get(k) for k in ("ok", "warnings", "diagnostics")}, ensure_ascii=False), "runner:", (r.get("settings") or {}).get("runner"))
problems = []
if not r.get("ok"):
    problems.append("render not ok")
if r.get("warnings"):
    problems.append("warnings")
# Diagnostics are error-level logs; a CPU-only machine must not produce any
if r.get("diagnostics"):
    problems.append("diagnostics")
if not os.path.exists(sys.argv[2]) or os.path.getsize(sys.argv[2]) < 44100 * 2:
    problems.append("wav missing or under a second")
if problems:
    sys.exit("render check failed: " + ", ".join(problems))
print("render check passed:", os.path.getsize(sys.argv[2]), "bytes")
EOF
