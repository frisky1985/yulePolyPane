using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class MarkdownRewriterTests
{
    [Fact]
    public void Plain_reference_becomes_a_link_with_a_resolvable_target()
    {
        var markdown = TraceMarkdownRewriter.Rewrite("See [[SYS-002]] for details.");

        Assert.Contains("[SYS-002](#polypane-SYS-002)", markdown);
        Assert.True(TraceMarkdownRewriter.TryGetReferenceTarget("#polypane-SYS-002", out var target));
        Assert.Equal("SYS-002", target);
    }

    [Fact]
    public void Labelled_reference_keeps_the_label_as_link_text()
    {
        var markdown = TraceMarkdownRewriter.Rewrite("See [[SYSQ-001|the qualification test]] now.");

        Assert.Contains("[the qualification test](#polypane-SYSQ-001)", markdown);
        Assert.True(TraceMarkdownRewriter.TryGetReferenceTarget("#polypane-SYSQ-001", out var target));
        Assert.Equal("SYSQ-001", target);
    }

    [Fact]
    public void References_inside_fenced_code_are_left_untouched()
    {
        var markdown = "```\n[[SYS-002]]\n```\n\nOutside [[SYS-003]]\n";

        var rewritten = TraceMarkdownRewriter.Rewrite(markdown);

        Assert.Contains("```\n[[SYS-002]]\n```", rewritten);
        Assert.Contains("[SYS-003](#polypane-SYS-003)", rewritten);
    }

    [Fact]
    public void Reference_ids_are_escaped_so_the_url_round_trips()
    {
        var markdown = TraceMarkdownRewriter.Rewrite("See [[REQ 001|x]].");

        Assert.Contains("(#polypane-REQ%20001)", markdown);
        Assert.True(TraceMarkdownRewriter.TryGetReferenceTarget("#polypane-REQ%20001", out var target));
        Assert.Equal("REQ 001", target);
        Assert.False(TraceMarkdownRewriter.TryGetReferenceTarget("https://example.com", out _));
    }
}
