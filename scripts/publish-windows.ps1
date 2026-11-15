param(
    [string]$Configuration = "Release"
)

# Kept for compatibility: equivalent to publish.ps1 -Runtime win-x64.
& (Join-Path $PSScriptRoot "publish.ps1") -Runtime win-x64 -Configuration $Configuration
