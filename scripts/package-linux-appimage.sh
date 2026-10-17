#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
PROJECT="$ROOT/PriceCheckerAvalonia/PriceCheckerAvalonia.csproj"
VLC_LIB_DIR="${VLC_LIB_DIR:-$ROOT/Native/linux-x64/libvlc/lib}"
VLC_PLUGIN_DIR="${VLC_PLUGIN_DIR:-$ROOT/PriceCheckerAvalonia/Native/linux-x64/libvlc/plugins}"
VLC_DATA_DIR="${VLC_DATA_DIR:-$ROOT/Native/linux-x64/libvlc/share}"
PACKAGE_ROOT="${1:-$ROOT/artifacts/linux-appimage}"
APPDIR="$PACKAGE_ROOT/AppDir"
PUBLISH_DIR="$(mktemp -d)"
trap 'rm -rf "$PUBLISH_DIR"' EXIT

if [[ ! -f "$VLC_LIB_DIR/libvlc.so.5" || ! -f "$VLC_LIB_DIR/libvlccore.so.9" ]]; then
    echo "Expected libvlc.so.5 and libvlccore.so.9 under $VLC_LIB_DIR" >&2
    exit 1
fi
if [[ ! -d "$VLC_PLUGIN_DIR" ]]; then
    echo "Expected VLC plugins under $VLC_PLUGIN_DIR" >&2
    exit 1
fi
if ! command -v appimagetool >/dev/null 2>&1; then
    echo "appimagetool is required to create the AppImage" >&2
    exit 1
fi
if ! command -v patchelf >/dev/null 2>&1; then
    echo "patchelf is required to remove build-machine paths from VLC binaries" >&2
    exit 1
fi

mkdir -p "$PACKAGE_ROOT"
rm -rf "$APPDIR"
dotnet publish "$PROJECT" -c Release -r linux-x64 --self-contained true -o "$PUBLISH_DIR"
mkdir -p "$APPDIR/usr/bin" "$APPDIR/usr/lib/vlc/plugins" "$APPDIR/usr/share"
cp -a "$PUBLISH_DIR/." "$APPDIR/usr/bin/"
rm -rf "$APPDIR/usr/bin/lib" "$APPDIR/usr/bin/vlc"
cp -a "$VLC_LIB_DIR/." "$APPDIR/usr/lib/"
cp -a "$VLC_PLUGIN_DIR/." "$APPDIR/usr/lib/vlc/plugins/"
while IFS= read -r -d '' library; do
    patchelf --set-rpath '$ORIGIN' "$library"
done < <(find "$APPDIR/usr/lib" -maxdepth 1 -type f \( -name '*.so' -o -name '*.so.*' \) -print0)
while IFS= read -r -d '' plugin; do
    patchelf --set-rpath '$ORIGIN/../../..:$ORIGIN' "$plugin"
done < <(find "$APPDIR/usr/lib/vlc/plugins" -type f -name '*.so' -print0)
if [[ -d "$VLC_DATA_DIR" ]]; then
    mkdir -p "$APPDIR/usr/share/vlc"
    cp -a "$VLC_DATA_DIR/." "$APPDIR/usr/share/vlc/"
fi
cp "$ROOT/packaging/linux/AppRun" "$APPDIR/AppRun"
cp "$ROOT/PriceCheckerAvalonia/Assets/Kopiyka_logo.png" "$APPDIR/pricechecker.png"
chmod +x "$APPDIR/AppRun" "$APPDIR/usr/bin/PriceCheckerAvalonia"

cat > "$APPDIR/pricechecker.desktop" <<'DESKTOP'
[Desktop Entry]
Name=PriceChecker
Exec=PriceCheckerAvalonia
Icon=pricechecker
Type=Application
Categories=Utility;
DESKTOP

check_dependencies() {
    local binary="$1"
    local output
    output="$(LD_LIBRARY_PATH="$APPDIR/usr/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" ldd "$binary" 2>&1 || true)"
    if grep -q 'not found' <<< "$output"; then
        echo "Unresolved native dependencies for $binary:" >&2
        echo "$output" >&2
        exit 1
    fi
}

while IFS= read -r -d '' library; do
    check_dependencies "$library"
done < <(find "$APPDIR/usr/lib" -maxdepth 1 -type f \( -name '*.so' -o -name '*.so.*' \) -print0)
while IFS= read -r -d '' plugin; do
    check_dependencies "$plugin"
done < <(find "$APPDIR/usr/lib/vlc/plugins" -type f -name '*.so' -print0)

ARCH=x86_64 appimagetool "$APPDIR" "$PACKAGE_ROOT/PriceCheckerAvalonia.AppImage"
echo "AppImage created: $PACKAGE_ROOT/PriceCheckerAvalonia.AppImage"
