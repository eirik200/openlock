#!/bin/sh
# Installs OpenLock for your user: copies it to ~/.local/opt/OpenLock and adds it to the app menu.
# Run it again to update. Run "./install.sh --uninstall" to remove it (your settings stay in ~/.local/share/OpenLock).
set -eu

HERE=$(cd "$(dirname "$0")" && pwd)
DATA=${XDG_DATA_HOME:-$HOME/.local/share}
APP="$HOME/.local/opt/OpenLock"
MENU="$DATA/applications/openlock.desktop"
ICON="$DATA/icons/hicolor/256x256/apps/openlock.png"

refresh() {
  command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DATA/applications" >/dev/null 2>&1 || true
  command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$DATA/icons/hicolor" >/dev/null 2>&1 || true
}

if [ "${1:-}" = "--uninstall" ]; then
  rm -rf "$APP"
  rm -f "$MENU" "$ICON"
  refresh
  echo "OpenLock is removed from the app menu. Your settings and downloads are still in $DATA/OpenLock; delete that folder too if you don't want them."
  exit 0
fi

if [ ! -f "$HERE/OpenLock" ]; then
  echo "Can't find the OpenLock file next to install.sh. Run install.sh from inside the unpacked OpenLock folder." >&2
  exit 1
fi

mkdir -p "$APP" "$(dirname "$MENU")"
install -m 755 "$HERE/OpenLock" "$APP/OpenLock"
if [ -f "$HERE/openlock.png" ]; then
  mkdir -p "$(dirname "$ICON")"
  install -m 644 "$HERE/openlock.png" "$ICON"
fi

cat > "$MENU" <<DESKTOP
[Desktop Entry]
Type=Application
Name=OpenLock
Comment=Mod picker for Deadlock
Exec="$APP/OpenLock"
Icon=openlock
Terminal=false
Categories=Game;
DESKTOP
refresh

echo "OpenLock is installed. Find it in your app menu (Games), or run: $APP/OpenLock"

# The window needs WebKitGTK 4.1 and libnotify. Warn now, so the first start doesn't come as a surprise.
LDCONFIG=$(command -v ldconfig 2>/dev/null || echo /sbin/ldconfig)
LIBS=$([ -x "$LDCONFIG" ] && "$LDCONFIG" -p 2>/dev/null || true)
if [ -n "$LIBS" ] && ! { echo "$LIBS" | grep -q 'libwebkit2gtk-4\.1' && echo "$LIBS" | grep -q 'libnotify\.so\.4'; }; then
  echo
  echo "One more thing: OpenLock needs WebKitGTK 4.1 and libnotify, and this system doesn't seem to have both. Install them:"
  echo "  Arch, Manjaro:   sudo pacman -S webkit2gtk-4.1 libnotify"
  echo "  Debian, Ubuntu:  sudo apt install libwebkit2gtk-4.1-0 libnotify4"
  echo "  Fedora:          sudo dnf install webkit2gtk4.1 libnotify"
  echo "  openSUSE:        sudo zypper install libwebkit2gtk-4_1-0 libnotify4"
fi
