# Branches

**English** · [Русский](README.ru.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [简体中文](README.zh-CN.md)

**A desktop Git client for branches, history, and changes.**

Branches brings a branch tree, commit graph, diff viewer, and commit preparation into a single interface. Work with individual repositories or multi-repository projects, open files in your IDE, and use the built-in terminal.

Windows · macOS · Linux &nbsp; | &nbsp; C# · .NET 10 · Avalonia

[Download](https://github.com/Dmseper/branches/releases) · [Installation](#installation) · [Features](#features) · [Development](#development)

![Branches: branch tree, commit graph, and changed files in the fictional Northstar Shop project](docs/screenshots/readme/main.png)

*The fictional Northstar Shop project shows local and remote branches, merges, a release tag, and details of the selected commit. All names, addresses, and project data are fictional. Screenshots are captured from the application with the interface set to English and are shared across all README translations.*

## Features

### Branches and synchronization

- Local and remote branches, tags, and HEAD in one tree, with `/` grouping, search, favorites, and upstream information.
- Create, check out, rename, and delete branches; create local tracking branches from remote branches.
- Fetch, Pull, Push, and Update with merge or rebase, automatic preservation of local changes through autostash, upstream configuration, and cancellation of network operations.
- Merge, squash merge, rebase, branch comparison, and comparison with the working tree.
- Ahead/behind indicators `↑N ↓M`, missing upstream indicators, and markers for branches checked out in another worktree.
- A quick branch picker that searches branches, actions, and repositories.

### History and change review

- A commit graph with branch, tag, and HEAD labels; filters by branch, text, author, date, and path; navigation to a revision.
- Changed files as a tree or a flat list, parent selection for merge commits, and combined changes from multiple commits.
- Side-by-side and unified diff views with syntax and word-level highlighting, whitespace display and filtering, and full-file context.
- File history, file contents at a selected revision, and opening files in an IDE at the relevant line. Preview windows can be reused or opened separately.
- Cherry-pick, revert, reset, branch and tag creation from a commit, patch export, and links to commits on GitHub, GitLab, Bitbucket, or Azure DevOps.
- History editing: Undo Commit, message editing, fixup, squash, drop, and interactive rebase.

- Image previews for JPG/JPEG, PNG, WebP, BMP and GIF: before/after comparison, zoom, transparency and revision file viewing. Animated images show their first frame; limits are 20 MiB and 16 million pixels per image. Shelf previews and Git LFS downloads are not supported.

![Side-by-side diff of ProductFilter.cs showing price and availability filters](docs/screenshots/readme/diff.png)

*Compare two versions of a file with line numbers and highlighted additions, deletions, and changed words.*

### Commits, stash, and conflicts

- A Commit panel with file and diff-hunk selection, Amend, recent messages, and Commit and Push.
- Roll back changes, delete selected untracked files with confirmation, and add files to `.gitignore`.
- Stash all or selected changes, with Apply, Pop, Drop, and branch creation from a stash.
- A local Shelf for storing patches and moving changes between branches.
- A banner for an unfinished merge, rebase, cherry-pick, or revert, with conflicting files and actions to continue, skip, or abort.
- A three-way merge editor with Yours, Result, and Theirs panes: accept one or both sides, or edit the result manually.

![Commit panel with selected changes and a message about shipping calculation](docs/screenshots/readme/commit.png)

*Prepare a commit by selecting changed and new files, writing a message, and choosing Commit or Commit and Push.*

### Projects and workspace

- Multiple repositories in one project, with nested repository discovery, `.idea/vcs.xml` mappings, a shared log, and repository filtering.
- Coordinated branch operations, Update, Fetch, and Push across project repositories, with a result for each repository.
- Integration with IntelliJ-family IDEs, VS Code, Cursor, Visual Studio, Notepad++, and custom commands. Configure defaults globally or per repository.
- WSL repository support through Git inside the distribution, with VS Code opening files through WSL Remote.
- The built-in terminal opens new tabs in the selected project root. Use the arrow next to `+` to choose a nested repository. Tabs show the shell and folder name, for example `bash-robert`. When the terminal is split, select a pane and use the `×` next to the split buttons to close it. Repositories can also open in an external terminal or file manager.
- Select code in a commit diff, working-copy diff, or the Files panel and add it to Notes. Lists preserve file paths and line numbers. Rename, archive, or delete lists in the Notes panel, or copy or save them as Markdown.
- The Files panel shows a project tree with folders first, filename search, and a toggle for ignored files. Double-click or press Enter to open a file in the workspace. The preview button and file context menu can open a separate window. Ctrl/Cmd+F focuses search and Ctrl/Cmd+C copies selected text. Click in a working-copy text file or its working side in the diff to edit it in place. The diff updates while you type and edits are saved to disk after a 200 ms pause.
- A dark theme, six accent colors, compact density, and motion settings.
- English, Russian, German, Spanish, and Chinese interfaces, with configurable keyboard shortcuts.
- On Windows, a system tray icon, activation of the existing window on a second launch, and minimized startup through `Branches.exe --tray`.

Force Checkout, Hard Reset, forced branch deletion, and force push require explicit confirmation. Force push uses `--force-with-lease`. If restoring changes after autostash causes a conflict, the stash is kept and the application reports the problem.

## Installation

Download packages from [GitHub Releases](https://github.com/Dmseper/branches/releases). Access to the repository is required to download releases while it is private. Packages include the .NET runtime, so a separate .NET installation is not required to run the application.

Local repositories require **Git in `PATH`**. WSL paths such as `\\wsl.localhost\Ubuntu\…` require WSL and Git inside the corresponding distribution. Configure remote repository authentication in Git beforehand: the application does not display interactive password prompts.

| Platform | Package | Getting started |
| --- | --- | --- |
| Windows x64 | `Branches-win-x64-setup.exe` | Installer with shortcuts and optional startup configuration |
| Windows x64, portable | `Branches-win-x64-portable.zip` | Extract and run `Branches.exe` |
| Linux x64 | `Branches-linux-x64.tar.gz` | Extract and run `Branches/Branches.App` |
| Linux x64, AppImage | `Branches-x86_64.AppImage` | Make the file executable and run it |
| macOS, Apple Silicon | `Branches-macos-arm64.zip` | Extract `Branches.app` and move it to Applications |
| macOS, Intel | `Branches-macos-x64.zip` | Extract `Branches.app` and move it to Applications |

**Windows.** The default installation is per user and requires no administrator rights, using `%LOCALAPPDATA%\Programs\Branches`. Installation for all users is a separate option. Closing the window minimizes the application to the tray when that setting is enabled; choose Exit from the tray menu to quit.

**Linux.** The X11 libraries `libice6` and `libsm6` are required; on Debian/Ubuntu, run `sudo apt install libice6 libsm6`. The archive includes `Branches/install.sh` to add the application to the desktop menu. For AppImage, run `chmod +x Branches-x86_64.AppImage`. Install a CJK font package such as `fonts-noto-cjk` to use the Chinese interface.

**macOS.** The application is not signed with an Apple Developer ID certificate. See the [macOS README](packaging/macos/README-macOS.txt), also included in the archive, for first-launch and local signing instructions.

## Getting started

1. Add a Git repository folder or a parent folder containing multiple repositories.
2. Select a branch in the tree to filter the log. Select a commit to view its changed files and details.
3. Open a changed file to review its diff, or use the Commit panel to prepare your own changes.
4. Run Fetch, Update, or Push from the toolbar or branch menu.

### Main keyboard shortcuts

| Action | Windows / Linux |
| --- | --- |
| Search project files and folders | `Ctrl+F` |
| Refresh repository state | `F5` |
| Update: fetch and integrate changes | `Ctrl+T` |
| Open the Commit panel | `Ctrl+K` |
| Push the current branch | `Ctrl+Shift+K` |
| Quick branch picker | <code>Ctrl+Shift+&#96;</code> |
| Create a branch | `Ctrl+Shift+N` |
| Show or hide the terminal | `Alt+F12` |
| Create a terminal tab | `Ctrl+Shift+T` |
| Close the active terminal pane | `Ctrl+Shift+W` |
| Next / previous change in a diff | `F7` / `Shift+F7` |

On macOS, shortcuts listed with `Ctrl` use `Cmd`. Customize shortcuts in the `KeyBindings` section of `settings.json`, available from the application settings. An empty string disables a command; invalid or duplicate shortcuts are reported in settings.

## Development

Requires Git and the **.NET 10 SDK**. The SDK version is pinned in [global.json](global.json).
Native Linux builds, including WSL, also need a C compiler (`cc`) with static linking support for the Git process supervisor.

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln --filter 'TestTier!=UiAudit'
```

If the SDK is installed locally in `.dotnet-sdk`, use its executable instead of `dotnet`, for example `.\.dotnet-sdk\dotnet.exe` on Windows.

See the [testing guide](docs/testing.md) for the core run, the full UI audit, and rules for adding tests.

### Updating README screenshots

Demo scenarios are defined in [ReadmeScreenshotTests.cs](tests/Branches.Tests/Screenshots/ReadmeScreenshotTests.cs). They render real application windows through Avalonia Headless, using the English interface and fixed fictional names, history, and file contents.

Linux / macOS:

```sh
BRANCHES_SCREENSHOT_DIR="$PWD/docs/screenshots" dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
```

PowerShell:

```powershell
$env:BRANCHES_SCREENSHOT_DIR = Join-Path $PWD 'docs/screenshots'
dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
Remove-Item Env:BRANCHES_SCREENSHOT_DIR
```

Screenshots are saved to `docs/screenshots/readme/`. Without `BRANCHES_SCREENSHOT_DIR`, the scenario does not write image files.

### Building packages

Run the build script in PowerShell 7. Archive packaging requires Python 3.

```powershell
./scripts/publish.ps1                     # all target platforms
./scripts/publish.ps1 -Runtime linux-x64   # a single platform
```

Packages are written to `artifacts/`. Builds include the runtime and use ReadyToRun. The Windows installer requires Inno Setup 6; set `ISCC` to provide a custom path to `ISCC.exe`. AppImage is built separately through `scripts/package-appimage.sh` when `appimagetool` is available. CI creates the installer and AppImage automatically and applies an ad-hoc signature to macOS packages on a macOS runner.

### Interface translations

Interface dictionaries live in `src/Branches.App/Localization/Locales/`: `ru`, `en`, `de`, `es`, and `zh`. Code uses `L.T(...)`, `L.Plural(...)`, and `{l:T ...}` in XAML.

Add each new string to all five dictionaries with matching keys and placeholders. Plural forms use `_one`, `_few`, `_many`, and `_other` suffixes. `TranslationTableTests` checks dictionary completeness, placeholders, and the absence of hardcoded Russian text in application code.

### Documentation translations

[README.md](README.md) is the primary English document. Full translations are maintained in [Russian](README.ru.md), [German](README.de.md), [Spanish](README.es.md), and [Simplified Chinese](README.zh-CN.md).

Update all five documents when features or installation and build instructions change. All versions share the English screenshots in `docs/screenshots/readme/`.

### Performance testing

The generator creates a separate test repository. This PowerShell example generates 100,000 commits and 1,000 branches:

```powershell
python scripts/make-perf-repo.py "$env:TEMP/branches-perf/repo" 100000 1000
$env:BRANCHES_PERF_REPO = "$env:TEMP/branches-perf/repo"
dotnet test Branches.sln --filter PerformanceTests --logger 'console;verbosity=detailed'
```

Performance scenarios do not run unless `BRANCHES_PERF_REPO` is set. To run Linux tests from Windows, use `wsl -d Ubuntu -- bash scripts/test-linux.sh`; the WSL distribution needs the .NET 10 SDK.

## Releasing a version

1. Change `Version` in `src/Branches.App/Branches.App.csproj`.
2. Commit and push the changes to `main`.
3. Create and push a tag matching the application version:

```sh
git tag -a v1.0.0 -m "Branches 1.0.0"
git push origin v1.0.0
```

Replace `1.0.0` with the version being released. [GitHub Actions](.github/workflows/ci.yml) checks that the tag matches the application version, runs tests on Windows, Linux, and macOS, builds six packages, and publishes a release with generated release notes and `SHA256SUMS.txt`. A test failure or any failed package build prevents release publication.

Tags with a suffix, such as `v1.1.0-beta.1`, produce a prerelease; the suffix must also appear in `Version`. Pushes to `main` and pull requests run checks without publishing a release. Manual runs are available under Actions → CI → Run workflow.

## Settings and diagnostics

Settings are stored in `Branches/settings.json` and errors in `Branches/log.txt` under the system's `LocalApplicationData` directory.

On Windows, this is `%LOCALAPPDATA%\Branches`; on Linux, it is usually `~/.local/share/Branches`, or the location specified by `XDG_DATA_HOME`. Open the settings file from the application settings window.

Further reading: [design system](docs/design/design-system.md).
