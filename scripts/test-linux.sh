#!/usr/bin/env bash
# Run tests on Linux. From Windows, run in WSL: wsl -d Ubuntu -- bash scripts/test-linux.sh
# Copy the working tree to ~/branches-linux (excluding bin, obj, .git) so the build uses the Linux file system.
set -euo pipefail

source_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
target="$HOME/branches-linux"
dotnet="${DOTNET:-$HOME/.dotnet/dotnet}"
command -v "$dotnet" >/dev/null 2>&1 || dotnet=dotnet

rm -rf "$target"
mkdir -p "$target"
tar -C "$source_dir" --exclude=./.git --exclude=bin --exclude=obj --exclude=./.dotnet-sdk --exclude=./artifacts -cf - . | tar -C "$target" -xf -

cd "$target"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
"$dotnet" test Branches.sln "$@"
