#!/bin/sh
# Add Branches to the current user's applications menu (no sudo): the launcher and icon reference this folder.
set -e
here="$(cd "$(dirname "$0")" && pwd)"
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
icons="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
mkdir -p "$apps" "$icons"
cp "$here/branches.png" "$icons/branches.png"
sed "s|^Exec=.*|Exec=\"$here/Branches.App\"|" "$here/branches.desktop" > "$apps/branches.desktop"
chmod +x "$here/Branches.App"
# Avalonia loads libICE and libSM at startup; desktop systems include them, but minimal systems may not.
if command -v ldconfig >/dev/null 2>&1 && ! ldconfig -p | grep -q "libICE.so.6"; then
  echo "Нужны libICE и libSM / libICE and libSM are required: sudo apt install libice6 libsm6"
fi
echo "Branches добавлен в меню приложений / added to the applications menu"
