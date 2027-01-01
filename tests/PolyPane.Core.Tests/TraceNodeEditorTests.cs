using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceNodeEditorTests
{
    private const string Items = """
        # Requirements

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"Door stop","processes":["SYS.2"],"attributes":{"status":"Draft"}}
        ```

        Body text refers to [[SYS2-001]].

        ```polypane
        {"id":"SYS3-001","kind":"SystemArchitecture","title":"Door controller"}
        ```
        """;

    [Fact]
    public void SetTitle_rewrites_only_the_declared_title()
    {
        var updated = TraceNodeEditor.SetTitle(Items, "SYS2-001", "Door latch");

        Assert.Equal(
            Items.Replace("\"title\":\"Door stop\"", "\"title\":\"Door latch\"", StringComparison.Ordinal),
            updated);
        Assert.Contains("\"attributes\":{\"status\":\"Draft\"}", updated, StringComparison.Ordinal);
        Assert.Contains("[[SYS2-001]]", updated, StringComparison.Ordinal);
        Assert.Contains("\"title\":\"Door controller\"", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void SetTitle_returns_the_input_when_nothing_changes()
    {
        Assert.Same(Items, TraceNodeEditor.SetTitle(Items, "SYS2-001", " Door stop "));
    }

    [Fact]
    public void SetTitle_rejects_blank_titles_and_unknown_ids()
    {
        Assert.Throws<InvalidOperationException>(() => TraceNodeEditor.SetTitle(Items, "SYS2-001", "   "));
        Assert.Throws<InvalidOperationException>(() => TraceNodeEditor.SetTitle(Items, "SYS9-999", "Anything"));
        Assert.Throws<ArgumentException>(() => TraceNodeEditor.SetTitle(Items, string.Empty, "Anything"));
    }

    [Fact]
    public void SetTitle_keeps_the_crlf_style_of_a_windows_file()
    {
        var windows = Items.Replace("\n", "\r\n", StringComparison.Ordinal);

        var updated = TraceNodeEditor.SetTitle(windows, "SYS3-001", "Door controller v2");

        Assert.DoesNotContain("\n", updated.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains(
            windows.Replace("\"title\":\"Door controller\"", "\"title\":\"Door controller v2\"", StringComparison.Ordinal),
            updated,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_deletes_only_the_matching_block_and_one_blank_line()
    {
        const string expected = """
            # Requirements

            Body text refers to [[SYS2-001]].

            ```polypane
            {"id":"SYS3-001","kind":"SystemArchitecture","title":"Door controller"}
            ```
            """;

        Assert.Equal(expected, TraceNodeEditor.Remove(Items, "SYS2-001"));
    }

    [Fact]
    public void Remove_of_the_last_block_keeps_the_prose_spacing()
    {
        var updated = TraceNodeEditor.Remove(Items, "SYS3-001");

        Assert.EndsWith("Body text refers to [[SYS2-001]].", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", updated, StringComparison.Ordinal);
        Assert.Contains("\"title\":\"Door stop\"", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_keeps_the_crlf_style_of_a_windows_file()
    {
        var windows = Items.Replace("\n", "\r\n", StringComparison.Ordinal);

        var updated = TraceNodeEditor.Remove(windows, "SYS2-001");

        Assert.DoesNotContain("\n", updated.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n\r\n\r\n", updated, StringComparison.Ordinal);
        Assert.Contains("Body text refers to [[SYS2-001]].", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_rejects_invalid_and_unknown_ids()
    {
        Assert.Throws<InvalidOperationException>(() => TraceNodeEditor.Remove(Items, "SYS9-999"));
        Assert.Throws<ArgumentException>(() => TraceNodeEditor.Remove(Items, string.Empty));
    }

    [Fact]
    public void SetTitle_keeps_a_multi_line_block_multi_line()
    {
        const string block = """
            ```polypane
            {
              "id": "SYS4-001",
              "title": "Old name"
            }
            ```
            """;

        var updated = TraceNodeEditor.SetTitle(block, "SYS4-001", "New name");

        Assert.Contains("\n  \"id\": \"SYS4-001\"", updated, StringComparison.Ordinal);
        Assert.Contains("\n  \"title\": \"New name\"", updated, StringComparison.Ordinal);
    }
}
