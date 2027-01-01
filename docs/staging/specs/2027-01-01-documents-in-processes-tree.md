# Documents in the Processes tree

## Symptom

`+ Doc` → Create reported success (`Created <ID> in documents/<process>/<ID>.md and rescanned the project.`),
the file existed on disk, but nothing new appeared in the left sidebar, so the creation read as failed.

## Cause

The sidebar binds `TraceExplorer.Groups`, and `ApplyGraph` builds those groups from `TraceGraph.Nodes`.
Managed polypane-doc documents are scanned by `SupDocumentScanner` into `_documents` and are not trace
items — `TraceNodeKind` has no document member — so they never reached the tree. They were listed only
in the DOCUMENT panel, which is below the ITEMS table and easy to miss.

Confirmed by reading the flow, not by guessing: `CreateFromTemplateAsync` does write the file and does
call `ScanAsync(root)`; the scan refreshes `Documents` but `Groups` only ever contains item nodes.

## Change

Documents are rows in the same tree, in one trailing group:

- `ProcessGroupViewModel` takes an optional `IReadOnlyList<TraceDocumentRowViewModel>`; the header count
  covers items plus documents (`Documents  (2)`).
- `TraceDocumentRowViewModel` holds id, title, `Document · v<version>` and the source path; its
  `SelectCommand` selects that document exactly like the DOCUMENT panel does.
- `RebuildDocumentGroup` runs after `ApplyGraph` and after `ApplyDocuments`, because the two scans finish
  in either order. Documents are ordered by normalized id and the group starts expanded.
- `CreateFromTemplateAsync` now selects the created document for document templates (`SelectNodeById` is
  unchanged for item templates), so the new row is highlighted where the person just looked.
- Row highlight follows `SelectedDocument`; selecting a trace item clears it and vice versa, so the tree
  never shows two current rows.

No core model change: documents stay out of the trace graph, the sidebar simply stops hiding them.

| Check | Covers |
| --- | --- |
| `A_document_created_from_the_template_shows_up_in_the_processes_tree` | no `Documents` group before creating; after `+ Doc` one row with the new id, selected, header `Documents (1)`; a second create adds a second row; clicking the first row selects that document again |

## Verification

- `dotnet test PolyPane.slnx -c Release`: 772 passed, 1 platform-skipped, 0 failed (Core 663, App 109).
- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.

## Open item

`MainWindow.axaml` gained a second `ItemsControl` inside the existing group template. It adds rows to the
already scrollable sidebar list and changes no sizes, but per AGENTS.md the row rendering is **not**
verified in this headless environment — the Windows portable acceptance package has to be checked on a
real display before this ships.
