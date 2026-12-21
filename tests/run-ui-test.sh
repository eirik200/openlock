#!/bin/sh
# Runs tests/ui-test.js in the real OpenLock window against a scratch copy of the game folder.
# Usage: tests/run-ui-test.sh <path to Deadlock> [path to built OpenLock.dll] [main|firstrun|autofind]
# Without the last argument all three run in turn. Each has its own scratch folder, so they can also run side by side.
# The real game folder is only read: the scratch copy links its archives and copies gameinfo.gi.
# Needs a display (on a headless machine wrap it in xvfb-run).
# Also runs two first-run checks: with no Deadlock anywhere (needs bwrap to hide mounted drives; skipped without it),
# and with Deadlock only reachable through a fake Steam folder and its libraryfolders.vdf, no remembered folder.
set -eu
GAME=$1
ROOT=$(cd "$(dirname "$0")/.." && pwd)
DLL=${2:-$ROOT/bin/Release/net10.0/OpenLock.dll}
PART=${3:-all}
wants() { [ "$PART" = all ] || [ "$PART" = "$1" ]; }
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
if wants main; then
OPENLOCK_DATA="$SCRATCH/data" OPENLOCK_UITEST="$ROOT/tests/ui-test.js" dotnet "$DLL" || status=$?

left=$(ls "$CIT/addons")
if [ "$left" != "pak50_dir.vpk" ]; then echo "  FAIL addons folder should hold only the foreign mod, has: $left"; status=1; else echo "  ok   addons folder holds only the foreign mod"; fi
fi

# First run, nothing to find: an empty home folder, and the real drives hidden so the mount scan has nothing either.
if wants firstrun; then
mkdir -p "$SCRATCH/home-empty" "$SCRATCH/data-empty"
if command -v bwrap >/dev/null 2>&1; then
  hide=""
  for d in /run/media /media /mnt; do [ -d "$d" ] && hide="$hide --tmpfs $d"; done
  # The app itself may live on one of those drives: keep its own folder visible.
  hide="$hide --ro-bind $ROOT $ROOT"
  # shellcheck disable=SC2086
  env -u XDG_DATA_HOME HOME="$SCRATCH/home-empty" OPENLOCK_DATA="$SCRATCH/data-empty" OPENLOCK_UITEST="$ROOT/tests/ui-test-firstrun.js" \
    bwrap --dev-bind / / $hide dotnet "$DLL" || status=$?
else
  echo "  skip first-run check: bwrap not installed"
fi
fi

if wants autofind; then
# Startup with no remembered folder: Deadlock sits in a second library that the fake Steam folder's libraryfolders.vdf names.
LIB="$SCRATCH/library"
mkdir -p "$LIB/steamapps/common" "$SCRATCH/home/.local/share/Steam/steamapps" "$SCRATCH/data-auto"
ln -s "$SCRATCH/Deadlock" "$LIB/steamapps/common/Deadlock"
printf '"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n}\n' "$LIB" > "$SCRATCH/home/.local/share/Steam/steamapps/libraryfolders.vdf"
env -u XDG_DATA_HOME HOME="$SCRATCH/home" OPENLOCK_DATA="$SCRATCH/data-auto" OPENLOCK_UITEST="$ROOT/tests/ui-test-autofind.js" dotnet "$DLL" || status=$?
fi
exit $status
