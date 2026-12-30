using System.Text;
using PolyPane.Core.Traceability;

namespace PolyPane.App.Views;

/// <summary>
/// Builds the single HTML document the WebView editor loads. Every editable prose
/// block carries its exact Markdown source range, so a save can replace only that
/// range; fences, tables and quotes stay read-only, which keeps the Markdown as
/// the single source of truth.
/// </summary>
public static class RichDocumentHtml
{
    private const long MaxInlinedImageBytes = 4 * 1024 * 1024;

    public static string Build(string? markdown, string imageBaseDir, int focusLine)
    {
        var source = TraceMarkdownDraft.Normalize(markdown);
        var builder = new StringBuilder(source.Length * 2 + 8 * 1024);
        builder.Append("<!doctype html><html><head><meta charset=\"utf-8\">");
        builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        builder.Append("<style>").Append(Style).Append("</style></head><body><div id=\"doc\">");

        var blocks = MarkdownBlockEditor.ReadBlocks(source)
            .Where(block => block.Kind is "paragraph" or "heading" or "list")
            .ToList();
        var position = 0;
        foreach (var block in blocks)
        {
            if (block.Start < position || block.Start + block.Length > source.Length)
            {
                continue;
            }

            AppendReadOnly(builder, source[position..block.Start]);
            AppendEditable(builder, source, block, imageBaseDir, focusLine);
            position = block.Start + block.Length;
        }

        AppendReadOnly(builder, source[position..]);
        builder.Append("</div>").Append(Toolbar);
        builder.Append("<script>").Append(Script).Append("</script></body></html>");
        return builder.ToString();
    }

