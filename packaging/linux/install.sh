#!/bin/sh
# Add Branches to the current user's applications menu (no sudo): the launcher and icon reference this folder.
set -e
case "$0" in
  */*) script_dir=${0%/*}; script_dir=${script_dir:-/} ;;
  *) script_dir=. ;;
esac
# The sentinel keeps command substitution from stripping newlines in the directory name.
here=$(CDPATH= cd -- "$script_dir" && pwd && printf '.')
here=${here%.}
here=${here%?}
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
icons="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
mkdir -p "$apps" "$icons"
cp "$here/branches.png" "$icons/branches.png"
# Exec uses desktop entry string escapes before interpreting quotes and field codes.
BRANCHES_EXECUTABLE="$here/Branches.App" awk '
  /^Exec=/ {
    path = ENVIRON["BRANCHES_EXECUTABLE"]
    # GIO checks the executable token before reducing %% to a literal percent.
    printf "%s", (index(path, "%") ? "Exec=env -- \"" : "Exec=\"")
    for (i = 1; i <= length(path); i++) {
      character = substr(path, i, 1)
      if (character == "\\") character = "\\\\\\\\"
      else if (character == "\"" || character == "$" || character == "`") character = "\\\\" character
      else if (character == "%") character = "%%"
      else if (character == "\n") character = "\\n"
      else if (character == "\t") character = "\\t"
      else if (character == "\r") character = "\\r"
      printf "%s", character
    }
    print "\""
    next
  }
  { print }
' "$here/branches.desktop" > "$apps/branches.desktop"
chmod +x "$here/Branches.App"
# Avalonia loads libICE and libSM at startup; desktop systems include them, but minimal systems may not.
if command -v ldconfig >/dev/null 2>&1 && ! ldconfig -p | grep -q "libICE.so.6"; then
  echo "Нужны libICE и libSM / libICE and libSM are required: sudo apt install libice6 libsm6"
fi
echo "Branches добавлен в меню приложений / added to the applications menu"
