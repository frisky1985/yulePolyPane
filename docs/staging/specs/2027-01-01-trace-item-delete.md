# Deleting a trace item from the Processes panel

Status: implemented, awaiting real-display acceptance from the portable package
Scope: `MainWindowViewModel` / `WorkspaceViewModel` (delete routing), `TraceExplorerViewModel`
(delete of the selected item), `TraceNodeEditor.Remove`, `TraceGraph.WithoutNode`.

## Problem

With the left sidebar on **Trace**, selecting `STKH-002` and pressing the toolbar trash button did
nothing at all — no dialog, no status message, no file change.

## Diagnosis

The toolbar button is `Command="{Binding DeleteCommand}"`, and the Delete key runs the same command.
`DeleteCommand` came straight from `WorkspaceViewModel.DeleteAsync`, which is
`DeleteForPaneAsync(ActivePane, false)`: it reads `ActivePane.SelectedTab.SelectedPaths`. In the
Trace view the file panes are not on screen at all, so that selection is empty and the method only
called `ReportStatus("Select one or more items to delete.")`. The toolbar was acting on a pane the
user could not see, and there was no code path anywhere that could delete a trace item
(`grep RemoveItem|DeleteItem|RemoveNode|RemoveBlock src/PolyPane.App/ViewModels` → no matches).

## Design

### Delete acts on what the window shows

`WorkspaceViewModel` keeps the file behaviour but exposes it through one seam:

```csharp
protected virtual Task DeleteSelectionAsync(bool permanent) => DeleteForPaneAsync(ActivePane, permanent);
```

`MainWindowViewModel` overrides it:

```csharp
protected override Task DeleteSelectionAsync(bool permanent) => IsProcessView
    ? TraceExplorer.DeleteSelectedNodeAsync()
    : base.DeleteSelectionAsync(permanent);
```

Both the toolbar button and the Delete key (`MainWindow.axaml.cs`) go through this seam, so they
stay in step. In the Trace view the file panes are never touched — the previous silent behaviour was
also a safety hole: had a Files selection existed, the button would have deleted invisible files.

### Deleting an item means editing the file that declares it

The Markdown file is the single source of truth, so the delete is a text edit, not a view filter:

- `TraceNodeEditor.Remove(markdown, id)` removes exactly the fenced `polypane` block with that id,
  plus one adjacent blank line (trailing when there is one, otherwise the leading blank) so the
  surrounding prose keeps its spacing. Prose, `[[ID]]` references and the neighbouring blocks are
  untouched, and the CRLF style of a Windows file is preserved — the same guarantees `SetTitle`
  already gives.
- `TraceExplorerViewModel.DeleteSelectedNodeAsync` guards the write the same way the document editor
  does: the item must have a `.md` source inside the scanned project (`IsWritableMarkdown`), the
  confirmation reuses the file-manager wording style, the file is written through the existing
  temp-file + move helper (BOM preserved), the project is rescanned, the audit log gets
  `trace.delete`, and the status bar reports what happened. A missing block, an IO error or a
  cancelled confirmation leaves the file as it was.

### The deleted item must not come back

`ScanAsync` reconciles the previous graph so links that disappear become **retracted** instead of
vanishing, and reconciliation re-adds the node that owned them as history. Correct for a file that
was moved or edited; wrong right after a deliberate delete — the item would still be listed, and a
second delete would fail with "no polypane block was found".

`TraceGraph.WithoutNode(id)` returns the graph without that node (relations kept), and the delete
uses it on `_graph` before rescanning. The retracted link is still recorded, the item is gone, and
items that pointed at it now report a gap — which is what the confirmation dialog says.

### A delete button where the item is

The toolbar is one row for the whole window, and asking the maintainer to discover that it changes
meaning per view was the wrong bet — the button looked dead because it was aimed at a hidden pane.
The Processes panel now carries its own trash icon next to *Choose project folder* and *Scan
project*:

- `TraceExplorerViewModel.DeleteSelectedNodeCommand` wraps the same delete, with
  `CanExecute = CanDeleteSelectedNode` (`_selectedNode is not null`), refreshed from `SelectNode` on
  both the clear and the select path — so the button is visibly disabled until an item is selected;
