using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceMarkdownDraftTests
{
    [Fact]
    public void IsChanged_ignores_line_ending_style_only()
    {
        var windows = "# Title\r\n\r\nBody\r\n";
        var unix = "# Title\n\nBody\n";

        Assert.False(TraceMarkdownDraft.IsChanged(windows, unix));
        Assert.True(TraceMarkdownDraft.IsChanged(windows, "# Title\n\nChanged body\n"));
        Assert.True(TraceMarkdownDraft.IsChanged(string.Empty, "\n"));
        Assert.False(TraceMarkdownDraft.IsChanged(null, string.Empty));
    }

    [Fact]
    public void ApplyNewline_restores_the_original_file_style()
    {
        var draft = "# Title\n\n- one\n- two";

        Assert.Equal("# Title\r\n\r\n- one\r\n- two", TraceMarkdownDraft.ApplyNewline(draft, TraceMarkdownDraft.CarriageReturnLineFeed));
        Assert.Equal("# Title\n\n- one\n- two", TraceMarkdownDraft.ApplyNewline(draft, TraceMarkdownDraft.LineFeed));
        Assert.Equal("\r\n", TraceMarkdownDraft.NewlineOf("a\r\nb"));
        Assert.Equal("\n", TraceMarkdownDraft.NewlineOf("a\nb"));
        Assert.Equal("\n", TraceMarkdownDraft.NewlineOf(null));
    }

    [Fact]
    public void SplitLines_drops_one_trailing_newline_and_keeps_inner_blank_lines()
    {
        Assert.Equal(["# Title", "", "Body"], TraceMarkdownDraft.SplitLines("# Title\r\n\r\nBody\r\n"));
        Assert.Equal(["# Title", ""], TraceMarkdownDraft.SplitLines("# Title\n\n"));
        Assert.Equal(["single"], TraceMarkdownDraft.SplitLines("single"));
        Assert.Empty(TraceMarkdownDraft.SplitLines(string.Empty));
    }
}
