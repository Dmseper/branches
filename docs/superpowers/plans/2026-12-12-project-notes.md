# Project Notes Implementation Plan

**Goal** — Capture free text and code in the same project-labelled lists.
**Architecture** — Keep one shared history. Persist optional project metadata per list, project the active or archived collection into grouped sidebar rows and reuse QuestionsPanel for editing.
**Tech stack** — .NET 10, Avalonia, CommunityToolkit, xUnit.
**Spec** — [Approved project notes](../specs/2026-12-12-project-notes-design.md).

## Global constraints

Use the existing store and revision checks. Keep legacy JSON readable. Preserve all five locales. Work in this session without subagents, separately from the 2.2.1 release.

## Review focus

- Old JSON without a root remains unassigned.
- Same-name directories remain separate.
- An open preview keeps its source project.
- Empty drafts do not create files.
- Selection and keyboard navigation survive grouping.

## Tasks

- [x] Extend Workspace/QuestionHistoryTests with a free-text Markdown regression. Run the focused suite against current code.
- [x] Extend QuestionHistoryStore and QuestionListViewModel with optional root and name, conditional Markdown and assignment. Check reload, archive and stale writes.
- [x] Implement project grouping in QuestionHistoryViewModel. Check five-item cutoff, expansion, identical folder names and selection by list identity.
- [x] Wire MainWindow and FilePreviewWindows to the source project. Add scoped creation and a multiline draft in QuestionsPanel, group controls in MainWindow.axaml and translations in Localization/Locales.
- [x] Exercise typing, cancel, mixed content, assignment, archive and navigation with headless tests. Inspect snapshots at both widths. Run Release core and full suites, update inventory and localized documentation. Keep the feature outside the release tag.

## Verification

- The mixed Markdown regression initially counted four fences instead of two. Text entries now skip the code block.
- The first keyboard check exposed a lost sidebar highlight after reopening a group. Selection now follows the visible list by identity.
- The display name is “Заметки и ревью” in Russian, with matching translations in the other four locales. The compact selector puts the project on the second line.
- Linux Release passed 1,840 core cases and 2,182 full cases. Both runs skipped 62 cases. The UI matrix included 302 required images and all 20 README illustrations matched the focused capture.
