#!/usr/bin/env bash
# Run once on each LAN machine, or use "local" for a complete party on this machine.
set -euo pipefail
cd "$(dirname "$0")/.."
mode=${1:-local}
export GEEWIZ_PARTY=${2:-3} GEEWIZ_ROOM=${3:-Hillside}
if [[ ! "$GEEWIZ_PARTY" =~ ^[234]$ || ! "$mode" =~ ^(local|lan)$ ]]; then
    echo "Usage: bash tools/hillside-multiplayer.sh [local|lan] [2|3|4] [room]" >&2
    exit 2
fi
sdk=dotnet
if [[ -x "$HOME/.local/share/geewiz-dotnet10/dotnet" ]]; then sdk="$HOME/.local/share/geewiz-dotnet10/dotnet"; fi
if [[ -z "${GEEWIZ_HILLSIDE:-}" ]]; then
    mkdir -p "$PWD/benchmarks"
    export GEEWIZ_HILLSIDE
    GEEWIZ_HILLSIDE=$(mktemp -d "$PWD/benchmarks/Hillside-LAN-XXXXXXXX")
    GEEWIZ_HILLSIDE_MULTIPLAYER=1 "$sdk" test tests/Geewiz.Editor.Tests -c Release --no-restore --filter FullyQualifiedName~HillsideBenchmarkScene
    printf '*\n' >"$GEEWIZ_HILLSIDE/.gitignore"
fi
export GEEWIZ_START_SCENE='Assets/Scenes/Hillside Multiplayer.scene'
test -f "$GEEWIZ_HILLSIDE/$GEEWIZ_START_SCENE"
echo "Playing $GEEWIZ_HILLSIDE"
copies=1
export GEEWIZ_LOCAL=0
if [[ "$mode" == local ]]; then copies=$GEEWIZ_PARTY; export GEEWIZ_LOCAL=1; fi
mkdir -p "$GEEWIZ_HILLSIDE/Library"
pids=()
for ((i=1;i<=copies;i++)); do
    log="$GEEWIZ_HILLSIDE/Library/Player$i.log"
    echo "Player $i log in $log"
    "$sdk" src/Geewiz.Editor/bin/Release/net10.0/Geewiz.Editor.dll --player \
        --project "$GEEWIZ_HILLSIDE" --settings-dir "$GEEWIZ_HILLSIDE/Library/Player$i" >"$log" 2>&1 &
    pid=$!
    pids+=("$pid")
    # The first launch imports the project and writes shared artifact files.
    if [[ "$i" == 1 && "$copies" != 1 ]]; then
        until grep -q 'Opened project' "$log"; do
            if ! kill -0 "$pid" 2>/dev/null; then tail -20 "$log"; exit 1; fi
            sleep .1
        done
    fi
done
result=0
for pid in "${pids[@]}"; do wait "$pid" || result=1; done
exit "$result"
