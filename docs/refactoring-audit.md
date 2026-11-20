# Branches refactoring audit

The refactoring separates decisions from UI state changes, filesystem access, and Git execution. The existing Avalonia application remains the entry point and composes its models and services at startup.

## Subsystem boundaries

| Subsystem | State and decisions | Side effects |
| --- | --- | --- |
| Terminal | `TerminalPanelViewModel` owns tabs, splits, the selected pane, and terminal preferences. `TerminalLaunchResolver` builds a launch description. | Profile discovery and the directory probe query the host. `TerminalPaneView` starts and disposes the terminal control and forwards process exit to the UI thread. |
| IDE integration | `EditorService` owns the detected IDE cache and uses per-repository settings. `IdeCommandBuilder` turns the selected editor and open request into arguments. | `IdeDetector` probes the host through `IIdeEnvironment`. `IdeLauncher` launches through `IProcessStarter`. Setting changes use the existing persistence callback. |
| File and diff previews | `FilePreviewWindows` owns the preview window policy. File, diff, and image view models own loading state, selection, and the lifetime of their current result. | Git preview readers and `ProjectFilesService` read contents. `ImagePreviewService` decodes images into disposable preview objects. |
| Settings and appearance | `AppSettings` holds preferences and the main window coordinates updates. `JsonSettingsService` normalizes loaded settings and serializes writes per instance. | The settings service reads JSON and replaces it through a temporary file. `ThemeService` applies preferences to Avalonia resources. |
| Platform adapters | `RepositoryLocation` parses native and WSL paths. `WslHealth` maintains availability and per-distribution gates. | `NativeGitRunner` and `WslGitRunner` delegate process execution, cancellation, and output limits to `ProcessRunner`. |
| Localization | `L` owns the current language, dictionary cache, fallback, and plural rules. | Localization reads embedded resources and applies UI culture during application startup. `TExtension` supplies strings to XAML. |

## Reproduced issues for follow-up

These behaviors were reproduced against the pre-refactor build.

1. **Settings with a non-object JSON root can prevent startup.** Pass a temporary settings file containing `[]` to `JsonSettingsService.ReadLanguage` or `ReadAppearance`. Both throw `InvalidOperationException` when reading a property from the array. The desktop startup path invokes both readers before creating its main window.
2. **A malformed Git status record can throw during parsing.** Call `GitService.ParseStatus("1 X N... 100644 100644 100644 hH hI file.txt\0")`. The field count passes, then reading the second status character throws `IndexOutOfRangeException`. Ordinary Git output supplies both status characters.
3. **Multi-ref history filters can share a refresh signature.** The sequences `["refs/heads/a,refs/heads/b", "refs/heads/c"]` and `["refs/heads/a", "refs/heads/b,refs/heads/c"]` produce the same signature. Both comma-containing ref names pass `git check-ref-format`. When the second sequence replaces the first through `SetBranchFilter`, the debounce check can skip the reload. The main window currently supplies one ref per branch filter.

## Verification

The Linux suite passed with 1,373 passing tests and 53 skips before the refactoring. Afterward, it passed with 1,374 passing tests and the same 53 skips. Windows, macOS, and WSL execution were outside this run.

Both performance tests passed before and after against the same synthetic repository with 100,000 mainline commits, side branches, and 1,000 branch refs. Each column records one run of the existing benchmark.

| Measurement | Before | After |
| --- | ---: | ---: |
| Open repository and construct branch tree | 114 ms | 126 ms |
| Display the first 1,000 history rows | 342 ms | 362 ms |
| Median of 20 history page loads | 366 ms | 333.5 ms |
| Search history by commit text | 359 ms | 365 ms |
| Navigate to a loaded commit by hash | 3 ms | 3 ms |
| Managed memory after loading 21,000 rows | 27 MB | 27 MB |
