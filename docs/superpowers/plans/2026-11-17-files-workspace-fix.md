# Files workspace correction — 2026-11-17

User corrections supersede the earlier detached-preview default.

- [x] Match existing tree design: shared row height (28/24 DIP), 16 DIP icons, vector chevrons, centered content, token-based indentation and aligned secondary paths. Preserve virtualization and live density changes.
- [x] Replace commit history and changed-file details with the current file preview while Files mode is active. Keep file navigation on the left. Restore history/layout when switching modes and clear preview on project changes.
- [x] Reuse a single file content control in the main workspace and detached windows. Explicit new-window actions always open an independent window, without entering the shared history-preview reuse slot.
- [x] Keep folders first and names sorted without regard to case. Merge streaming filename-search batches in sorted order; break filename ties by relative path.
- [x] Update all five locales and README descriptions. Run regression, layout, density and complete test coverage; publish and replace installed executable with a verified copy.

Validation: 1399 tests total; 1346 passed, 53 conditional/platform skips, 0 errors or failures. Geometry coverage includes normal/compact modes, 100/125/150/200% scaling, 180/400/1100 DIP widths and density changes on an existing view. Headless Skia screenshots were inspected. Independent review findings on detached-window independence and case-insensitive search ties were reproduced and fixed.

Installation: `/home/dmseper/applications/branches/Branches.App`, 154996000 bytes; verified SHA-256 matches publication. Settings hash unchanged; previous executable backed up. Screenshots remain in `artifacts/project-files-design/final/`.
