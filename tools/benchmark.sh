#!/usr/bin/env bash
# Rendering benchmarks: each scene played on the same camera path at the same size, timed frame by frame (see Benchmarking.cs).
#
#   tools/benchmark.sh                          the standard scenes: Wasteland, Island, Cloud Presets
#   tools/benchmark.sh "Coast Demo" "Lighting Lab"
#   BENCHMARK_SIZE=1920x1080 tools/benchmark.sh
#
# Results go in benchmarks/<date-time>/ (one .json per scene and summary.md). Compare two runs with
#   tools/benchmark-compare.py benchmarks/<before> benchmarks/<after>
# Nothing else should be drawing on the graphics card meanwhile (another copy of the engine, a game, a video): runs that overlap
# another engine are marked NOT CLEAN.
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
PATH="$DOTNET_ROOT:$PATH"

scenes=("$@")
[ ${#scenes[@]} -eq 0 ] && scenes=("Wasteland" "Island" "Cloud Presets")
project="${BENCHMARK_PROJECT:-samples/SampleProject}"
size="${BENCHMARK_SIZE:-2560x1440}"
out="benchmarks/$(date +%Y-%m-%d_%H%M%S)"
mkdir -p "$out"
settings="$(mktemp -d)"
trap 'rm -rf -- "$settings"' EXIT

echo "Building (Release)..."
dotnet build src/Geewiz.Editor -c Release -v quiet -nologo | grep -E " error|Warn|rror\(s\)" | grep -v " 0 Error" || true

commit="$(git rev-parse --short HEAD 2>/dev/null || echo none)$(git diff --quiet 2>/dev/null || echo "+changes")"
{
  echo "# Benchmarks $(date '+%Y-%m-%d %H:%M')"
  echo
  echo "Commit $commit, $size, ${#scenes[@]} scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it."
  echo
  echo "| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |"
  echo "|---|---|---|---|---|---|---|---|"
} > "$out/summary.md"

for scene in "${scenes[@]}"; do
  others=$(pgrep -fc 'Geewiz\.Editor' || true)
  [ "$others" -gt 0 ] && echo "Warning: $others other engine process(es) running: timings for $scene may be spoilt."
  echo "== $scene"
  json="$out/$scene.json"
  GEEWIZ_BENCHMARK="$json" GEEWIZ_BENCHMARK_SIZE="$size" GEEWIZ_START_SCENE="Assets/Scenes/$scene.scene" GEEWIZ_NO_AUDIO=1 \
    timeout 600 dotnet run --no-build -c Release --project src/Geewiz.Editor -- --project "$project" --settings-dir "$settings" --player 2>&1 \
    | grep -E "^BENCHMARK|Error|Exception" || true
  if [ -f "$json" ]; then
    python3 -I - "$json" >> "$out/summary.md" <<'PY'
import json, sys
r = json.load(open(sys.argv[1]))
print(f"| {r['scene']} | {r['gpu']['median']:.2f} | {r['gpu']['p95']:.2f} | {r['frame']['median']:.2f} | {r['frame']['p99']:.2f} | {r['cpu']['median']:.2f} | {r['hitches']} | {'yes' if r['otherEnginesAtStart'] == 0 and r['otherEnginesMost'] == 0 else 'NO'} |")
PY
  else
    echo "| $scene | failed | | | | | | |" >> "$out/summary.md"
  fi
done

python3 -I - "$out" >> "$out/summary.md" <<'PY'
import json, sys, pathlib
print("\n## Passes (GPU median ms)\n")
for f in sorted(pathlib.Path(sys.argv[1]).glob("*.json")):
    r = json.load(open(f))
    top = sorted(r["passes"].items(), key=lambda p: -p[1]["median"])[:8]
    print(f"- **{r['scene']}**: " + ", ".join(f"{k} {v['median']:.2f}" for k, v in top))
PY
echo
cat "$out/summary.md"
