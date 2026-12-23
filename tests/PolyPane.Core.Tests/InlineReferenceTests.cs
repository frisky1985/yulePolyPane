using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class InlineReferenceTests
{
    [Fact]
    public async Task Body_reference_links_to_a_target_and_records_owner_and_line()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md",
            Block(Node("SYS-001", "SystemRequirement")) +
            "The braking behaviour is refined by [[SYS-002]].\n\n" +
            Block(Node("SYS-002", "SystemRequirement")));

        var graph = await ScanAsync(temp);

        var reference = Assert.Single(graph.InlineReferences);
        Assert.Equal("SYS-002", reference.TargetId);
        Assert.Equal("SYS-001", reference.OwnerId);
        Assert.Equal("sys.md", Path.GetFileName(reference.Source.FilePath));
        Assert.Equal(5, reference.Source.Line);
        Assert.DoesNotContain(graph.Diagnostics, diagnostic =>
            diagnostic.Code is TraceDiagnosticCode.UnknownInlineReference or TraceDiagnosticCode.SelfInlineReference);
    }

    [Fact]
    public async Task Reference_can_carry_a_custom_label()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md",
            Block(Node("SYS-001", "SystemRequirement")) +
            "See [[SYS-002|the braking specification]] for details.\n\n" +
            Block(Node("SYS-002", "SystemRequirement")));

        var graph = await ScanAsync(temp);

        var reference = Assert.Single(graph.InlineReferences);
        Assert.Equal("SYS-002", reference.TargetId);
        Assert.Equal("the braking specification", reference.Label);
        Assert.Equal("the braking specification", reference.DisplayLabel);
    }

    [Fact]
    public async Task References_inside_code_fences_are_ignored_but_unknown_targets_are_reported()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md",
            Block(Node("SYS-001", "SystemRequirement")) +
            "```\n[[SYS-001]]\n```\n\noutside [[GHOST-1]]\n");

        var graph = await ScanAsync(temp);

        var reference = Assert.Single(graph.InlineReferences);
        Assert.Equal("GHOST-1", reference.TargetId);
        Assert.Contains(graph.Diagnostics, diagnostic =>
            diagnostic.Code == TraceDiagnosticCode.UnknownInlineReference);
    }

    [Fact]
    public async Task Self_reference_is_flagged_but_still_recorded()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md",
            Block(Node("SYS-001", "SystemRequirement")) +
            "This item repeats itself: [[SYS-001]].\n");

        var graph = await ScanAsync(temp);

        var reference = Assert.Single(graph.InlineReferences);
        Assert.Equal("SYS-001", reference.TargetId);
        Assert.Equal("SYS-001", reference.OwnerId);
        Assert.Contains(graph.Diagnostics, diagnostic =>
            diagnostic.Code == TraceDiagnosticCode.SelfInlineReference);
    }

    [Fact]
    public async Task Inline_references_are_queryable_in_both_directions()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md",
            Block(Node("SYS-001", "SystemRequirement")) +
            "Refined by [[SYS-002]].\n\n" +
            Block(Node("SYS-002", "SystemRequirement")));

        var graph = await ScanAsync(temp);

        Assert.Single(graph.GetIncomingReferences("SYS-002"));
        Assert.Single(graph.GetOutgoingReferences("SYS-001"));
        Assert.Empty(graph.GetIncomingReferences("SYS-001"));
        Assert.Empty(graph.GetOutgoingReferences("SYS-002"));
        Assert.Single(graph.GetIncomingReferences("sys-００２"));
    }

    [Fact]
    public async Task Reference_before_any_block_belongs_to_the_document()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md",
            "Overview document, see [[SYS-001]].\n\n" +
            Block(Node("SYS-001", "SystemRequirement")));

        var graph = await ScanAsync(temp);

        var reference = Assert.Single(graph.InlineReferences);
        Assert.Null(reference.OwnerId);
        Assert.DoesNotContain(graph.Diagnostics, diagnostic =>
            diagnostic.Code == TraceDiagnosticCode.SelfInlineReference);
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static string Node(string id, string kind, string? title = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"id\":\"").Append(id).Append("\",\"kind\":\"").Append(kind).Append('"');
        if (title is not null)
        {
            builder.Append(",\"title\":\"").Append(title).Append('"');
        }

        return builder.Append('}').ToString();
    }

    private static string Block(params string[] nodes) =>
        string.Concat(nodes.Select(node => "```polypane\n" + node + "\n```\n\n"));
}
