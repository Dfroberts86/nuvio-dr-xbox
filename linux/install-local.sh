#!/usr/bin/env bash
# Build and install Nuvio for the current user on CachyOS/Arch (no sudo needed
# for the app itself; dependencies are installed separately with pacman).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "dotnet SDK not found. Install it with: sudo pacman -S dotnet-sdk" >&2
  exit 1
fi
if ! command -v vlc >/dev/null 2>&1 && ! ldconfig -p 2>/dev/null | grep -q 'libvlc\.so'; then
  echo "LibVLC not found. Install it with: sudo pacman -S vlc" >&2
  exit 1
fi
if ! command -v ffmpeg >/dev/null 2>&1; then
  echo "ffmpeg not found (needed for subtitle auto-sync). Install it with: sudo pacman -S ffmpeg" >&2
  exit 1
fi

DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
PREFIX="$DATA_HOME/nuvio"
BIN_DIR="$HOME/.local/bin"
APP_DIR="$DATA_HOME/applications"
ICON_DIR="$DATA_HOME/icons/hicolor/512x512/apps"

echo "Publishing Nuvio (linux-x64, framework-dependent)..."
rm -rf "$PREFIX"
mkdir -p "$PREFIX" "$BIN_DIR" "$APP_DIR" "$ICON_DIR"
dotnet publish "$ROOT/linux/Nuvio.Linux/Nuvio.Linux.csproj" \
  -c Release -r linux-x64 --self-contained false \
  -p:PublishReadyToRun=false -o "$PREFIX"

cat > "$BIN_DIR/nuvio" <<EOF
#!/bin/sh
if [ -x "$HOME/.dotnet/dotnet" ]; then
  exec "$HOME/.dotnet/dotnet" "$PREFIX/nuvio.dll" "\$@"
fi
exec dotnet "$PREFIX/nuvio.dll" "\$@"
EOF
chmod 755 "$BIN_DIR/nuvio"
cat > "$APP_DIR/nuvio.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Nuvio
Comment=Nuvio DR — Stremio addon streaming client
Exec="$BIN_DIR/nuvio" %U
Icon=$ICON_DIR/nuvio.png
Terminal=false
Categories=AudioVideo;Video;Player;
StartupWMClass=nuvio
Keywords=stremio;addons;torrent;debrid;streaming;
DESKTOP
chmod 644 "$APP_DIR/nuvio.desktop"
cp "$ROOT/linux/packaging/nuvio.png" "$ICON_DIR/nuvio.png"
rm -f "$DATA_HOME/icons/hicolor/scalable/apps/nuvio.svg"

echo
echo "Installed to $PREFIX"
echo "Launcher: $BIN_DIR/nuvio"
echo "If ~/.local/bin is not in PATH, add it or run: $BIN_DIR/nuvio"
echo "Dependencies: sudo pacman -S vlc ffmpeg dotnet-runtime sdl2 (sdl2 is optional for controllers)"
