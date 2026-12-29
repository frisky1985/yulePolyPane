using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class MarkdownBlockEditorTests
{
    private const string Document = """
        # System requirements

        The system shall react
        within 200 ms.

        - first item
        - second item

        > quoted line

        ```polypane-doc
        {"id":"DOC-1","title":"SRS"}
        ```

        Closing paragraph.
        """;

    [Fact]
    public void ReadBlocks_maps_prose_and_skips_fences()
    {
        var blocks = MarkdownBlockEditor.ReadBlocks(Document);

        Assert.Equal(
            ["heading", "paragraph", "list", "list", "quote", "paragraph"],
            blocks.Select(block => block.Kind));
        Assert.Equal("# System requirements", blocks[0].Text);
        Assert.Equal("The system shall react\nwithin 200 ms.", blocks[1].Text);
        Assert.Equal("first item", blocks[2].Text);
        Assert.Equal("second item", blocks[3].Text);
        Assert.Equal("quoted line", blocks[4].Text);
        Assert.Equal("Closing paragraph.", blocks[5].Text);
        Assert.Equal(1, blocks[0].StartLine);
        Assert.Equal(3, blocks[1].StartLine);
        Assert.DoesNotContain(blocks, block => block.Text.Contains("polypane-doc", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadBlocks_skips_tables_setext_headings_and_code()
    {
        const string markdown = """
            Setext title
            ============

            | A | B |
            | - | - |
            | 1 | 2 |

            ```csharp
            var value = 1;
            ```
            """;

        Assert.Empty(MarkdownBlockEditor.ReadBlocks(markdown));
    }

    [Fact]
    public void ReplaceBlock_round_trips_every_block_unchanged()
    {
        var blocks = MarkdownBlockEditor.ReadBlocks(Document);

        var updated = blocks.Aggregate(Document, (text, block) =>
            MarkdownBlockEditor.ReplaceBlock(text, block, block.Text));

        Assert.Equal(Document, updated);
    }

    [Fact]
    public void ReplaceBlock_only_rewrites_the_target_range()
    {
        var blocks = MarkdownBlockEditor.ReadBlocks(Document);
        var paragraph = blocks[1];

        var updated = MarkdownBlockEditor.ReplaceBlock(
            Document,
            paragraph,
            "The system shall react\nwithin 100 ms.");

        Assert.Equal(
            Document[..paragraph.Start]
            + "The system shall react\nwithin 100 ms."
            + Document[(paragraph.Start + paragraph.Length)..],
            updated);
        Assert.Equal(Document.Length, updated.Length);
        Assert.StartsWith("# System requirements\n\n", updated, StringComparison.Ordinal);
        Assert.EndsWith("Closing paragraph.", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceBlock_keeps_the_crlf_style_when_written_back()
    {
        var windows = Document.Replace("\n", "\r\n", StringComparison.Ordinal);
        var normalized = TraceMarkdownDraft.Normalize(windows);
        var blocks = MarkdownBlockEditor.ReadBlocks(windows);

        var updated = MarkdownBlockEditor.ReplaceBlock(normalized, blocks[5], "Closing sentence.");
        var written = TraceMarkdownDraft.ApplyNewline(updated, TraceMarkdownDraft.CarriageReturnLineFeed);

        Assert.Equal(
            windows.Replace("Closing paragraph.", "Closing sentence.", StringComparison.Ordinal),
            written);
    }

    [Fact]
    public void ReplaceBlock_rejects_a_stale_block_and_an_empty_draft()
    {
        var blocks = MarkdownBlockEditor.ReadBlocks(Document);
        var changed = Document.Replace("first item", "renamed item", StringComparison.Ordinal);

        var stale = Assert.Throws<InvalidOperationException>(
            () => MarkdownBlockEditor.ReplaceBlock(changed, blocks[2], "new text"));
        Assert.Contains("changed", stale.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidOperationException>(
            () => MarkdownBlockEditor.ReplaceBlock(Document, blocks[2], "  \n "));
    }

    [Fact]
    public void Fingerprint_ignores_line_endings_but_not_content()
    {
        Assert.Equal(
            TraceMarkdownDraft.Fingerprint("# Title\r\n\r\nBody\r\n"),
            TraceMarkdownDraft.Fingerprint("# Title\n\nBody\n"));
        Assert.NotEqual(
            TraceMarkdownDraft.Fingerprint(Document),
            TraceMarkdownDraft.Fingerprint(Document.Replace("Closing", "Final", StringComparison.Ordinal)));
    }

    [Fact]
    public void ReadHeadings_lists_atx_headings_without_markers()
    {
        var heading = Assert.Single(MarkdownBlockEditor.ReadHeadings(Document));

        Assert.Equal(1, heading.Line);
        Assert.Equal(1, heading.Level);
        Assert.Equal("System requirements", heading.Text);
    }

    [Fact]
    public void ReadHeadings_skips_setext_headings_and_code_fences()
    {
        const string markdown = """
            Title
            =====

            ```text
            # not a heading
            ```

            ## Real heading
            """;

        var heading = Assert.Single(MarkdownBlockEditor.ReadHeadings(markdown));
        Assert.Equal(2, heading.Level);
        Assert.Equal("Real heading", heading.Text);
    }

    [Fact]
    public void Diff_marks_the_changed_lines_and_stays_empty_for_identical_text()
    {
        var identical = MarkdownBlockEditor.Diff("one\ntwo", "one\ntwo");
        Assert.All(identical, line => Assert.Equal(MarkdownDiffLineKind.Context, line.Kind));

        var changed = MarkdownBlockEditor.Diff("one\ntwo", "one\nthree");
        Assert.Contains(changed, line => line.Prefix == "-" && line.Text == "two");
        Assert.Contains(changed, line => line.Prefix == "+" && line.Text == "three");
        Assert.Contains(changed, line => line.Prefix == " " && line.Text == "one");
    }
}
