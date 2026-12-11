#!/usr/bin/env bash
# Run tests on Linux. From Windows, run in WSL: wsl -d Ubuntu -- bash scripts/test-linux.sh
# Copy the working tree to a private temporary directory on the Linux file system.
set -euo pipefail

source_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
dotnet="${DOTNET:-$HOME/.dotnet/dotnet}"
command -v "$dotnet" >/dev/null 2>&1 || dotnet=dotnet

target="$(mktemp -d "${TMPDIR:-$HOME}/branches-linux.XXXXXX")"
trap 'rm -rf -- "$target"' EXIT
target="$(cd "$target" && pwd -P)"
excludes=(--exclude=./.git --exclude=bin --exclude=obj --exclude=./.dotnet-sdk --exclude=./artifacts)
source_prefix="${source_dir%/}/"
if [[ "$target" == "$source_prefix"* ]]; then
  excludes+=(--exclude="./${target#"$source_prefix"}")
fi
tar -C "$source_dir" "${excludes[@]}" -cf - . | tar -C "$target" -xf -

cd "$target"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
"$dotnet" test Branches.sln "$@"
