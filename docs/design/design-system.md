# Branches design system

Version 1, updated 2026-11-15. Required specification for XAML, templates, and interfaces constructed in C#.
Scoped exceptions: [geometry-exceptions.json](geometry-exceptions.json).

## Foundations

Retain dark surfaces, Inter, a monospace font for code, the existing navigation, and six accent colors.
The unit of measurement is **DIP**, not a physical pixel. The supported main-window minimum is **760 × 480 DIP**.
At 200% scaling, this requires a client area of at least 1520 × 960 physical pixels.

Sources of truth:

- `Styles/Tokens.axaml`: colors, brushes, typography, dimensions, spacing, shadows, and timing.
- `Styles/Controls.axaml`: standard controls and their states over Fluent.
- `Styles/Components.axaml`: text roles, cards, headers, actions, statuses, and avatars.
- `Styles/ChangedFiles.axaml` defines the changed-file tree template for commit details and comparisons.
- `Styles/CodeText.axaml` defines code text and line numbers locally in file and diff views.
- `Styles/ThemePalette.cs`: graph, repository, and syntax palettes for custom drawing.
- `Styles/DesignResources.cs`: access to the same resources and live bindings for C# controls.

New literal visual values outside these foundations are not allowed. An allowed number is not automatically
appropriate for a component: choose the semantic role first, then its token. For example, `ControlHeight` applies
to an input, while `EditableRowHeight` applies to the whole row containing that input.

## Spacing and density

The base step is 4; the micro step is 2. Use 6 between an icon and its label and in toolbar utility areas.
Scale: **0, 2, 4, 6, 8, 12, 16, 20, 24, 32, 40, 48, 64**.

| Role | Token | Normal | Compact |
|---|---|---:|---:|
| Button / single-line input | `ControlHeight` | 32 | 28 |
| Icon button | `IconButtonSize` | 32 × 32 | 28 × 28 |
| List / tree row | `RowHeight` | 28 | 24 |
| Row with an inline input | `EditableRowHeight` | 40 | 36 |
| Segmented control | `SegmentHeight` | 32 | 28 |
| Panel inset | `PanelPadding` | 12 | 8 |
| Dialog inset | `DialogPadding` | 24 | 20 |
| Standard button, horizontal/vertical | `ButtonPadding` | 12 / 4 | 8 / 2 |
| Input / ghost button, horizontal/vertical | `InputPadding` / `GhostPadding` | 8 / 4 | 8 / 2 |
| List item, horizontal/vertical | `ListItemPadding` | 8 / 4 | 8 / 2 |
| Menu item, horizontal/vertical | `MenuItemPadding` | 12 / 4 | 12 / 2 |

Row height includes padding. Do not add the inner template height a second time.
Multiline content may increase the row height; code lists use a separate line height of 20.

| Relationship | Value |
|---|---:|
| Icon and label | 6 |
| Adjacent actions | 8 |
| Related groups | 12 |
| Sections | 16 |
| Wrapped actions | 8 horizontally and vertically |

`GapLeft…`, `GapTop…`, `GapRight…`, and `GapBottom…` are directional variants of semantic gaps.
`ToolbarPadding`, `BannerPadding`, `CodeCellPadding`, and `CaptionButtonsMargin` describe specific roles.
Use `DynamicResource` for dynamic density metrics in XAML and `DesignResources.Bind` in C#.
Changing density updates controls that are already open.

## Typography, geometry, and motion

| Role | Size / line height |
|---|---:|
| Caption | 11 / 16 |
| Small | 12 / 16 |
| Body | 13 / 20 |
| Title | 15 / 20 |
| Heading | 18 / 24 |
| Code | 12 / 20 |

Text sizes do not change with density. The terminal retains its user-selected size of **8–32**;
the emulator calculates character metrics, and its value is not rounded to the UI scale.

- Radii: chips use 4, controls 6, and panels 10; circular markers use a named radius for their size.
- Icons use 16, small icons 12, and source geometry 24 × 24. The rail has a dedicated 18-size icon and a 36-size hit area.
- The rail is 52 wide: a 36-size hit area and 8-size margins on each side. The leading repository icon also uses 18;
  button leading edges and navigation icon axes align. macOS reserves separate space for native window controls.
