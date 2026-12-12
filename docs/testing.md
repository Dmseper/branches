# Testing Branches

The [test inventory](test-inventory.md) groups every xUnit test method by feature, links to its source, and records which scenarios need a separate environment. Keep new test files in the matching feature directory under `tests/Branches.Tests`.

```mermaid
flowchart TD
    CI[PR, main, tag or manual run] --> CORE[Core suite on Windows, Linux and macOS]
    CORE --> PACKAGE[Build packages]
    PACKAGE -->|Release tag| RELEASE[Publish release]
    LOCAL[Local UI audit] --> MATRIX[UI scenarios and screenshots]
    MATRIX --> CHECK[Validate the screenshot matrix]
```

The **core suite** covers unit tests, real Git operations, filesystem and recovery regressions, and headless UI interactions. Six main-window smoke cases exercise all three left-panel modes in normal and compact density at 760×480, with all five languages represented across the cases. Platform-specific tests run where their prerequisites are available.

## Local UI audit

Run `python3 scripts/test-ui.py` from the repository root after changing views, layout, localization or design tokens. On Windows, use `py -3 scripts/test-ui.py`. The command runs the **UiAudit** cases and the six core main-window scenarios needed to complete the screenshot matrix. It saves screenshots and `ui.trx` under a fresh `artifacts/ui-audit/run-*` directory, then checks the required PNG files and their signatures. Inspect the affected views visually. Use `--no-restore` if dependencies are already restored.

GitHub Actions runs the following **core** command on each OS. Packaging starts after all three jobs pass. The full screenshot matrix runs locally. An unfiltered test run still exercises both suites.

```sh
dotnet test Branches.sln --configuration Release --filter 'TestTier!=UiAudit'
```

For a focused run, filter by the test class or method under change. Use the [performance fixture](maintenance.md#performance-testing) for scale and latency checks. Use a real desktop, Windows with WSL, or the packaged app for behavior that headless tests and hosted runners cannot exercise. See the [design system](design/design-system.md#regression-protection) for the visual checks.

## Update the test inventory

From the repository root on Linux, capture both suites on the same revision and regenerate the method tables. The script preserves the introductory coverage notes.

```sh
dotnet test Branches.sln -c Release --filter 'TestTier!=UiAudit' --results-directory artifacts/test-results --logger 'trx;LogFileName=core.trx'
BRANCHES_SCREENSHOT_DIR="$PWD/artifacts/ui-audit" dotnet test Branches.sln -c Release --results-directory artifacts/test-results --logger 'trx;LogFileName=full.trx'
python3 scripts/update-test-inventory.py artifacts/test-results/core.trx artifacts/test-results/full.trx
```

## Rules for adding and reviewing tests

1. **Name the failure the test catches.** In the PR, describe the user-visible behavior or state, the plausible bug, and the assertion that catches it. For a fix, run the same case before and after where feasible. Check that the original failure is the bug being fixed.
2. **Search for existing coverage first.** Extend a nearby test when it drives the same path and can assert the new outcome. Add another case when it exercises a different boundary, platform behavior, failure mode, or outcome. Parameterize cases that share setup and assertions. Each dimension in a matrix needs a reason to exist.
3. **Use the smallest layer that can reproduce the failure.** Test parsing and pure logic directly, use the real Avalonia window for layout and interaction, and use disposable real repositories for Git behavior. Test through the public operation for checkout, reset, stash, index changes, rollback, and recovery. Assert relevant persisted effects such as file bytes, HEAD, and index contents.
4. **Keep fixtures deterministic.** Reuse shared setup such as `TestGit`. Isolate repository configuration and environment, use fixed input, and wait for observable state with a bounded timeout. A recurring intermittent failure needs a reproduction and a fixture fix. Skips are for unavailable prerequisites.
5. **Keep behavioral regressions in the core suite.** Reserve `[Trait("TestTier", "UiAudit")]` for broad UI combinations and standalone screenshot generation. Keep focused UI checks for meaningful interactions and layout boundaries in the core. A screenshot file alone establishes that a render was captured. Use assertions for geometry and interaction contracts.
6. **Preserve coverage when removing a test.** Identify the remaining assertion and verify that it catches the same failure. Keep separate cases when Git routes, filesystem semantics, or interrupted write phases differ. Use runner timings and repeated failures to choose the next cleanup.
