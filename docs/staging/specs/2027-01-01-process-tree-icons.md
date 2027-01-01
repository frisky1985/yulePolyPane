# Process tree icons, and what "the folder scheme" means across the app

Status: implemented, awaiting real-display verification
Scope: `MainWindow.axaml` (Processes panel), `ProcessGroupViewModel`, `TraceNodeViewModel`,
and the conformance list at the end that ties today's four decisions back to code.

## Problem

The authoring work put a folder glyph on the one field that picks a file, but the Processes panel —
the only place in the app that already lists **modules with their items** — stayed text-only. After
choosing the folder variant in the demo, the expected result was a tree where `SYS.1` reads as a
folder and `STKH-001` reads as a file. Only the card icon landed, so the visible half of the
decision was missing.

## Design

### What each row is

`TraceExplorerViewModel.Groups` is a plain two-level list: a `ProcessGroupViewModel` per process
(`Header` = `SYS.1 (1)`, coming from `TraceProcessRule.Process` and the member count) and its
`TraceNodeViewModel` items.

That maps one-to-one onto the filesystem for items: `DefaultItemPath` files every item under
`requirements/<process>/`, so a module really is the folder that contains its item files. Since the
document scheme moved to `documents/<process>/`, the module is now two folders — but the group still
is "the place this module's files live", which is what a folder glyph claims.

### The glyphs

| Row | Glyph | Brush |
| --- | --- | --- |
| Module group header | 13 px folder outline | `FolderBrush` (`#D8A128` dark, `#C58A1A` light) |
| Item | 11 px document page outline | `MutedTextBrush` |

Both are `Path` outlines over the existing geometry, at the panel's own type scale (header 11 px,
item ID semi-bold). No new resource: `FolderBrush` has existed in both themes since the sidebar
folder button, and that button uses the same outline family, so the glyph reads as the same idea.

The glyphs are inline on the elements rather than a shared style because `MainWindow.axaml` already
carries its sizes inline for this panel; adding two `Path` entries is smaller than a style block plus
two class names.

### The rail

A 18 px rail leads every item row, so a group reads as a branch instead of a list:

- a 1 px vertical line centred in the rail, drawn by two `Border`s stacked in a `*,*` grid — the top
  half always draws, the bottom half only when the row is **not** the last of its group, which is
  how the branch ends exactly at the last row's midpoint without measuring anything;
- a 9 px `Border` at the row's vertical centre joining the line to the item text;
- `TraceNodeViewModel.IsLastInGroup` is set by `ApplyGraph` when it builds each process group, so the
  information arrives with the row and no converter or index lookup is needed;
- both use `BorderBrush`, not `AccentBrush`: the rail is structure, and ten expanded groups must not
  compete with the selection.

### Deliberately not a TreeView

The panel keeps its `ItemsControl` shape. Turning it into a `TreeView` would change keyboard
navigation, selection semantics and the gap badge layout, none of which were asked for. The icons
are the accepted change; the control stays.

## Conformance: today's decisions against the code

| # | Decision (owner) | Where it lives | Check |
| --- | --- | --- | --- |
| 1 | AI panel: unpinned panel auto-hides on blur, 350 ms grace | `TraceExplorerView.axaml.cs` `AiHideGrace` + `DispatcherTimer`; guard in `HideAiPanelOnBlur` | `An_unpinned_panel_hides_once_focus_moves_away`, `A_pinned_panel_ignores_focus_loss`, `A_panel_waiting_for_an_answer_ignores_focus_loss` |
| 2 | Both closing paths keep the right-edge `AI` tab | `IsAiEdgeTabVisible` (`!IsAiPanelOpen && HasAi`), `AiEdgeTab` button | `The_edge_tab_needs_a_closed_panel_and_a_configured_model`, `The_pin_button_and_edge_tab_are_wired_to_the_panel` |
| 3 | Pin is a toggle and is remembered | `IsAiPinned` ↔ `AppSettings.AiPanelPinned` through `ApplyAdditionalSettings` / `CaptureAdditionalSettings` | `The_pin_button_and_edge_tab_are_wired_to_the_panel` (round trip asserted through the view) |
| 4 | New item/doc prefills identifier, kind, process and file from the selected module | `ApplyItemPrefill`, `CurrentAuthoringProcess`, `KindForProcess`, `TraceIdSequence` | `New_items_prefill_the_identifier_and_the_file_of_the_selected_module`, `Switching_the_selection_moves_the_prefill_to_the_other_module` |
| 5 | Prefix is learned from the module, numbers never reused, whole-project max + 1 | `TraceIdSequence.NextItemId` | 6 Core tests in `TraceIdSequenceTests` |
| 6 | Documents are filed per module: `documents/<process>/DOC-<PROCESS>-NNN.md` (scheme A) | `TraceDocumentTemplateRequest.Process`, `DefaultDocumentPath` → `ProcessFolder` | `New_documents_prefill_the_module_folder_and_its_own_sequence`, `Document_defaults_into_the_module_folder_when_a_process_is_set` |
| 7 | A colliding identifier is a visible state, not an error after Create | `IsTemplateIdDuplicate`, `TemplateIdWarning`, `CanCreateFromTemplate`, `TextBox.invalid` | `An_identifier_that_already_exists_blocks_the_create`, `A_document_identifier_is_checked_against_documents_too` |
| 8 | Folder + file glyphs on the module tree | `MainWindow.axaml` Processes panel (this change) | compiled bindings; real display pending |
| 9 | UI work is verified by the maintainer from a Windows portable package before any Release | `AGENTS.md` → 验收包 | this session: package rebuilt after each change |

