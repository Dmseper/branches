# Rebuild icons for all platforms from packaging/icons/app-source.png.
# Requires Python 3 and Pillow: python -m pip install Pillow.
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'make-icon.py'

if (Get-Command py -ErrorAction SilentlyContinue) {
    & py -3 $script
} elseif (Get-Command python3 -ErrorAction SilentlyContinue) {
    & python3 $script
} elseif (Get-Command python -ErrorAction SilentlyContinue) {
    & python $script
} else {
    throw 'Install Python 3 and Pillow, then run this script again.'
}

if ($LASTEXITCODE -ne 0) {
    throw "Icon generation failed (exit code $LASTEXITCODE)."
}
