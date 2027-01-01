# Authoring prefill: identifier and file from the selected module

Status: implemented, awaiting real-display verification of the icon set
Scope: `TraceIdSequence`, `TraceMarkdownTemplates.DefaultDocumentPath`,
`TraceDocumentTemplateRequest.Process`, `TraceExplorerViewModel.ShowItemTemplate`,
`ShowDocumentTemplate`, `ApplyItemPrefill`, `CurrentAuthoringProcess`, `KindForProcess`.

## Problem

"New trace item" and "New managed document" opened an empty form: the identifier had to be
invented, the process re-picked, and the file path only appeared after the identifier was typed.
Both are mechanical decisions that the app can already make, because it knows what the selected
module contains.

## Design

### Where "the module" comes from

The selection first, the table filter second:

1. the process of the selected item (`TraceProcessRules.EffectiveProcesses`, so a node without a
   declared process still resolves to its kind's default);
2. otherwise `SelectedTableProcess` when the table is filtered to one process;
3. otherwise no module, and the card behaves as it did before.

The module is captured when the card opens (`_authoringProcess`) and not re-read afterwards:
changing the selection while writing must not move the file the user is already filling in.

### Identifier

`TraceIdSequence` owns the rule, so it can be tested without a view:

- **prefix**: the spelling the module already uses (`PrefixOfFirst` over the module's items), else
  the convention for the kind — `STKH`, `SYSR`, `SYSA`, `SYSIT`, `SYSQ`, `SWER`, `SWEA`, `SWDD`,
  `CODE`, `UT`, `SWIT`, `SWEQ`, `HWER`, `HWEA`, `HWDD`, `HWEQ`. A project that writes `SYS2-001`
  gets `SYS2-002`, not `SYSR-002`: the identifier belongs to the project, not to this table.
- **number**: the highest number used with that prefix **anywhere in the project**, plus one,
  zero-padded to three digits. Deleted numbers are not reclaimed — a retired identifier coming back
  would re-point every earlier review record, baseline diff and audit entry that still names it.
- **documents** run one sequence per module: `DOC-SYS1-001`, `DOC-SYS1-002`, while `SYS.2` starts
  its own at `DOC-SYS2-001`. A document created without a module keeps the flat `DOC-001` form.

The kind is learned the same way as the prefix: the kind the module already holds, else the kind
whose `DefaultProcessFor` is that process (so `SWE.3` resolves to `SoftwareDetailedDesign`, the
first rule that owns the process).

### File

Item files keep their existing shape, `requirements/<process>/<id>.md`. Document files gained an
optional `Process` on the request, and `DefaultDocumentPath` files them under `documents/<process>/`
when it is set. Without a process the old flat path is unchanged, which is why the existing writer
tests still describe the same bytes on disk.

This is the "document scheme A" that was chosen over the flat `documents/DOC-001.md`, and it is
what makes a module row in the tree honestly a folder: `requirements/sys.1/` plus `documents/sys.1/`.

### What stays manual

The title. A generated title is noise, and the identifier plus the module already say where the
work product belongs. Everything prefilled stays editable — the identifier box is ordinary text.

### The collision is caught before the write

A prefilled identifier is a suggestion, and a hand-typed one can collide. `IsTemplateIdDuplicate`
compares the box against every item and document the scan found (same normalisation as the writer),
and while it is true:

- the identifier box takes an error border (`TextBox.invalid` → `ErrorBrush`),
- a line under it names the identifier that already exists,
- `Create Markdown` is disabled, and `CreateFromTemplateAsync` returns early with the same message
  even if a caller invokes it directly.

So a duplicate is a visible, immediately correctable state instead of an error raised after pressing
Create. `TraceTemplateWriter` keeps its own guard, because the writer is also reachable from paths
that never opened a card.

### The folder icon sits where a folder is chosen

`TraceExplorerView` has no module tree, so there is nothing to hang a folder glyph on above the
items. The one place where the folder is a real, chosen thing is the card's `MARKDOWN FILE` row, so
the field now carries a 13 px `Path` outline in `FolderBrush` next to the path it will write. That
is the honest form of the icon decision: it marks a file target, not a pretend directory listing.

## Geometry

Measured through the Skia harness, 1500×900 window, card open on `STKH-001`, same method as the panel
work (`TranslatePoint` on named visuals):

| Element | Bounds | Position | Note |
| --- | --- | --- | --- |
| authoring card, valid id | 908×455 | (578,183) | |
| authoring card, duplicate id | 908×475 | (578,183) | +20 for the warning row |
| folder icon | 13×13 | (591,430) | aligned with the path field |
| warning line | 882×14 | (591,280) | directly under the identifier box |
| `Create Markdown` | 101×17 | (634,567) | enabled → disabled while duplicate |

The card grows by 20 px inside the existing scrollable column and nothing above it moves. Screenshot:
`artifacts/ui-probe/authoring-duplicate.png`. Theme brushes do not resolve in that harness, so the
error red and the `FolderBrush` amber are not visible there; both are the tokens already used
elsewhere (`#C42B1C` / `#FF99A4` and `#C58A1A` / `#D8A128`).

## Verification

- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.
- `dotnet test PolyPane.slnx -c Release`: 757 passed, 1 platform-skipped, 0 failed
  (Core 659 → 8 new, App 98 + 1 skipped → 5 new).
- New Core tests: prefix comes from the module and the number from the project; an empty module
  falls back to the kind convention; a number is never handed out twice; a project prefix that is
  not the convention wins; documents run one sequence per module; identifiers without a trailing
  number do not move the sequence; the document default path uses the module folder; an unknown
  document process is rejected.
- New App tests: opening the item card with `STKH-001` selected fills `STKH-002`,
  `requirements/sys.1/STKH-002.md`, process `SYS.1` and kind `StakeholderRequirement`; moving the
  selection to `SYS2-001` then `SYS4-001` moves the prefill with it, keeping the project's spelling
  (`SYS2-002`, `SYS4-002`); the document card with `DOC-SYS1-001` on disk fills
  `DOC-SYS1-002` and `documents/sys.1/DOC-SYS1-002.md`; a typed duplicate sets the warning, disables
  Create, refuses the write and leaves the project at its five declarations; a document identifier
  is checked against documents as well as items.
- One existing test was pinned to its own kind and process: it is about the AI draft round trip and
  used to rely on the card opening with `SystemRequirement` / `SYS.2`, which the prefill now takes
  from the selection.
- The demo that drove the rules, including the accepted folder-icon direction, is at
  `artifacts/trace-authoring-prefill/demo.html` with `state-item.png`, `state-doc.png`,
  `state-empty.png`, `state-dup.png`, `glyph-folder.png`.

## Open item

Real-display check of the amber folder glyph at 13 px and of the error border on the identifier box,
per the UI release gate in AGENTS.md. The geometry is measured; the colours are not.