- Compact utility actions, such as closing a tab, have a minimum size of 24. They must not inherit an arbitrary height of 18.
- A panel splitter occupies 6. The visible thin line and the draggable hit area are separate roles.
- Keyboard focus uses an inner border of 2 without changing outer geometry.
  Draw it through `FocusAdorner`: neither template border thickness nor button dimensions change on focus.
- Durations are 120 / 180 / 260 ms through `MotionFast` / `MotionBase` / `MotionSlow`. Reduced motion disables motion styles.

## Colors and states

Surfaces: `Base`, `Surface`, `Elevated`, and `Inset`. Text: primary, secondary, and tertiary.
The accent identifies the primary action and selection. Success, Warning, and Danger convey status.
Colors for added, modified, deleted, renamed, and untracked files are independent of the accent
and consistent across trees, Commit, Compare, and change previews.

Buttons have explicit `primary`, standard secondary, `ghost`/`flat`, `danger`, and `icon` variants.
`IsDefault` controls Enter behavior, not visual appearance. Destructive confirmations use `danger`,
disable the default action, and initially focus Cancel. `ChoiceDialog` supports an optional `danger` action for a specific destructive choice.

Verify controls in default, hover, pressed, focus, disabled, and applicable checked/selected states.
Meaningful text, including button labels and placeholders, must have contrast of **at least 4.5:1**.
Meaningful icons and focus indicators require **at least 3:1**. Decorative details and unavailable actions are excluded.
Evaluate translucent backgrounds after compositing them over their surface.

`ThemeService.ForegroundOn` selects white, dark, or black text based on actual contrast.
`ContrastForeground` applies the same rule to colored repository labels and avatars. Checked/indeterminate glyphs
follow the selected accent foreground in all active states. Obsolete brush aliases have been removed: new code uses the canonical role.

