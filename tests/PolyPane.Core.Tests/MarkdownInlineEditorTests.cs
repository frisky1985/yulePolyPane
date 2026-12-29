using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class MarkdownInlineEditorTests
{
    [Fact]
    public void Toggle_bold_wraps_the_selection_and_keeps_it_selected()
    {
        var result = MarkdownInlineEditor.Toggle("the system reacts", 4, 6, MarkdownInlineStyle.Bold);

        Assert.Equal("the **system** reacts", result.Text);
        Assert.Equal(6, result.SelectionStart);
        Assert.Equal(6, result.SelectionLength);
    }

    [Fact]
    public void Toggle_bold_on_styled_selection_removes_the_markers()
    {
        var result = MarkdownInlineEditor.Toggle("the **system** reacts", 6, 6, MarkdownInlineStyle.Bold);

        Assert.Equal("the system reacts", result.Text);
        Assert.Equal(4, result.SelectionStart);
        Assert.Equal(6, result.SelectionLength);
    }

    [Fact]
    public void Toggle_strips_markers_included_in_the_selection()
    {
        var result = MarkdownInlineEditor.Toggle("the **system** reacts", 4, 10, MarkdownInlineStyle.Bold);

        Assert.Equal("the system reacts", result.Text);
        Assert.Equal(4, result.SelectionStart);
        Assert.Equal(6, result.SelectionLength);
    }

    [Fact]
    public void Empty_selection_expands_to_the_word_under_the_caret()
    {
        var result = MarkdownInlineEditor.Toggle("the system reacts", 8, 0, MarkdownInlineStyle.Italic);

        Assert.Equal("the *system* reacts", result.Text);
        Assert.Equal(5, result.SelectionStart);
        Assert.Equal(6, result.SelectionLength);
    }

    [Fact]
    public void Empty_selection_without_a_word_inserts_a_marker_pair()
    {
        var result = MarkdownInlineEditor.Toggle("tail  ", 5, 0, MarkdownInlineStyle.Code);

        Assert.Equal("tail `` ", result.Text);
        Assert.Equal(6, result.SelectionStart);
        Assert.Equal(0, result.SelectionLength);
    }

    [Theory]
    [InlineData(MarkdownInlineStyle.Italic, "the *system* reacts")]
    [InlineData(MarkdownInlineStyle.Strikethrough, "the ~~system~~ reacts")]
    [InlineData(MarkdownInlineStyle.Code, "the `system` reacts")]
    public void Each_style_uses_its_own_markers(MarkdownInlineStyle style, string expected)
    {
        var result = MarkdownInlineEditor.Toggle("the system reacts", 4, 6, style);

        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public void Toggle_clamps_a_selection_outside_the_text()
    {
        var result = MarkdownInlineEditor.Toggle("abc", 99, 5, MarkdownInlineStyle.Bold);

        Assert.Equal("**abc**", result.Text);
        Assert.Equal(2, result.SelectionStart);
        Assert.Equal(3, result.SelectionLength);
    }

    [Fact]
    public void IsActive_reports_styled_selection_on_both_sides()
    {
        Assert.True(MarkdownInlineEditor.IsActive("a **b** c", 4, 1, MarkdownInlineStyle.Bold));
        Assert.True(MarkdownInlineEditor.IsActive("a **b** c", 2, 5, MarkdownInlineStyle.Bold));
        Assert.False(MarkdownInlineEditor.IsActive("a b c", 2, 1, MarkdownInlineStyle.Bold));
        Assert.False(MarkdownInlineEditor.IsActive("a b c", 2, 1, MarkdownInlineStyle.Italic));
    }

    [Fact]
    public void InsertLink_selects_the_url_when_a_label_exists()
    {
        var result = MarkdownInlineEditor.InsertLink("see the spec here", 8, 4);

        Assert.Equal("see the [spec](https://) here", result.Text);
        Assert.Equal(15, result.SelectionStart);
        Assert.Equal(8, result.SelectionLength);
        Assert.Equal("https://", result.Text.Substring(result.SelectionStart, result.SelectionLength));
    }

    [Fact]
    public void InsertLink_selects_the_placeholder_label_when_nothing_is_selected()
    {
        var result = MarkdownInlineEditor.InsertLink("see ", 4, 0);

        Assert.Equal("see [text](https://)", result.Text);
        Assert.Equal(5, result.SelectionStart);
        Assert.Equal(4, result.SelectionLength);
    }

    [Fact]
    public void InsertImage_uses_the_selection_as_alt_text_and_selects_the_path()
    {
        var result = MarkdownInlineEditor.InsertImage("", 0, 0, "assets/arch.png");

        Assert.Equal("![alt](assets/arch.png)", result.Text);
        Assert.Equal("assets/arch.png", result.Text.Substring(result.SelectionStart, result.SelectionLength));

        var labelled = MarkdownInlineEditor.InsertImage("see the diagram", 8, 7, "assets/arch.png");
        Assert.Equal("see the ![diagram](assets/arch.png)", labelled.Text);
        Assert.Equal("assets/arch.png", labelled.Text.Substring(labelled.SelectionStart, labelled.SelectionLength));
    }
}
