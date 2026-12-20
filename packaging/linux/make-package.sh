#!/bin/sh
# Builds OpenLock-linux-x64.tar.gz: the app, install.sh and its icon in one folder.
# Usage: packaging/linux/make-package.sh <published OpenLock file> <icon png> <output folder>
set -eu
BIN=$1
ICON=$2
OUT=$3
HERE=$(cd "$(dirname "$0")" && pwd)
STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT
DIR="$STAGE/OpenLock-linux-x64"
mkdir "$DIR"
install -m 755 "$BIN" "$DIR/OpenLock"
install -m 755 "$HERE/install.sh" "$DIR/install.sh"
install -m 644 "$ICON" "$DIR/openlock.png"
mkdir -p "$OUT"
tar -C "$STAGE" --owner=0 --group=0 -czf "$OUT/OpenLock-linux-x64.tar.gz" OpenLock-linux-x64
