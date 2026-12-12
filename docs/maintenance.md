# Maintaining Branches

Start with the [source build](../README.md#development), [testing guide](testing.md) and [design system](design/design-system.md). The [application map](application-map.md) links each workspace to its views, models and services.

## README screenshots

Run the following from the repository root. The [capture test](../tests/Branches.Tests/Screenshots/ReadmeScreenshotTests.cs) opens Avalonia windows with a fictional shop repository. It selects a commit, stages a review question in the Notes panel and shows a separate set of pending changes. It uses in-memory settings. Install a CJK font such as `fonts-noto-cjk` on Linux before capturing Chinese text.

```sh
BRANCHES_SCREENSHOT_DIR="$PWD/docs/screenshots" dotnet test tests/Branches.Tests/Branches.Tests.csproj -c Release --filter FullyQualifiedName~ReadmeScreenshotTests
```

PowerShell 7

```powershell
$env:BRANCHES_SCREENSHOT_DIR = Join-Path $PWD 'docs/screenshots'
dotnet test tests/Branches.Tests/Branches.Tests.csproj -c Release --filter FullyQualifiedName~ReadmeScreenshotTests
Remove-Item Env:BRANCHES_SCREENSHOT_DIR
```

Without the environment variable the test returns without writing files. Check all four views in each language for clipping, missing glyphs and legibility. English uses [readme/](screenshots/readme/). Russian, German, Spanish and Simplified Chinese use its `ru`, `de`, `es` and `zh` subdirectories. Keep the five root guides in sync. Only commit these README images from the screenshot suite.

## Translations

Update the five [UI dictionaries](../src/Branches.App/Localization/Locales/) together. Keep keys and placeholders aligned. Use `L.T` and `L.Plural` in C# and `{l:T ...}` in XAML. Check plural endings (`_one`, `_few`, `_many`, `_other`) with `dotnet test Branches.sln --filter TranslationTableTests`.

## Performance testing

Use a fresh directory for synthetic data. This PowerShell example creates 100,000 commits and 1,000 branches. The performance tests skip when the variable is unset.

```powershell
$env:BRANCHES_PERF_REPO = Join-Path ([IO.Path]::GetTempPath()) "branches-perf/repo"
python scripts/make-perf-repo.py $env:BRANCHES_PERF_REPO 100000 1000
dotnet test Branches.sln --filter PerformanceTests --logger 'console;verbosity=detailed'
```

## Packages and releases

Run `./scripts/publish.ps1` in PowerShell 7 with Python 3. Add `-Runtime linux-x64` for a single target. Look in `artifacts/` for the output. The Windows installer needs Inno Setup 6 (`ISCC` can point to `ISCC.exe`). To build the AppImage from the Linux archive, run `bash scripts/package-appimage.sh` with `appimagetool` available.

Write bilingual release notes in `docs/releases/v<Version>.md`. CI falls back to generated notes if the file is absent.

For a release, set `Version` in the [project file](../src/Branches.App/Branches.App.csproj), merge the change into main and push an annotated tag named `v<Version>` on that commit. Include the same prerelease suffix in both places. [CI](../.github/workflows/ci.yml) checks the version, runs the [smoke tests](testing.md#ci-and-local-checks) and builds packages independently on each platform. Once all three platforms pass, CI publishes the release with checksums. The macOS job applies an ad hoc signature. Branch pushes and pull requests do not publish releases.

## Local data

Branches uses the system's LocalApplicationData directory. The Branches folder contains `settings.json`, `log.txt` and the `questions/` directory for notes. Typical locations are `%LOCALAPPDATA%\Branches` on Windows and `~/.local/share/Branches` on Linux, where `XDG_DATA_HOME` can override the base directory. Open the settings file from the settings window. Under `KeyBindings`, an empty string disables a shortcut.