    /// <summary>Base64 form of a local image, because the editor has no file origin.</summary>
    public static string? ReadImageDataUri(string source, string imageBaseDir)
    {
        var path = ResolvePath(source, imageBaseDir);
        if (path is null)
        {
            return null;
        }

        var mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => null
        };
        if (mime is null)
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > MaxInlinedImageBytes)
            {
                return null;
            }

            return $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ResolvePath(string source, string imageBaseDir)
    {
        if (string.IsNullOrWhiteSpace(source) ||
            source.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var local = Uri.UnescapeDataString(source);
        var path = Path.IsPathRooted(local)
            ? local
            : imageBaseDir.Length == 0 ? local : Path.Combine(imageBaseDir, local);
        return File.Exists(path) ? path : null;
    }

    private static void AppendReadOnly(StringBuilder builder, string chunk)
    {
        var lines = new List<string>();

        void Flush()
        {
            if (lines.Count == 0)
            {
                return;
            }

            // A chunk that is entirely quoted reads as a quote; anything else (fences,
            // tables) keeps its source shape so it is never mistaken for prose.
            var quoted = lines.All(line => line.TrimStart().StartsWith('>'));
            var text = quoted
                ? string.Join("\n", lines.Select(StripQuote))
                : string.Join("\n", lines);
            builder
                .Append(quoted ? "<blockquote class=\"quote\">" : "<pre class=\"ro\">")
                .Append(MarkdownHtmlBridge.EscapeHtml(text.Trim('\n')))
                .Append(quoted ? "</blockquote>" : "</pre>");
            lines.Clear();
        }

        foreach (var line in chunk.Split('\n'))
        {
            if (IsStructuralNoise(line))
            {
                Flush();
                continue;
            }

            lines.Add(line);
        }

        Flush();
    }

    private static string StripQuote(string line)
    {
        var trimmed = line.TrimStart();
        if (!trimmed.StartsWith('>'))
        {
            return trimmed;
        }

        trimmed = trimmed[1..];
        return trimmed.StartsWith(' ') ? trimmed[1..] : trimmed;
    }

    /// <summary>
    /// Blank lines, bare list markers and fence markers separate blocks rather than
    /// carry content, so they are dropped instead of shown as read-only text.
    /// </summary>
    private static bool IsStructuralNoise(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return true;
        }

        if (trimmed is "-" or "*" or "+" || trimmed.All(value => value is '-' or '*' or '_'))
        {
            return true;
        }

        var digits = 0;
        while (digits < trimmed.Length && char.IsDigit(trimmed[digits]))
        {
            digits++;
        }

        return digits > 0 &&
               digits == trimmed.Length - 1 &&
               trimmed[digits] is '.' or ')';
    }

    /// <summary>The marker of an unordered or ordered list item, read from the source line.</summary>
    private static string ListMarker(string source, MarkdownBlock block)
    {
        var lineStart = block.Start == 0 ? 0 : source.LastIndexOf('\n', block.Start - 1) + 1;
        var marker = source[lineStart..block.Start].Trim();
        return marker.Length is > 0 and <= 4 ? marker : "\u00b7";
    }

    private static void AppendEditable(
        StringBuilder builder,
        string source,
        MarkdownBlock block,
        string imageBaseDir,
        int focusLine)
    {
        var (prefix, body) = SplitPrefix(block);
        if (body.Length == 0)
        {
            return;
        }

        var level = block.Kind == "heading" ? Math.Clamp(prefix.Count(value => value == '#'), 1, 6) : 0;
        var isList = block.Kind == "list";
        builder
            .Append("<div class=\"blk")
            .Append(level > 0 ? $" h{level}" : string.Empty)
            .Append(isList ? " li" : string.Empty)
            .Append("\" contenteditable=\"true\" spellcheck=\"false\"")
            .Append(" data-start=\"").Append(block.Start)
            .Append("\" data-length=\"").Append(block.Length)
            .Append("\" data-line=\"").Append(block.StartLine)
            .Append("\" data-kind=\"").Append(block.Kind)
            .Append("\" data-prefix=\"").Append(MarkdownHtmlBridge.EscapeHtml(prefix)).Append('"');

        if (isList)
        {
            builder.Append(" data-bullet=\"").Append(MarkdownHtmlBridge.EscapeHtml(ListMarker(source, block))).Append('"');
        }

        var lastLine = block.StartLine + block.Text.Count(value => value == '\n');
        if (focusLine >= block.StartLine && focusLine <= lastLine)
        {
            builder.Append(" data-focus=\"1\"");
        }

        builder.Append('>');
        builder.Append(MarkdownHtmlBridge.ToHtml(body, source => ReadImageDataUri(source, imageBaseDir)));
        builder.Append("</div>");
    }

    /// <summary>
    /// Separates the Markdown that decides the block type from the text the editor
    /// shows. Only ATX headings carry their marks inside the block range; a list
    /// marker belongs to the list item, so its range already starts at the text.
    /// </summary>
    private static (string Prefix, string Body) SplitPrefix(MarkdownBlock block)
    {
        var text = block.Text;
        if (block.Kind != "heading")
        {
            return (string.Empty, text.Trim());
        }

        var index = 0;
        while (index < text.Length && text[index] == '#')
        {
            index++;
        }

        while (index < text.Length && text[index] == ' ')
        {
            index++;
        }

        return index == 0 ? (string.Empty, text.Trim()) : (text[..index], text[index..].Trim());
    }

    private const string Toolbar = """
        <div id="bar">
          <button type="button" data-cmd="bold" title="Bold (Ctrl+B)"><b>B</b></button>
          <button type="button" data-cmd="italic" title="Italic (Ctrl+I)"><i>I</i></button>
          <button type="button" data-cmd="strikeThrough" title="Strikethrough"><s>S</s></button>
          <button type="button" data-cmd="code" title="Inline code">&lt;/&gt;</button>
          <button type="button" data-cmd="link" title="Link">Link</button>
          <button type="button" data-cmd="image" title="Insert image">Img</button>
          <button type="button" class="save" data-cmd="save" title="Save this block (Ctrl+S)">Save</button>
        </div>
        """;

    private const string Style = """
        :root { color-scheme: light; }
        body {
          margin: 0;
          padding: 10px 12px 72px;
          background: #ffffff;
          color: #1f2328;
          font: 13px/1.6 Inter, -apple-system, "Segoe UI", "Microsoft YaHei", sans-serif;
        }
        #doc { display: flex; flex-direction: column; gap: 4px; }
        .blk {
          padding: 2px 6px;
          border-left: 2px solid transparent;
          border-radius: 4px;
          outline: none;
          white-space: pre-wrap;
          word-break: break-word;
        }
        .blk:hover { background: #f6f8fa; }
        .blk:focus { background: #eef4ff; border-left-color: #2f6fed; }
        .blk[data-focus="1"] { background: #fffbe6; border-left-color: #d4a72c; }
        .blk.li { position: relative; padding-left: 20px; }
        .blk.li::before {
          content: attr(data-bullet);
          position: absolute;
          left: 2px;
          color: #8c959f;
        }
        .blk.h1 { font-size: 19px; font-weight: 600; margin-top: 8px; }
        .blk.h2 { font-size: 16px; font-weight: 600; margin-top: 6px; }
        .blk.h3 { font-size: 14px; font-weight: 600; }
        .blk.h4, .blk.h5, .blk.h6 { font-size: 13px; font-weight: 600; color: #57606a; }
        code {
          background: #f0f1f3;
          border-radius: 3px;
          padding: 0 3px;
          font: 12px ui-monospace, "Cascadia Code", Consolas, monospace;
        }
        a { color: #2f6fed; }
        img { max-width: 100%; border-radius: 4px; }
        .ro {
          margin: 2px 0;
          padding: 6px 8px;
          background: #f6f8fa;
          border-radius: 4px;
          color: #57606a;
          font: 12px/1.5 ui-monospace, "Cascadia Code", Consolas, monospace;
          white-space: pre-wrap;
        }
        .quote {
          margin: 2px 0;
          padding: 2px 10px;
          border-left: 3px solid #d0d7de;
          color: #57606a;
          font-style: italic;
        }
        #bar {
          position: fixed;
          top: 8px;
          right: 10px;
          display: flex;
          gap: 3px;
          padding: 3px;
          background: #ffffff;
          border: 1px solid #d0d7de;
          border-radius: 6px;
          box-shadow: 0 2px 8px rgba(0, 0, 0, .08);
        }
        #bar button {
          border: 0;
          background: transparent;
          border-radius: 4px;
          padding: 3px 7px;
          font-size: 12px;
          color: #1f2328;
          cursor: pointer;
        }
        #bar button:hover { background: #f0f1f3; }
        #bar button.save { background: #2f6fed; color: #ffffff; }
        """;

    private const string Script = """
        (function () {
          var active = null;
          function send(payload) {
            try { invokeCSharpAction(JSON.stringify(payload)); } catch (error) { }
          }
          function escapeHtml(text) {
            return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
          }
          function note(text) { send({ type: 'status', text: text }); }
          Array.prototype.forEach.call(document.querySelectorAll('.blk'), function (block) {
            block.addEventListener('focus', function () { active = block; });
            block.addEventListener('mousedown', function () { active = block; });
          });
          function wrap(tag) {
            var selection = window.getSelection();
            if (!selection || selection.rangeCount === 0 || selection.isCollapsed) {
              note('Select some text first.');
              return;
            }
            document.execCommand('insertHTML', false,
              '<' + tag + '>' + escapeHtml(selection.toString()) + '</' + tag + '>');
          }
          function save() {
            if (!active) {
              note('Click into a paragraph before saving.');
              return;
            }
            send({
              type: 'save',
              start: Number(active.dataset.start),
              length: Number(active.dataset.length),
              prefix: active.dataset.prefix || '',
              html: active.innerHTML
            });
          }
          document.getElementById('bar').addEventListener('click', function (event) {
            var button = event.target.closest('button');
            if (!button) { return; }
            event.preventDefault();
            var command = button.dataset.cmd;
            if (command === 'save') { save(); return; }
            if (command === 'code') { wrap('code'); return; }
            if (command === 'link') {
              var url = window.prompt('Link URL', 'https://');
              if (!url) { return; }
              var selection = window.getSelection();
              if (selection && !selection.isCollapsed) {
                document.execCommand('createLink', false, url);
              }
              return;
            }
            if (command === 'image') {
              if (!active) { note('Click into a paragraph before inserting an image.'); return; }
              send({ type: 'pickImage', start: Number(active.dataset.start) });
              return;
            }
            document.execCommand(command, false, null);
          });
          document.addEventListener('keydown', function (event) {
            if (!(event.ctrlKey || event.metaKey)) { return; }
            var key = event.key.toLowerCase();
            if (key === 's') { event.preventDefault(); save(); }
            if (key === 'b') { event.preventDefault(); document.execCommand('bold', false, null); }
            if (key === 'i') { event.preventDefault(); document.execCommand('italic', false, null); }
          });
          window.polyPaneInsertImage = function (source, original) {
            if (!active) { return; }
            var image = document.createElement('img');
            image.src = source;
            image.alt = 'image';
            if (original) { image.setAttribute('data-src', original); }
            var selection = window.getSelection();
            if (selection && selection.rangeCount > 0 && active.contains(selection.anchorNode)) {
              var range = selection.getRangeAt(0);
              range.deleteContents();
              range.insertNode(image);
            } else {
              active.appendChild(image);
            }
          };
          var focus = document.querySelector('.blk[data-focus="1"]');
          if (focus) { focus.scrollIntoView({ block: 'center' }); }
        })();
        """;
}
