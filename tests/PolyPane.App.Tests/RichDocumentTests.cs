using PolyPane.App.Services;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.App.Tests;

/// <summary>
/// The Rich mode ships one HTML document to a native WebView. These tests cover the
/// parts that do not need a browser: which blocks become editable, the source range
/// each one carries, and the platform gate that keeps the mode hidden.
/// </summary>
public sealed class RichDocumentTests
{
    private const string Document = """
        # Door control

        The door **shall** reopen within *200* ms.

        - first item
        - second item

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"防夹力"}
        ```

        Closing paragraph with `inline code`.
        """;

    [Fact]
    public void Every_editable_block_carries_its_exact_source_range()
    {
        var html = RichDocumentHtml.Build(Document, string.Empty, 1);
        var blocks = MarkdownBlockEditor.ReadBlocks(Document);

        foreach (var block in blocks.Where(block => block.Kind is "paragraph" or "heading" or "list"))
        {
            Assert.Contains($"data-start=\"{block.Start}\"", html, StringComparison.Ordinal);
            Assert.Contains($"data-length=\"{block.Length}\"", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Headings_keep_their_marks_and_list_items_start_at_the_text()
    {
        var html = RichDocumentHtml.Build(Document, string.Empty, 1);
        var item = MarkdownBlockEditor.ReadBlocks(Document).First(block => block.Kind == "list");

        Assert.Contains("class=\"blk h1\"", html, StringComparison.Ordinal);
        Assert.Contains("data-prefix=\"# \"", html, StringComparison.Ordinal);

        // The "- " marker belongs to the list item, so the editable range starts at the text
        // and a save can never duplicate or drop the bullet.
        Assert.Equal("first item", item.Text);
        Assert.Contains($"data-start=\"{item.Start}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-bullet=\"-\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Bare_list_markers_are_not_shown_as_read_only_text()
    {
        var html = RichDocumentHtml.Build(Document, string.Empty, 1);

        Assert.DoesNotContain("<pre class=\"ro\">- </pre>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Fences_stay_read_only_and_are_never_editable()
    {
        var html = RichDocumentHtml.Build(Document, string.Empty, 1);

        Assert.Contains("<pre class=\"ro\">", html, StringComparison.Ordinal);
        Assert.Contains("&quot;id&quot;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-kind=\"quote\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Inline_markup_is_rendered_as_html_inside_the_block()
    {
        var html = RichDocumentHtml.Build(Document, string.Empty, 1);

        Assert.Contains("<strong>shall</strong>", html, StringComparison.Ordinal);
        Assert.Contains("<em>200</em>", html, StringComparison.Ordinal);
        Assert.Contains("<code>inline code</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_focused_line_marks_one_block()
    {
        var focused = RichDocumentHtml.Build(Document, string.Empty, 3);

        Assert.Contains("data-focus=\"1\"", focused, StringComparison.Ordinal);
        Assert.DoesNotContain("data-focus=\"1\" data-focus", focused, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_document_still_produces_a_loadable_page()
    {
        var html = RichDocumentHtml.Build(string.Empty, string.Empty, 1);

        Assert.Contains("<!doctype html>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"doc\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Images_are_inlined_only_when_the_file_exists_locally()
    {
        using var temp = new TempDirectory();
        var pixels = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var imagePath = Path.Combine(temp.Root, "shot.png");
        File.WriteAllBytes(imagePath, pixels);

        var uri = RichDocumentHtml.ReadImageDataUri("shot.png", temp.Root);

        Assert.NotNull(uri);
        Assert.StartsWith("data:image/png;base64,", uri, StringComparison.Ordinal);
        Assert.Null(RichDocumentHtml.ReadImageDataUri("https://example.com/a.png", temp.Root));
        Assert.Null(RichDocumentHtml.ReadImageDataUri("missing.png", temp.Root));
    }

    [Fact]
    public void Rich_mode_is_hidden_where_the_platform_has_no_embedded_webview()
    {
        Assert.SkipWhen(WebViewSupport.IsAvailable, "This platform ships a native WebView.");

        var viewModel = new TraceExplorerViewModel(() => ".", _ => Task.CompletedTask, _ => { });

        Assert.False(viewModel.CanUseRichDocument);
        viewModel.SetDocumentModeCommand.Execute("Rich");
        Assert.Equal(DocumentViewMode.Rendered, viewModel.DocumentMode);
        Assert.True(viewModel.DocumentBlockStatusIsError);
    }

    [Fact]
    public void Rich_mode_is_reachable_when_the_platform_supports_it()
    {
        Assert.SkipUnless(WebViewSupport.IsAvailable, "No native WebView on this platform.");

        var viewModel = new TraceExplorerViewModel(() => ".", _ => Task.CompletedTask, _ => { });

        viewModel.SetDocumentModeCommand.Execute("Rich");
        Assert.Equal(DocumentViewMode.Rich, viewModel.DocumentMode);
        Assert.True(viewModel.IsRichDocument);
    }
}
