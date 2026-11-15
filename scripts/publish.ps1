param(
    # win-x64, linux-x64, osx-arm64, osx-x64 or all
    [string]$Runtime = "all",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = [IO.Path]::Combine($repoRoot, ".dotnet-sdk", "dotnet.exe")
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }
$project = [IO.Path]::Combine($repoRoot, "src", "Branches.App", "Branches.App.csproj")
$artifacts = [IO.Path]::Combine($repoRoot, "artifacts")
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

# On macOS and Linux, Python 3 is usually named python3; on Windows, python3 may be a Microsoft Store stub.
$python = if ($env:OS -ne "Windows_NT" -and (Get-Command python3 -ErrorAction SilentlyContinue)) { "python3" } else { "python" }

$runtimes = if ($Runtime -eq "all") { @("win-x64", "linux-x64", "osx-arm64", "osx-x64") } else { @($Runtime) }

foreach ($rid in $runtimes) {
    $publishDir = if ($rid -eq "win-x64") { Join-Path $artifacts "Branches-win-x64-portable" } else { [IO.Path]::Combine($artifacts, "publish", $rid) }
    if (Test-Path $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse }

    # On Windows and Linux, produce a single executable: libraries (including native Skia/HarfBuzz/ANGLE) are bundled inside,
    # so users do not have to find the application among two hundred DLLs. On macOS, the contents are already hidden in .app.
    $singleFile = if ($rid -like "osx-*") { "false" } else { "true" }

    # ReadyToRun speeds up startup; cross-compilation for Linux and macOS uses the same crossgen on the build machine.
    & $dotnet publish $project -c $Configuration -r $rid --self-contained true `
        -p:PublishSingleFile=$singleFile -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $rid failed" }

    # Native packages (SkiaSharp, HarfBuzzSharp) include .pdb files totaling tens of megabytes; the application does not need them.
    Get-ChildItem -LiteralPath $publishDir -Filter *.pdb -Recurse | Remove-Item -Force

    switch -Wildcard ($rid) {
        "win-*" {
            Rename-Item -LiteralPath (Join-Path $publishDir "Branches.App.exe") -NewName "Branches.exe"
            $zipPath = Join-Path $artifacts "Branches-win-x64-portable.zip"
            if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath }
            Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath
            Write-Host "Готово: $zipPath"

            # Build the installer when Inno Setup 6 is available (installed in a separate CI step); otherwise only the zip is produced.
            # These variables do not exist on macOS and Linux: skip empty values.
            $innoDirs = @(${env:ProgramFiles(x86)}, $env:ProgramFiles, $(if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA "Programs" })) |
                Where-Object { $_ } | ForEach-Object { [IO.Path]::Combine($_, "Inno Setup 6", "ISCC.exe") }
            $iscc = @($env:ISCC) + @($innoDirs) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
            if (-not $iscc) { $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
            if ($iscc) {
                & $iscc /Q "/DAppVersion=$version" "/DSourceDir=$publishDir" "/DOutputDir=$artifacts" `
                    ([IO.Path]::Combine($repoRoot, "packaging", "windows", "Branches.iss"))
                if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
                Write-Host "Готово: $(Join-Path $artifacts 'Branches-win-x64-setup.exe')"
            } else {
                Write-Warning "Inno Setup 6 не найден (ISCC.exe): установщик не собран, есть только zip."
            }
        }
        "linux-*" {
            & $python (Join-Path $PSScriptRoot "package.py") linux $publishDir $artifacts $version
            if ($LASTEXITCODE -ne 0) { throw "package linux failed" }
        }
        "osx-*" {
            & $python (Join-Path $PSScriptRoot "package.py") macos $publishDir $artifacts $version ($rid -replace "^osx-", "")
            if ($LASTEXITCODE -ne 0) { throw "package macos failed" }
        }
    }
}
