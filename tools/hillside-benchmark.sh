#!/usr/bin/env bash
# Run from a checkout with the .NET dependencies restored, Vulkan and ImageMagick.
set -euo pipefail
out="${1:-benchmarks/hillside-$(date +%Y-%m-%d_%H%M%S)}"
mkdir -p "$(dirname "$out")"
mkdir "$out"
out="$(cd "$out" && pwd)"
cd "$(dirname "$0")/.."
export GEEWIZ_HILLSIDE="$out/Hillside"
dotnet test tests/Geewiz.Editor.Tests -c Release --no-restore -m:1 \
    --filter FullyQualifiedName~HillsideBenchmark --logger "console;verbosity=normal"
for view in trail shelf woods sun floor unshaded mist; do
    mv "$GEEWIZ_HILLSIDE/$view.rgba" "$out/$view.rgba"
    magick -size 1920x1080 -depth 8 "rgba:$out/$view.rgba" -alpha off "$out/$view.png"
done
GEEWIZ_BENCHMARK="$out/Hillside.json" GEEWIZ_BENCHMARK_SIZE=1920x1080 \
    GEEWIZ_NO_AUDIO=1 GEEWIZ_HIDDEN_WINDOW=1 GEEWIZ_START_SCENE=Assets/Scenes/Hillside.scene \
    dotnet run --no-build -c Release --project src/Geewiz.Editor -- \
    --project "$GEEWIZ_HILLSIDE" --settings-dir "$out/settings" --player
test -s "$out/Hillside.json"
echo "Hillside captures, project and timings in $out"
