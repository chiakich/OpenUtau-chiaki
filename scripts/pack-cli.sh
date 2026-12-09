#!/usr/bin/env bash
# Packs the command line alone, with the bundled voicebank and the agent guide, for sandboxes that have no use for the GUI.
# usage: pack-cli.sh <rid> <out.tar.gz>   (run scripts/fetch-voicebank.sh first)
set -euo pipefail

RID="${1:?usage: pack-cli.sh <rid> <out.tar.gz>}"
OUT="${2:?usage: pack-cli.sh <rid> <out.tar.gz>}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet="${DOTNET:-dotnet}"
dir="$root/bin/cli-pack-$RID"

if [ ! -d "$root/Singers" ]; then
  echo "No Singers/ folder: run scripts/fetch-voicebank.sh first" >&2
  exit 1
fi

rm -rf "$dir"
# CPU-only ONNX Runtime: the CUDA provider alone is ~350 MB, and sandboxes have no GPU
"$dotnet" publish "$root/OpenUtau.Cli/OpenUtau.Cli.csproj" -c Release -r "$RID" --self-contained true \
  -p:PublishReadyToRun=true -p:OpenUtauOnnxBackend=Cpu -o "$dir"
cp -R "$root/Singers" "$dir/Singers"
cp "$root/OpenUtau.Cli/README-agents.md" "$dir/README-agents.md"
chmod +x "$dir/OpenUtau.Cli"

case "$OUT" in /*) ;; *) OUT="$PWD/$OUT" ;; esac
tar -czf "$OUT" -C "$dir" .
echo "Packed $dir into $OUT"
