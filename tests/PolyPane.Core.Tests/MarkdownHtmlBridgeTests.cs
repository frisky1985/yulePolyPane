using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class MarkdownHtmlBridgeTests
{
    [Theory]
    [InlineData("Plain sentence.", "Plain sentence.")]
    [InlineData("**bold** text", "**bold** text")]
    [InlineData("*italic* text", "*italic* text")]
    [InlineData("~~struck~~", "~~struck~~")]
    [InlineData("`code()` call", "`code()` call")]
    [InlineData("[label](https://example.com/x)", "[label](https://example.com/x)")]
    [InlineData("![shot](assets/a.png)", "![shot](assets/a.png)")]
    [InlineData("mix **bold *and italic*** here", "mix **bold *and italic*** here")]
    [InlineData("key_product_name stays", "key_product_name stays")]
    [InlineData("[REQ-001] reference", "[REQ-001] reference")]
    public void Markdown_survives_a_round_trip_through_html(string markdown, string expected)
    {
        var html = MarkdownHtmlBridge.ToHtml(markdown);
        Assert.Equal(expected, MarkdownHtmlBridge.ToMarkdown(html));
    }

    [Fact]
    public void Markdown_is_rendered_to_inline_html()
    {
        Assert.Equal(
            "The <strong>system</strong> reacts <em>fast</em> and <code>200</code> ms",
            MarkdownHtmlBridge.ToHtml("The **system** reacts *fast* and `200` ms"));
    }

    [Fact]
    public void Links_and_images_become_html_tags()
    {
        Assert.Equal(
            "<a href=\"https://example.com\">spec</a> <img src=\"assets/a.png\" alt=\"shot\">",
            MarkdownHtmlBridge.ToHtml("[spec](https://example.com) ![shot](assets/a.png)"));
    }

    [Fact]
    public void Resolved_images_keep_the_source_path_for_saving()
    {
        var html = MarkdownHtmlBridge.ToHtml(
            "![shot](assets/a.png)",
            source => source == "assets/a.png" ? "data:image/png;base64,AAA" : null);

        Assert.Equal("<img data-src=\"assets/a.png\" src=\"data:image/png;base64,AAA\" alt=\"shot\">", html);
        Assert.Equal("![shot](assets/a.png)", MarkdownHtmlBridge.ToMarkdown(html));
    }

    [Theory]
    [InlineData("<b>bold</b>", "**bold**")]
    [InlineData("<strong>bold</strong>", "**bold**")]
    [InlineData("<i>it</i>", "*it*")]
    [InlineData("<strike>old</strike>", "~~old~~")]
    [InlineData("<code>x</code>", "`x`")]
    [InlineData("<a href=\"u\">label</a>", "[label](u)")]
    [InlineData("<div>first<br>second</div>", "first\nsecond")]
    [InlineData("<span style=\"color:red\">kept</span>", "kept")]
    [InlineData("a &amp; b &lt; c", "a & b < c")]
    [InlineData("<p>  spaced  </p>", "spaced")]
    public void Editor_html_becomes_markdown(string html, string expected)
    {
        Assert.Equal(expected, MarkdownHtmlBridge.ToMarkdown(html));
    }

    [Fact]
    public void Unclosed_tags_still_produce_text_instead_of_throwing()
    {
        Assert.Equal("**half**", MarkdownHtmlBridge.ToMarkdown("<b>half"));
        Assert.Equal("te**xt**", MarkdownHtmlBridge.ToMarkdown("te<b>xt"));
    }

    [Fact]
    public void Html_round_trips_are_stable()
    {
        const string html = "<strong>a</strong> <em>b</em> <code>c</code> <a href=\"u\">d</a>";

        var markdown = MarkdownHtmlBridge.ToMarkdown(html);
        Assert.Equal(markdown, MarkdownHtmlBridge.ToMarkdown(MarkdownHtmlBridge.ToHtml(markdown)));
    }

    [Theory]
    [InlineData("2 * 3 * 4")]
    [InlineData("a_b_c")]
    [InlineData("100% coverage ~~ maybe")]
    public void Ambiguous_text_keeps_its_meaning(string markdown)
    {
        var rendered = MarkdownHtmlBridge.ToMarkdown(MarkdownHtmlBridge.ToHtml(markdown));

        Assert.Equal(
            markdown.Replace("\\", string.Empty),
            rendered.Replace("\\", string.Empty));
    }

    [Fact]
    public void Html_escapes_user_text()
    {
        Assert.Equal("a &amp; b &lt;script&gt;", MarkdownHtmlBridge.EscapeHtml("a & b <script>"));
    }
}
