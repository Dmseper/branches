# Project Files Implementation Plan

Approved specification: the user-supplied plan in this chat (2026-11-16).

Goal: a lightweight Files tool window showing the real project folder, lazy directory expansion, filename search and working-copy previews.

Constraints: no dependencies; native and WSL Git ignore semantics; hidden .git; retain tracked descendants of ignored directories; cancellation and bounded preview reads; five locales; preserve existing changes.

- [x] Task 1: filesystem/ignore service and stdin Git runner; integration tests.
- [x] Task 2: lazy visible-row tree/search view model; cancellation and refresh tests.
- [x] Task 3: working-copy mode in the existing preview; content and window reuse tests.
- [x] Task 4: Files tool window, keyboard interaction and refresh integration; headless UI tests.
- [x] Task 5: translations, README updates, full suite, review and Release size comparison.

Defaults: substring filename matching, 250 ms debounce, no directory-link traversal, cached state only for the selected project; show-ignored preference persists. Refresh only loaded folders on opening, activation, F5 and Git operations; no periodic full scans.

## Verification

- Build: successful; existing xUnit platform-attribute analyzer warnings remain unchanged.
- Full xUnit in-process suite: 1377 total, 1324 passed, 53 platform/environment skips, 0 errors or failures.
- New panel visually checked from headless rendering; virtualized 1000-file fixture, keyboard search/navigation and working-copy preview verified.
- Independent read-only review completed; all four reported correctness issues fixed with regression coverage.
- Linux x64, self-contained single-file ReadyToRun publish: 154714400 → 154944800 bytes; +230400 bytes (225 KiB, 0.1489%). No package references added.
