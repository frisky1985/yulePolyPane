# Document inline rich text (P2)

Status: implemented
Scope: `PolyPane.Core.Traceability.MarkdownInlineEditor`, `MarkdownDocumentView` block editor, image rendering and import.

## Goal

Make the in-place block editor a rich-text editor in practice, without a WebView and
without giving up Markdown as the single source of truth:

- bold / italic / strikethrough / inline code toggles on the current selection;
- `Ctrl/Cmd+B` and `Ctrl/Cmd+I` shortcuts;
- link and image insertion;
- a live rendered preview of the draft block, so authors see the result before saving;
- local images rendered in the document instead of alt text.

## Non-goals

- No WebView or new native dependency. The editor stays a native Avalonia `TextBox`
  over Markdown source, which keeps the Windows and macOS packages unchanged.
- No WYSIWYG direct manipulation (selecting text and dragging handles); formatting is
  applied through the toolbar or the shortcuts.
- No table-cell, fenced-code or `polypane` JSON editing; unchanged from P0.
- No paste-to-Markdown conversion of rich clipboard content.

## Core

`MarkdownInlineEditor` holds pure functions over `(text, selectionStart, selectionEnd)`:

- `Toggle(text, start, length, style)` wraps or unwraps the selection, expands an empty
  selection to the word under the caret, and returns the new selection so the caret
  keeps its place. Unwrapping handles both "selection inside markers" (`**|word|**`)
  and "selection includes markers" (`|**word**|`).
- `InsertLink` / `InsertImage` insert `[label](url)` / `![alt](path)` and select the
  part the author must still fill in (URL or path).
- `IsActive` reports whether the selection is already styled; the toolbar uses it when
  highlighting is added later.

All functions are selection-aware and never touch text outside the selection, so the
existing `MarkdownBlockEditor.ReplaceBlock` guards (block text must still match, file
fingerprint must be unchanged, blank drafts rejected) keep working unchanged.

## Block editor

- Toolbar: `B`, `I`, `S`, `` ` ``, `Link`, `Image`; each action rewrites only the draft
  text and restores the selection.
- Live preview: a nested read-only `MarkdownDocumentView` renders the draft on every
  keystroke, so emphasis, code, links and images appear as they will after saving.
- Source diff moved into a collapsed `Expander`; the Save button is enabled only when
  the draft differs from the block source.
- `Image` asks the view model for a file, which copies it into `<document folder>/assets/`
  with a collision suffix, then inserts the relative path. Cancelling the picker inserts
  the `image.png` placeholder instead.

## Image rendering

`MarkdownDocumentView` resolves local image references (absolute, or relative to the
document folder) and renders them as an `Image` capped at 420 px and downscaled only.
Missing files, remote URLs and unreadable files fall back to a muted
`image · alt · url` caption so text never disappears.

## Verification

- `MarkdownInlineEditorTests`: 13 cases (wrap, unwrap inside, unwrap including markers,
  word expansion, empty pair, per-style markers, clamped selection, `IsActive`, link and
  image insertion, alt/path selection).
- App: `Rendered_document_shows_local_images_and_captions_missing_ones` (real 1×1 PNG
  decoded through Skia) and `Inserting_an_image_copies_it_into_the_document_folder`
  (assets copy + `-1` collision suffix).
- Full suite: 648 tests green, `dotnet build` 0 warnings.

## Evidence

Isomorphic HTML demo (`artifacts/rich-text/index.html`) at 1400×740 with Chromium
screenshots `shot-inline-edit.png` and `shot-image.png`. As with P0/P1 this is a layout
isomorph, **not** a real desktop measurement; the headless Avalonia test does not lay
out controls.

## Boundaries

- Images are copied into the document folder; no drag-and-drop, no paste from clipboard.
- Remote images render as captions (no network fetch by design).
- Inline formatting applies Markdown markers; nested combinations (`***bold italic***`)
  are valid but not normalized.
