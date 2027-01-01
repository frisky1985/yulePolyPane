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

Documents are rows in the same tree, inside the module they belong to:

- A document lands in `SYS.1` / `SWE.3` …, not in a bucket of its own. The module is resolved in
  order of how explicit the declaration is: `processes` on the document, then the folder it was filed
  in (`documents/sys.1/…`), then the process its identifier spells out (`DOC-SYS1-001`, `DOCX-SYS2-001`).
- Only documents that name no module at all fall into a trailing `Documents` group; splitting a
  module across two places in the tree was the problem being fixed.
- A module that has documents but no trace items still gets its group, inserted in canonical order.
- `ProcessGroupViewModel.Documents` is replaceable so the group built from the graph can take its
  documents afterwards; the header counts items plus documents (`SYS.1  (2)`).
- `TraceDocumentRowViewModel` holds id, title, `Document · v<version>` and the source path; its
  `SelectCommand` selects that document exactly like the DOCUMENT panel does.
- Rows share the item rail: the document template uses the same `18px` rail column (vertical line plus
  tick) as a trace item, so a document is visibly a child of the module instead of lining up with the
  folder. When documents hang below the last item, that item's rail keeps going
  (`IsLastInGroup = false`) and the group's last document row ends it.
- `RebuildDocumentGroup` runs after `ApplyGraph` and after `ApplyDocuments`, because the two scans finish
  in either order.
- `CreateFromTemplateAsync` now selects the created document for document templates (`SelectNodeById` is
  unchanged for item templates), so the new row is highlighted where the person just looked.
- Row highlight follows `SelectedDocument`; selecting a trace item clears it and vice versa, so the tree
  never shows two current rows.

No core model change: documents stay out of the trace graph, the sidebar simply stops hiding them.

| Check | Covers |
| --- | --- |
| `A_document_created_from_the_template_shows_up_in_the_processes_tree` | no documents before creating; after `+ Doc` the row lands in the module of the current selection (`SYS.1  (2)`), is selected, and a second create adds one more row |
| `A_document_filed_under_a_module_is_listed_inside_that_module` | `documents/sys.1/DOC-SYS1-001.md` appears inside `SYS.1` and no `Documents` bucket is created |
| `Documents_and_items_share_one_rail_inside_a_module` | the item above a document keeps its rail, the last document ends it, and a module without documents still ends at its own last item |

## Verification

- `dotnet test PolyPane.slnx -c Release`: 795 passed, 1 platform-skipped, 0 failed (Core 681, App 114).
- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.

## Open item

`MainWindow.axaml` gained a second `ItemsControl` inside the existing group template, and both row
templates now carry the `18px` rail column. They add rows to the already scrollable sidebar list and change
no sizes, but per AGENTS.md the row rendering is **not** verified in this headless environment — the
Windows portable acceptance package has to be checked on a real display before this ships.