Normative references: [text](https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html)
and [meaningful non-text elements](https://www.w3.org/WAI/WCAG22/Understanding/non-text-contrast.html).
These checks do not constitute a claim of full application accessibility certification.

## Layout and overflow

- Dialog actions appear at the bottom: Cancel on the left, primary action on the right. `WrapPanel.actions` wraps actions without losing labels.
  `ItemSpacing` and `LineSpacing` separate actions; do not add trailing spacing after the final button.
- Toolbars wrap actions. The terminal tab list has its own horizontal scrolling.
- Banners occupy a separate row. Their combined viewport is limited to 35% of client height and scrolls.
- The terminal recalculates its height as available space changes, including when banners appear, without overwriting the saved preference.
- Commit details occupy at most 45% of their card height, retaining upper limits of 280 / 220 for a single commit / range.
- When Commit or Stash does not fit vertically, scroll the container with a minimum working area of 320.
  Trees inside it receive a finite height, retaining their own scrolling and virtualization.
- The terminal split tree calculates its minimum size recursively from children and splitters. If it overflows, scroll the entire tree.
  Each pane requires at least 200 DIP of width; its minimum height includes notifications and three terminal-font lines.
  Relayout preserves processes, buffers, and split ratios.
- Main-window chrome width is calculated from the rail, margins, and visible splitters. At minimum window width,
  the log minimum is limited to the space left after the side panels: cards stay inside the client area.
- Commit-message history appears in the editor's top-right corner through `InnerRightContent`, only when history exists.
  A separate area inside the input prevents text and the caret from overlapping the icon.
- Branch-widget levels scroll horizontally together in a width-constrained popup. Each list scrolls vertically within its own panel.
- Code scrolls horizontally. Paths and secondary names may be shortened when their full values remain accessible.

Negative margins must not be used to compensate for content layout. Graph coordinates, icon paths, relative Grid
columns, and space-allocation formulas are algorithmic geometry, not spacing-scale values.

## Regression protection

`DesignSourceTests` parses XAML, including setters and shadows, and checks C# typography and insets.
Arbitrary control dimensions are not allowed. Initial dimensions of individual windows and content limits
are listed explicitly in `geometry-exceptions.json`: element path, property, value, and reason. Removing or
changing an exception requires updating its entry; whole-file exceptions are not allowed.

The automated matrix covers each view at both densities. Fixed-size windows use their default size.
Resizable windows and hosted controls also run at their minimum test size. Shared components cover
6 accents, 2 densities and 4 scales, and the main window covers 5 sizes, 5 languages, 2 densities and 3 left-panel modes.
Screenshots complement geometry assertions.
The [testing guide](../testing.md) describes when CI runs the full matrix. In that run, CI verifies the matrix against the current view list with `scripts/check-ui-artifacts.py` and stores the screenshots separately for each operating system.

`UiAlignmentTests` checks navigation axes, panel edges, splitters, dialog insets, focus geometry, and commit-message history.
`TerminalUiTests` checks terminal alignment and split layout; `DesignMenuTests` and `ContextMenuInteractionTests`
check popup geometry, action targets, and selection preservation.

To generate the matrix, set `BRANCHES_SCREENSHOT_DIR` to `artifacts/ui-audit` and run these commands from the repository root:

```text
dotnet test Branches.sln --configuration Release
python scripts/check-ui-artifacts.py artifacts/ui-audit
```

Generated screenshots are verification artifacts, not checked-in baselines. Keep only the localized README images
in `docs/screenshots/readme/`; regenerate them through `ReadmeScreenshotTests` as described in the [maintenance guide](../maintenance.md#readme-screenshots).
Headless tests establish geometry and action reachability. Native caption hit testing, traffic lights, tray menus,
popup placement, and live terminal processes and buffers also require interactive checks on the corresponding platform.

Before changing a token manually, check every role in which it is used. After changing a screen's structure,
run its focused tests and the applicable matrix; after a complete migration, run the full suite.

## Popup menus

Project selection, ContextMenu, MenuFlyout, the branch widget and its submenus, ComboBox, and AutoCompleteBox suggestions
use `ElevatedBrush`, a `BorderDefaultBrush` border, `RadiusLg` (10), and the outer `MenuPanelPadding` inset (4).
Nested lists are transparent: separate gray or yellow-tinted backgrounds are not allowed.

Single-line actions use `RowHeight` (28 / 24), `MenuItemPadding` (12,4 / 12,2), `RadiusMd` (6),
and Body text with a line height of 20. Multiline project entries grow to fit their content.
Neutral hover / pressed states use `HoverBrush` / `PressedBrush`; the selected project uses `SelectionBrush`.
Changing the accent does not give hover a separate accent color.

Object context menus open only when an appropriate object is selected. Branch folders and sections do not receive
branch-action menus; file directories do not receive file-action menus. A Commit folder represents its files and
retains group actions. Menus containing only separators do not open. Background tree refresh preserves selected
rows by stable key; checkbox state and row selection are independent.

Adjacent rows have no additional Spacing. A separator is a 1-size line with `MenuSeparatorMargin` (12,4);
its leading edge aligns with the label of an item without an icon. Branch-widget separators do not occupy a full row.
Icons and hierarchy indicators occupy their own columns; arbitrary insets must not simulate nesting.

Composite Flyout menus use `FlyoutPresenterClasses="menu"`, lists use `menuList`, and actions use `flat menu`.
Reset the duplicate Fluent `LayoutRoot` Padding so only one inset of 4 remains. Flyouts containing filter forms
retain panel insets and input dimensions. Native macOS/Linux menus follow platform conventions; the Avalonia
tray menu on Windows uses the shared tokens.

## Files workspace

The Files tool window replaces commit history with the shared file content surface. Working text files can be edited in place, and files from a revision are read-only. Opening a detached window is an explicit action.

Virtualized file rows use `RowHeight` including padding: 28 DIP normally and 24 DIP in compact mode. Folder and file rows share a baseline; use 16 DIP icons, vector chevrons, a 24 DIP expander hit area, and `TreeIndent` for each level. Extra path/error lines align with the filename through `TreeMetadataInset`. Density changes update existing rows. Sort folders before files and names without regard to case; search ties use the relative path.