- the toolbar button stays and gets a context tooltip (`DeleteToolTip`): *Delete the selected trace
  item (Delete)* in the Trace view, *Move selected items to Recycle Bin (Delete)* in Files.

Both buttons and the Delete key end in the same method, so there is one behaviour to verify.

## Conformance

| # | Decision | Where it lives | Check |
| --- | --- | --- | --- |
| 1 | Toolbar Delete is context-aware, never touches hidden panes | `WorkspaceViewModel.DeleteSelectionAsync`, `MainWindowViewModel` override | `The_toolbar_delete_removes_the_item_selected_in_the_processes_panel`, `The_window_wires_both_delete_buttons_to_their_commands` |
| 2 | Only the matching block is removed; spacing, prose, CRLF kept | `TraceNodeEditor.Remove` | `Remove_deletes_only_the_matching_block_and_one_blank_line`, `Remove_of_the_last_block_keeps_the_prose_spacing`, `Remove_keeps_the_crlf_style_of_a_windows_file`, `Remove_rejects_invalid_and_unknown_ids` |
| 3 | Delete always asks before writing, and Cancel writes nothing | `DeleteSelectedNodeAsync` ↔ `IWorkspaceDialogService.ConfirmAsync` | `The_toolbar_delete_removes_the_item_selected_in_the_processes_panel` (title/message asserted), `A_cancelled_confirm_keeps_the_item_in_the_file_and_in_the_panel`, `Declining_the_delete_confirm_leaves_the_file_untouched` |
| 4 | After a delete the item leaves the graph and the table | `TraceGraph.WithoutNode` + rescan | `Deleting_the_selected_item_removes_its_block_from_the_markdown_file`, `The_panel_delete_button_is_only_live_while_an_item_is_selected` |
| 5 | Nothing selected reports a reason instead of doing nothing | `DeleteSelectedNodeAsync` guard, `CanDeleteSelectedNode` | `Deleting_without_a_selected_item_reports_what_is_missing`, `The_panel_delete_button_is_only_live_while_an_item_is_selected` |

## Verification

- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.
- `dotnet test PolyPane.slnx -c Release`: 771 passed, 1 platform-skipped, 0 failed
  (Core 663, App 108) — 12 new tests, no existing test changed.
- The routing tests build the real `MainWindowViewModel` with the production file services and a
  stub dialog service, switch the window to the Trace view, and run `DeleteCommand` exactly as the
  button does; the wiring test opens the real `MainWindow` headlessly and compares both buttons'
  `Command` with the view model's.

## The other "Delete" in the ITEMS card

The ITEMS card carries a second button labelled just `Delete`, in the saved-view row next to
`Save view`. It was never the item delete: it deletes the **selected saved filter view**. With no
view selected it returned silently, so a click in that state was another "nothing happens" — and the
bare label made it read as "delete the selected row".

Kept the button on saved views (that is what it is for) and made the state visible instead:

- `DeleteSavedViewCommand` is `CanExecute = CanDeleteSavedView` (`SelectedSavedView is not null &&
  _scannedRoot.Length > 0`), refreshed from `OnSelectedSavedViewChanged`, so with no saved view the
  button is grey;
- the label reads `Delete view` and the tooltip says trace items are not touched;
- no item delete was added to the table: the panel trash icon, the toolbar button and the Delete key
  already cover that, and a second item-delete next to the filters would be redundant.

| Check | Covers |
| --- | --- |
| `The_saved_view_delete_is_live_only_while_a_view_is_selected` | disabled with no views, live after saving one, empty afterwards, status reports the deletion |

## Open item

Real-display acceptance on `PolyPane-2.36.0-win-x64-portable.zip`:

- Trace view, select an item, press the trash icon in the Processes panel header → confirm dialog,
  then the item leaves the panel, the status bar reads `Deleted <ID> from <file>.md.`, and the block
  is gone from the `.md` file;
- the same toolbar button in the Trace view does the same, and its tooltip says so;
- Files view: the toolbar button still moves files to the Recycle Bin;
- the saved-view row: `Delete view` is grey while no view is selected, and removes the selected view
  after one is saved.
