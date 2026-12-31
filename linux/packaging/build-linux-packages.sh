#!/usr/bin/env bash
# Build Linux .deb and .AppImage packages from a published self-contained
# linux-x64 output folder.
#
# Usage: build-linux-packages.sh [dist-dir] [output-dir] [version]
#   dist-dir    published output (default: linux/dist/linux-x64)
#   output-dir  where to write packages (default: linux/dist/packages)
#   version     package version (default: <Version> from Nuvio.Linux.csproj)
#
# Environment:
#   APPIMAGETOOL  path/name of appimagetool (default: appimagetool on PATH)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
DIST_DIR="${1:-$ROOT/linux/dist/linux-x64}"
OUT_DIR="${2:-$ROOT/linux/dist/packages}"
VERSION="${3:-}"

if [ -z "$VERSION" ]; then
  VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/linux/Nuvio.Linux/Nuvio.Linux.csproj" | head -1 | tr -d '\r')"
fi
if [ -z "$VERSION" ]; then
  echo "Could not determine version" >&2
  exit 1
fi
if [ ! -x "$DIST_DIR/nuvio" ]; then
  echo "Published executable not found: $DIST_DIR/nuvio" >&2
  exit 1
fi

mkdir -p "$OUT_DIR"
OUT_DIR="$(cd "$OUT_DIR" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# ---------------------------------------------------------------- .deb ----
DEB_ROOT="$WORK/debroot"
install -d \
  "$DEB_ROOT/DEBIAN" \
  "$DEB_ROOT/opt/nuvio" \
  "$DEB_ROOT/usr/bin" \
  "$DEB_ROOT/usr/share/applications" \
  "$DEB_ROOT/usr/share/icons/hicolor/512x512/apps"
cp -a "$DIST_DIR/." "$DEB_ROOT/opt/nuvio/"
install -m 755 /dev/stdin "$DEB_ROOT/usr/bin/nuvio" <<'EOF'
#!/bin/sh
exec /opt/nuvio/nuvio "$@"
EOF
install -m 644 "$ROOT/linux/packaging/nuvio.desktop" "$DEB_ROOT/usr/share/applications/nuvio.desktop"
install -m 644 "$ROOT/linux/packaging/nuvio.png" "$DEB_ROOT/usr/share/icons/hicolor/512x512/apps/nuvio.png"

INSTALLED_SIZE="$(du -sk "$DEB_ROOT" | cut -f1)"
cat > "$DEB_ROOT/DEBIAN/control" <<EOF
Package: nuvio
Version: $VERSION
Section: video
Priority: optional
Architecture: amd64
Maintainer: Dfroberts86
Installed-Size: $INSTALLED_SIZE
Depends: libvlc5, ffmpeg, libicu70 | libicu71 | libicu72 | libicu73 | libicu74, libssl3, libx11-6, libice6, libsm6, libxrandr2, libxi6, libxcursor1, libgl1, libfontconfig1, libfreetype6
Recommends: libsdl2-2.0-0
Description: Nuvio DR - Stremio addon streaming client
 Xbox-style NuvioTV Linux port with embedded libVLC playback,
 Trakt scrobbling, P2P torrent streaming, add-on subtitle auto-sync
 and controller/keyboard navigation.
EOF

if command -v dpkg-deb >/dev/null 2>&1; then
  dpkg-deb --root-owner-group --build "$DEB_ROOT" "$OUT_DIR/Nuvio-Linux-x64.deb" >/dev/null
else
  echo "dpkg-deb is required to build the .deb package" >&2
  exit 1
fi

# ------------------------------------------------------------ AppImage ----
APPDIR="$WORK/Nuvio.AppDir"
install -d \
  "$APPDIR/usr/bin" \
  "$APPDIR/usr/lib/nuvio" \
  "$APPDIR/usr/share/applications" \
  "$APPDIR/usr/share/icons/hicolor/512x512/apps"
cp -a "$DIST_DIR/." "$APPDIR/usr/lib/nuvio/"
install -m 755 /dev/stdin "$APPDIR/usr/bin/nuvio" <<'EOF'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/../lib/nuvio/nuvio" "$@"
EOF
install -m 755 /dev/stdin "$APPDIR/AppRun" <<'EOF'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/bin/nuvio" "$@"
EOF
install -m 644 "$ROOT/linux/packaging/nuvio.desktop" "$APPDIR/nuvio.desktop"
install -m 644 "$ROOT/linux/packaging/nuvio.desktop" "$APPDIR/usr/share/applications/nuvio.desktop"
install -m 644 "$ROOT/linux/packaging/nuvio.png" "$APPDIR/nuvio.png"
install -m 644 "$ROOT/linux/packaging/nuvio.png" "$APPDIR/.DirIcon"
install -m 644 "$ROOT/linux/packaging/nuvio.png" "$APPDIR/usr/share/icons/hicolor/512x512/apps/nuvio.png"

APPIMAGETOOL="${APPIMAGETOOL:-appimagetool}"
if ! command -v "$APPIMAGETOOL" >/dev/null 2>&1 && [ ! -x "$APPIMAGETOOL" ]; then
  echo "appimagetool not found: $APPIMAGETOOL" >&2
  exit 1
fi
ARCH=x86_64 "$APPIMAGETOOL" "$APPDIR" "$OUT_DIR/Nuvio-Linux-x64.AppImage"

ls -lh "$OUT_DIR/Nuvio-Linux-x64.deb" "$OUT_DIR/Nuvio-Linux-x64.AppImage"
