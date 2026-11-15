#!/usr/bin/env bash
# Build an AppImage from artifacts/Branches-linux-x64.tar.gz. Requires appimagetool in PATH or APPIMAGETOOL
# (https://github.com/AppImage/appimagetool); skip this step if it is unavailable.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
tarball="$root/artifacts/Branches-linux-x64.tar.gz"
tool="${APPIMAGETOOL:-$(command -v appimagetool || true)}"

if [ -z "$tool" ]; then
  echo "appimagetool не найден — AppImage не собран (tar.gz готов: $tarball)"
  exit 0
fi
[ -f "$tarball" ] || { echo "Нет $tarball: сначала scripts/publish.ps1 -Runtime linux-x64"; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
appdir="$work/Branches.AppDir"
mkdir -p "$appdir/usr/lib"
tar -C "$work" -xzf "$tarball"
mv "$work/Branches" "$appdir/usr/lib/branches"

cp "$root/packaging/linux/AppRun" "$appdir/AppRun"
chmod +x "$appdir/AppRun"
sed 's|^Exec=.*|Exec=AppRun|' "$root/packaging/linux/branches.desktop" > "$appdir/branches.desktop"
cp "$root/packaging/icons/app-256.png" "$appdir/branches.png"

ARCH=x86_64 "$tool" "$appdir" "$root/artifacts/Branches-x86_64.AppImage"
echo "Готово: $root/artifacts/Branches-x86_64.AppImage"