## Verification

- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.
- `dotnet test PolyPane.slnx -c Release`: 757 passed, 1 platform-skipped, 0 failed.
- The Processes panel lives in `MainWindow.axaml`, which needs a scanned project and the full window
  view model to render, so this change is covered by the compiled bindings plus the maintainer's
  real-display pass on the portable package rather than by a new headless test.

## Collapsing, and why the page glyph went away

Two follow-ups came out of looking at the panel with real content:

**The page glyph was decoration.** Every row repeated the same silhouette, so it carried no
information, and its cost grew with the number of rows while its benefit stayed at zero. The
folder glyph stays because it appears once per group and marks a boundary. The rule recorded here:
a glyph has to carry a distinction — if items and managed documents ever share one group and the
glyph can tell them apart, it comes back.

**Flat listing did not scale.** The panel exists to find one item, not to browse all of them, so its
scroll cost should grow with the number of modules, not with the number of items. Groups therefore
start collapsed:

- the header is a `Button.process-group` carrying a `▸`/`▾` chevron bound to `Chevron`, the folder
  glyph, the `Header` text (name, count, gap count) — the gap count stays visible while collapsed,
  because it is the only signal a folded group can give;
- the item list is `IsVisible="{Binding IsExpanded}"`;
- `IsExpanded` lives on `ProcessGroupViewModel` and is mirrored into
  `TraceExplorerViewModel._expandedGroups`, a `HashSet` that survives the group rebuild that every
  scan performs (`AddGroup` subscribes to the property and keeps the set in sync);
- the set is persisted as `AppSettings.ExpandedProcessGroups` (sorted, so the file stays
  byte-stable) through `ApplyExpandedGroups` / `ExpandedGroups`;
- `SelectNode` expands the group that owns the selection, so selecting from the table, the graph or
  the coverage matrix never leaves the item hidden inside a folded group.

Deliberately not done: accordion mode (opening one group closing the others). It fits a
"one module at a time" workflow, but it would fight the table filter and the selection-driven
expansion, and nobody asked for it.

## Verification (collapse)

- `dotnet test PolyPane.slnx -c Release`: 758 passed, 1 platform-skipped, 0 failed
  (Core 659, App 99); `dotnet build`: 0 warnings.
- New App test `Process_groups_start_collapsed_and_the_selection_opens_its_own`: the scan opens
  exactly the group of the auto-selected item; selecting `SYS3-001` from the table opens `SYS.3` and
  keeps `SYS.1` open; the chevron flips `▾`/`▸` with the state; toggling closes it and drops it from
  `ExpandedGroups`; `ApplyExpandedGroups` restores a persisted set (duplicates and blank names
  ignored).
- Demo that drove the decision: `artifacts/process-tree-fold/demo.html` with `flat-icons.png`,
  `folded-noicons.png`, `accordion.png` and the zoomed crops.

## Open item

Real-display check of the collapsed and expanded panel: 13 px amber folder, `▸`/`▾` chevron and the
group header at the sidebar's font size, in both themes.


