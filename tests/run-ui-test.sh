#!/bin/sh
# Runs tests/ui-test.js in the real OpenLock window against a scratch copy of the game folder.
# Usage: tests/run-ui-test.sh <path to Deadlock> [path to built OpenLock.dll]
# The real game folder is only read: the scratch copy links its archives and copies gameinfo.gi.
# Needs a display (on a headless machine wrap it in xvfb-run).
set -eu
GAME=$1
ROOT=$(cd "$(dirname "$0")/.." && pwd)
DLL=${2:-$ROOT/bin/Release/net10.0/OpenLock.dll}
SCRATCH=$(mktemp -d "${TMPDIR:-/tmp}/openlock-uitest-XXXXXX")
trap 'rm -rf "$SCRATCH"' EXIT

CIT="$SCRATCH/Deadlock/game/citadel"
mkdir -p "$CIT/addons" "$SCRATCH/data"
for f in "$GAME"/game/citadel/pak01_*.vpk; do ln -s "$f" "$CIT/$(basename "$f")"; done
ln -s "$GAME/game/citadel/resource" "$CIT/resource"   # hero names for the preview picker
# Start with mods switched off, so the test also covers patching gameinfo.gi.
grep -v -E '^[[:space:]]*Game[[:space:]]+citadel/addons[[:space:]]*$' "$GAME/game/citadel/gameinfo.gi" > "$CIT/gameinfo.gi"
echo "$SCRATCH/Deadlock" > "$SCRATCH/data/gamedir.txt"
echo "someone else's mod" > "$CIT/addons/pak50_dir.vpk"

status=0
OPENLOCK_DATA="$SCRATCH/data" OPENLOCK_UITEST="$ROOT/tests/ui-test.js" dotnet "$DLL" || status=$?

left=$(ls "$CIT/addons")
if [ "$left" != "pak50_dir.vpk" ]; then echo "  FAIL addons folder should hold only the foreign mod, has: $left"; status=1; else echo "  ok   addons folder holds only the foreign mod"; fi
exit $status
