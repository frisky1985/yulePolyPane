using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceImpactOverlayTests
{
    [Fact]
    public async Task Overlay_node_states_match_the_impact_list_and_keep_removed_placeholders()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var baselineGraph = await ScanAsync(temp);
        var baseline = TraceBaselineFactory.Create(baselineGraph, "rev-1", null, DateTimeOffset.UnixEpoch);

        temp.WriteFile("sys.md", Block(
            Node("STK-001", "StakeholderRequirement", links: Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", title: "Changed system requirement", links: Links(
                ("allocated_to", "SYSARCH-001"),
                ("allocated_to", "SWE-001"),
                ("verified_by", "SYSTEST-001"))),
            Node("SYSARCH-001", "SystemArchitecture", links: Links(
                ("allocated_to", "SWEARCH-001"),
                ("verified_by", "SYSINT-001"))),
            Node("SYSINT-001", "SystemIntegrationTest"),
            Node("SYSTEST-001", "SystemQualificationTest")));
        temp.WriteFile("ut.md", Block(Node("NEW-TEST-001", "UnitTest")));
        var fresh = await ScanAsync(temp);
        var current = TraceReconciler.Reconcile(baselineGraph, fresh);

        var overlay = TraceImpactOverlayBuilder.Build(baseline, current);
        var report = TraceImpactAnalyzer.Compare(baseline, current);

        var listed = report.Changes.Select(change => change.NodeId)
            .Concat(report.Impacted.Select(item => item.Node.Id))
            .Select(TraceIdentity.CreateKey)
            .ToHashSet(StringComparer.Ordinal);
        var marked = overlay.Nodes
            .Where(node => node.State != TraceImpactNodeState.None)
            .Select(node => TraceIdentity.CreateKey(node.Id))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(listed.OrderBy(id => id, StringComparer.Ordinal), marked.OrderBy(id => id, StringComparer.Ordinal));

        Assert.Contains(overlay.Nodes, node =>
            node.Id == "SYS-001" && node.State == TraceImpactNodeState.Changed);
        Assert.Contains(overlay.Nodes, node =>
            node.Id == "NEW-TEST-001" && node.State == TraceImpactNodeState.Added);

        var removed = Assert.Single(overlay.Nodes, node => node.Id == "UT-001");
        Assert.Equal(TraceImpactNodeState.Removed, removed.State);
        Assert.True(removed.IsPlaceholder);
        Assert.NotNull(removed.Node);
        Assert.Equal(TraceNodeKind.UnitTest, removed.Kind);

        var suspect = overlay.Nodes.Where(node => node.State == TraceImpactNodeState.Suspect).ToList();
        Assert.NotEmpty(suspect);
        Assert.All(suspect, node => Assert.Contains(
            overlay.SuspectPaths,
            item => TraceIdentity.IsSameId(item.Node.Id, node.Id)));
        Assert.Equal(overlay.SuspectPaths.Count, suspect.Count);
        Assert.Contains(overlay.Edges, edge => edge.Removed && edge.Relation.To == "UT-001");
        Assert.Equal(baseline.ContentHash, overlay.BaselineContentHash);
        Assert.Equal(baseline.GraphDigest, overlay.BaselineGraphDigest);
        Assert.Equal(baseline.BaselineId, overlay.BaselineId);
        Assert.True(overlay.HasChanges);
    }

    [Fact]
    public async Task Overlay_layout_places_removed_items_on_their_process_layer()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var baselineGraph = await ScanAsync(temp);
        var baseline = TraceBaselineFactory.Create(baselineGraph, "rev-1", null, DateTimeOffset.UnixEpoch);

        temp.WriteFile("swe.md", Block(
            Node("SWE-001", "SoftwareRequirement", links: Links(
                ("implements", "SWEARCH-001"),
                ("verified_by", "SWETEST-001"))),
            Node("SWEARCH-001", "SoftwareArchitecture", links: Links(
                ("implements", "SWEDD-001"),
                ("verified_by", "SWEINT-001"))),
            Node("SWEDD-001", "SoftwareDetailedDesign", links: Links(("implements", "CODE-001"))),
            Node("CODE-001", "CodeUnit", links: Links(("verified_by", "UT-001"))),
            Node("SWEINT-001", "SoftwareIntegrationTest"),
            Node("SWETEST-001", "SoftwareQualificationTest")));
        temp.WriteFile("ut.md", "# Unit tests moved\n");
        var current = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));

        var overlay = TraceImpactOverlayBuilder.Build(baseline, current);
        var placeholders = overlay.Nodes.Where(node => node.IsPlaceholder).Select(node => node.Node!).ToList();
        Assert.Contains(placeholders, node => node.Id == "UT-001");
        var removedRelations = overlay.Edges.Where(edge => edge.Removed).Select(edge => edge.Relation).ToList();

        var map = VModelLinkLayout.Build(
            current,
            1200,
            VModelLinkLayout.MinimumHeight,
            VModelLinkFilter.All,
            placeholders,
            removedRelations);

        var ut = Assert.Single(map.Nodes, node => node.Id == "UT-001");
        Assert.Equal("SWE.4", ut.Process);
        Assert.Equal(map.Nodes.Count, map.Nodes.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(map.Edges, edge => edge.From == "CODE-001" && edge.To == "UT-001");
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static void WriteChain(TempDirectory temp)
    {
        temp.WriteFile("sys.md", Block(
            Node("STK-001", "StakeholderRequirement", links: Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", links: Links(
                ("allocated_to", "SYSARCH-001"),
                ("allocated_to", "SWE-001"),
                ("verified_by", "SYSTEST-001"))),
            Node("SYSARCH-001", "SystemArchitecture", links: Links(
                ("allocated_to", "SWEARCH-001"),
                ("verified_by", "SYSINT-001"))),
            Node("SYSINT-001", "SystemIntegrationTest"),
            Node("SYSTEST-001", "SystemQualificationTest")));
        temp.WriteFile("swe.md", Block(
            Node("SWE-001", "SoftwareRequirement", links: Links(
                ("implements", "SWEARCH-001"),
                ("verified_by", "SWETEST-001"))),
            Node("SWEARCH-001", "SoftwareArchitecture", links: Links(
                ("implements", "SWEDD-001"),
                ("verified_by", "SWEINT-001"))),
            Node("SWEDD-001", "SoftwareDetailedDesign", links: Links(("implements", "CODE-001"))),
            Node("CODE-001", "CodeUnit", links: Links(("verified_by", "UT-001"))),
            Node("SWEINT-001", "SoftwareIntegrationTest"),
            Node("SWETEST-001", "SoftwareQualificationTest")));
        temp.WriteFile("ut.md", Block(Node("UT-001", "UnitTest")));
    }

    private static string Node(
        string id,
        string kind,
        string? links = null,
        string? title = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"id\":\"").Append(id).Append("\",\"kind\":\"").Append(kind).Append('"');
        if (title is not null)
        {
            builder.Append(",\"title\":\"").Append(title).Append('"');
        }

        if (links is not null)
        {
            builder.Append(",\"links\":").Append(links);
        }

        return builder.Append('}').ToString();
    }

    private static string Links(params (string Type, string Target)[] links)
    {
        var builder = new StringBuilder("[");
        for (var index = 0; index < links.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append("{\"type\":\"").Append(links[index].Type)
                .Append("\",\"target\":\"").Append(links[index].Target).Append("\"}");
        }

        return builder.Append(']').ToString();
    }

    private static string Block(params string[] nodes) =>
        string.Concat(nodes.Select(node => "```polypane\n" + node + "\n```\n\n"));
}
