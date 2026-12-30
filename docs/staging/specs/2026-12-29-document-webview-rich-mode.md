# Document Rich mode on a native WebView (prototype)

Status: prototype, awaiting acceptance
Scope: `PolyPane.App.Services.WebViewSupport`, `PolyPane.App.Views.RichDocumentHtml`,
`PolyPane.App.Views.RichDocumentView`, `PolyPane.Core.Traceability.MarkdownHtmlBridge`,
`DocumentViewMode.Rich`, Avalonia 12 upgrade.

## Goal

Add a fourth DOCUMENT mode that edits prose inside a real browser engine, so authors get
normal rich-text behaviour (caret, selection, `Ctrl/Cmd+B/I`, link and image insertion)
instead of the line-oriented text editor:

- the WebView shows the document as HTML, one editable block per Markdown prose block;
- formatting is applied by the browser and converted back to Markdown on save;
- Markdown stays the single source of truth and every save still replaces exactly one
  source range.

## Platform decision

The only embedded WebView that ships an Avalonia 12 control for this codebase is
`Avalonia.Controls.WebView` (`NativeWebView`). Its platform matrix is Windows (WebView2),
iOS/macOS (WKWebView), Android (WebView) and **no embedded Linux control**; Linux is served
by `NativeWebDialog` (a separate window), which is not what a DOCUMENT pane needs.

`NativeWebView` 12.1.2 depends on Avalonia ≥ 12.0.0, so the shell had to move off 11.3.24
first. That upgrade turned out to be two source changes plus a test-framework bump:

| Change | Detail |
| --- | --- |
| `IClipboard.SetTextAsync` removed | copy-paths now builds a `DataTransfer` with `DataTransferItem.CreateText` and calls `SetDataAsync` |
| `DragDrop.DoDragDropAsync` signature | now takes the originating `PointerPressedEventArgs`, so the pane keeps the press event of the drag gesture |
| `TextBox.Watermark` obsolete | 27 attributes renamed to `PlaceholderText` |
| `Avalonia.Headless.XUnit` 12 | now built on xunit v3, so the App test project moved to `xunit.v3` and `OutputType=Exe` |

Packages: Avalonia/Desktop/Themes.Fluent/Fonts.Inter/Headless.XUnit/Skia 12.2.2,
DataGrid 12.1.2, WebView 12.1.2.

## Mode behaviour

- `DocumentViewMode.Rich` is offered by a `Rich` button that is only visible when
  `WebViewSupport.IsAvailable` is true (Windows or macOS, and `POLYPANE_DISABLE_WEBVIEW`
  not set to `1`). `SetDocumentMode("Rich")` refuses the mode elsewhere and reports why, so
  a Linux build behaves exactly as before.
- The button is opt-in: the default mode stays `Rendered` and every existing mode
  (`Rendered` / `Module` / `Source` / `Edit`) is untouched.
- Unsupported platforms and failed adapter creation show a one-line explanation instead of
  an empty pane.

## HTML surface

`RichDocumentHtml.Build(markdown, imageBaseDir, focusLine)` produces one self-contained page:

- editable blocks come from `MarkdownBlockEditor.ReadBlocks` filtered to `paragraph`,
  `heading` and `list`, each rendered as
  `<div class="blk" contenteditable data-start data-length data-line data-kind data-prefix>`;
  the range is the same byte range the inline editor saves against;
- ATX headings keep their `#` marks inside the block, so `data-prefix` carries `"## "` and a
  save writes `prefix + body`; list markers belong to the list item, so a list block's range
  already starts at the text and the marker can neither be duplicated nor lost (the bullet is
  drawn with CSS `::before` + `data-bullet`, which is never part of `innerHTML`);
- everything the block editor never handled — fences, tables, quotes — is read-only:
  fences/tables as `<pre class="ro">`, all-quote chunks as `<blockquote class="quote">`;
  blank lines, bare list markers and fence markers are dropped instead of shown;
- local images are inlined as `data:` URIs (≤ 4 MB) while the original path stays on
  `data-src`, because the page has no file origin and must not resolve paths itself;
- the block containing the focused source line gets `data-focus="1"` and is scrolled into view.

## Bridge

`MarkdownHtmlBridge` is a pure Core type with a private inline node model
(`text`/`span`/`link`/`image`/`break`) and two directions:

- `ToHtml(markdown, resolveImage?)` parses the inline Markdown subset the editor can show
  (`**`, `*`, `_`, `~~`, `` ` ``, links, images, escapes) and emits HTML;
- `ToMarkdown(html)` parses the HTML the browser sends back, tolerates unknown containers
  (`<div>`, `<p>`, `<span>` are transparent), decodes entities, prefers `data-src` over `src`,
  unwinds tags the browser left open, and escapes only what Markdown would otherwise read as
  syntax (`\`, `` ` ``, `*`, `~`, and non-intraword `_`).

Square brackets are deliberately **not** escaped: trace references such as `[REQ-001]` are
recognised by `TraceMarkdownRewriter`, and escaping them would break the reference chips.

## Save path

The page posts JSON with `invokeCSharpAction({type:'save', start, length, prefix, html})`.
`RichDocumentView` maps it back onto the block it rendered, converts the HTML to Markdown and
calls the existing `TraceExplorerViewModel.SaveBlockAsync(block, text)`, so Rich mode inherits
every guard of the inline editor: block text must still match the source, the file
fingerprint must be unchanged, blank edits are rejected, the write is atomic, the project is
rescanned and `document.edit` is audited. `Ctrl/Cmd+S` inside the WebView triggers the same
save. Image insertion reuses `ImportBlockImageAsync`, which copies the file into
`<docDir>/assets/` and returns the relative path.

## Boundaries

- Quotes, tables and fences stay read-only in Rich mode; editing them still belongs to
  `Source` mode.
- `***both***` renders as literal asterisks in Rich mode; the inline parser closes `**` before
  the shared run of three, which is a display-only limitation.
- Every render reloads the page, so switching the focused node while a block is dirty
  discards that draft. Only one block is ever saved per `Save`.
- The mode needs the platform WebView runtime (WebView2 on Windows); where it is missing the
  pane shows the fallback text instead of an editor.

## Verification

- 686 tests green (Core 622, App 64, 1 platform-skipped) and 0 warnings:
  `MarkdownHtmlBridgeTests` (29) cover both directions, round trips, entities, unclosed tags
  and image resolution; `RichDocumentTests` (10) cover block ranges, heading prefixes, list
  markers, read-only fences, focus marking, image inlining and the platform gate.
- Visual evidence: `artifacts/webview-demo/rich-mode.html` is the exact page the WebView is
  handed (generated from a real trace document, with a small harness that prints the payload
  the app would receive), plus `rich-mode-shot.png` and `rich-mode-save.png` captured in
  headless Chromium.
- **Not verified here:** the Linux build host has no WebKitGTK and no display, so the actual
  `NativeWebView` surface, the Windows/macOS packages and the Avalonia 12 layout were not
  rendered on a real display. The AGENTS.md UI gate therefore stays open until the Windows and
  macOS packages are started by hand.

## Rollback

Removing the `Avalonia.Controls.WebView` reference, the `Rich` button and
`RichDocumentView`/`RichDocumentHtml` restores the previous behaviour; the Avalonia 12
upgrade is independent of Rich mode and is verified by the existing suite.
