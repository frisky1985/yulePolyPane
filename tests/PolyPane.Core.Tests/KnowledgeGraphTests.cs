using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class KnowledgeGraphTests
{
    [Fact]
    public async Task Items_are_placed_on_their_process_lanes_in_aspice_order()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, documents) = await ScanAsync(temp);

        var map = TraceKnowledgeGraph.Build(graph, documents, 900);

        Assert.Equal(["SYS.1", "SYS.2", "SYS.3", "SYS.4", "SYS.5"], map.Lanes.Select(lane => lane.Process));
        Assert.Equal(6, map.ItemCount);
        Assert.Equal(graph.Relations.Count, map.Edges.Count);
        Assert.Equal("STK-001", Node(map, "STK-001").Id);
        Assert.Equal("SYS.1", Node(map, "STK-001").Process);
        Assert.Equal(0, Node(map, "STK-001").Lane);
    }

    [Fact]
    public async Task Every_item_reports_a_gap_only_when_a_document_exists()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, documents) = await ScanAsync(temp);

        var withoutDocuments = TraceKnowledgeGraph.Build(graph, documents, 900);
        Assert.All(
            withoutDocuments.Nodes.Where(node => node.Type == TraceKnowledgeNodeType.Item),
            node => Assert.False(node.Gaps.HasFlag(TraceKnowledgeGaps.NoEvidence)));

        var approved = Document("SRS-1", SupDocumentStatus.Approved, "SYS-001");
        var withDocument = TraceKnowledgeGraph.Build(graph, [approved], 900);
        Assert.False(Node(withDocument, "SYS-001").Gaps.HasFlag(TraceKnowledgeGaps.NoEvidence));
        Assert.True(Node(withDocument, "SYS-002").Gaps.HasFlag(TraceKnowledgeGaps.NoEvidence));
    }

    [Fact]
    public async Task A_draft_document_keeps_the_gap_and_is_flagged_itself()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var map = TraceKnowledgeGraph.Build(graph, [Document("SRS-1", SupDocumentStatus.Draft, "SYS-001")], 900);

        Assert.True(Node(map, "SYS-001").Gaps.HasFlag(TraceKnowledgeGaps.NoEvidence));
        var document = Assert.Single(map.Nodes, node => node.Type == TraceKnowledgeNodeType.Document);
        Assert.True(document.Gaps.HasFlag(TraceKnowledgeGaps.UnapprovedDocument));
        Assert.False(document.Gaps.HasFlag(TraceKnowledgeGaps.UnlinkedDocument));
        Assert.Contains(map.Edges, edge => edge.IsDocumentLink && edge.To.EndsWith("SYS-001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Knowledge_pages_never_clear_the_evidence_gap()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var wiki = Document("WIKI-1", SupDocumentStatus.Released, "SYS-001") with { Kind = SupDocumentKinds.Wiki };
        var map = TraceKnowledgeGraph.Build(graph, [wiki], 900);

        Assert.True(Node(map, "SYS-001").Gaps.HasFlag(TraceKnowledgeGaps.NoEvidence));
    }

    [Fact]
    public async Task Unlinked_and_broken_documents_are_flagged_and_draw_no_edge()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var map = TraceKnowledgeGraph.Build(
            graph,
            [Document("SRS-1", SupDocumentStatus.Approved), Document("SRS-2", SupDocumentStatus.Approved, "NOPE-1")],
            900);

        Assert.DoesNotContain(map.Edges, edge => edge.IsDocumentLink);
        Assert.Equal(2, map.DocumentGapCount);
        Assert.All(
            map.Nodes.Where(node => node.Type == TraceKnowledgeNodeType.Document),
            node => Assert.True(node.Gaps.HasFlag(TraceKnowledgeGaps.UnlinkedDocument)));
    }

    [Fact]
    public async Task Documents_sit_in_the_last_lane()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var map = TraceKnowledgeGraph.Build(graph, [Document("SRS-1", SupDocumentStatus.Approved, "SYS-001")], 900);

        var lane = map.Lanes[^1];
        Assert.Equal(TraceKnowledgeGraph.DocumentsLane, lane.Process);
        Assert.True(lane.IsDocumentLane);
        Assert.Equal(1, lane.NodeCount);
    }

    [Fact]
    public async Task Hiding_documents_keeps_item_coordinates()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var documents = new[] { Document("SRS-1", SupDocumentStatus.Approved, "SYS-001") };
        var shown = TraceKnowledgeGraph.Build(graph, documents, 900);
        var hidden = TraceKnowledgeGraph.Build(graph, documents, 900, new TraceKnowledgeFilter { ShowDocuments = false });

        Assert.Equal(0, hidden.DocumentCount);
        Assert.DoesNotContain(hidden.Edges, edge => edge.IsDocumentLink);
        foreach (var node in hidden.Nodes)
        {
            var counterpart = Node(shown, node.Id);
            Assert.Equal(counterpart.X, node.X);
            Assert.Equal(counterpart.Y, node.Y);
        }
    }

    [Fact]
    public async Task Relation_and_status_filters_hide_edges_without_changing_gap_flags()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md", Block(
            Node("STK-001", "StakeholderRequirement", Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", Links(("allocated_to", "SYSARCH-001"))),
            Node("SYSARCH-001", "SystemArchitecture")));
        var (graph, _) = await ScanAsync(temp);

        var all = TraceKnowledgeGraph.Build(graph, [], 900);
        var withoutVerification = TraceKnowledgeGraph.Build(
            graph,
            [],
            900,
            new TraceKnowledgeFilter
            {
                Relations = TraceKnowledgeFilter.AllRelations.Where(kind => kind != TraceRelationKind.Refines).ToHashSet()
            });

        Assert.DoesNotContain(withoutVerification.Edges, edge => edge.Relation == TraceRelationKind.Refines);
        Assert.True(Node(all, "SYS-001").Gaps.HasFlag(TraceKnowledgeGaps.NoVerification));
        Assert.True(Node(withoutVerification, "SYS-001").Gaps.HasFlag(TraceKnowledgeGaps.NoVerification));
    }

    [Fact]
    public async Task Focusing_gaps_keeps_gap_nodes_and_their_neighbours()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var all = TraceKnowledgeGraph.Build(graph, [], 900);
        var focused = TraceKnowledgeGraph.Build(graph, [], 900, new TraceKnowledgeFilter { FocusGaps = true });

        Assert.True(focused.Nodes.Count > 0);
        Assert.True(focused.Nodes.Count < all.Nodes.Count);
        Assert.All(
            focused.Nodes,
            node => Assert.True(
                node.IsGap || focused.Edges.Any(edge => edge.From == node.Key || edge.To == node.Key)));
        Assert.Equal(all.Nodes.Count - focused.Nodes.Count, focused.HiddenCount);
    }

    [Fact]
    public async Task A_lane_wraps_many_items_without_overlapping_them()
    {
        using var temp = new TempDirectory();
        var builder = new StringBuilder();
        for (var index = 0; index < 24; index++)
        {
            builder.Append(Node($"SYS-{index:000}", "SystemRequirement")).Append('\n');
        }

        temp.WriteFile("many.md", Block(builder.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        var (graph, _) = await ScanAsync(temp);

        var map = TraceKnowledgeGraph.Build(graph, [], 700);
        var lane = Assert.Single(map.Lanes);
        Assert.Equal(24, lane.NodeCount);
        Assert.True(lane.Height > TraceKnowledgeGraph.NodeHeight + TraceKnowledgeGraph.LanePadY * 2);

        var rects = map.Nodes
            .Select(node => new KnowledgeRect(node.X, node.Y, TraceKnowledgeGraph.NodeWidth, TraceKnowledgeGraph.NodeHeight))
            .ToList();
        for (var left = 0; left < rects.Count; left++)
        {
            for (var right = left + 1; right < rects.Count; right++)
            {
                Assert.False(rects[left].Intersects(rects[right]));
            }
        }
    }

    [Fact]
    public void An_empty_graph_produces_an_empty_map_and_header_only_csv()
    {
        var map = TraceKnowledgeGraph.Build(TraceGraph.Empty, [], 800);

        Assert.Empty(map.Nodes);
        Assert.Empty(map.Lanes);
        Assert.Equal(0, map.GapCount);

        var csv = TraceKnowledgeExport.RenderCsv(map);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("# items=0,documents=0,gaps=0,links=0", lines[0], StringComparison.Ordinal);
        Assert.Equal("Lane,Type,Id,Title,Status,Gaps", lines[1]);
    }

    [Fact]
    public async Task Csv_lists_every_visible_node_with_its_gaps()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);
        var map = TraceKnowledgeGraph.Build(graph, [Document("SRS-1", SupDocumentStatus.Draft, "SYS-001")], 900);

        var csv = TraceKnowledgeExport.RenderCsv(map);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(map.Nodes.Count + 2, lines.Length);
        var sysLine = Assert.Single(lines, line => line.StartsWith("SYS.2,item,SYS-001,", StringComparison.Ordinal));
        Assert.Contains("no_evidence", sysLine, StringComparison.Ordinal);
        var downstreamLine = Assert.Single(lines, line => line.StartsWith("SYS.2,item,SYS-002,", StringComparison.Ordinal));
        Assert.Contains("no_downstream", downstreamLine, StringComparison.Ordinal);
        var documentLine = Assert.Single(lines, line => line.StartsWith("Documents,document,SRS-1,", StringComparison.Ordinal));
        Assert.Contains("unapproved_document", documentLine, StringComparison.Ordinal);
    }

    private static async Task<(TraceGraph Graph, IReadOnlyList<SupDocument> Documents)> ScanAsync(TempDirectory temp)
    {
        var graph = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));
        var documents = (await new SupDocumentScanner().ScanAsync(temp.Root)).Documents;
        return (graph, documents);
    }

    private static TraceKnowledgeNode Node(TraceKnowledgeMap map, string id) =>
        Assert.Single(map.Nodes, node => node.Type == TraceKnowledgeNodeType.Item && node.Id == id);

    private static SupDocument Document(string id, SupDocumentStatus status, params string[] links) => new()
    {
        Id = id,
        Version = "1.0",
        Status = status,
        Owner = "qa",
        ApprovedBy = "lead",
        Links = links,
        Source = new TraceSourceLocation("/virtual/docs/srs.md", 3),
        Revision = "rev"
    };

    private static void WriteChain(TempDirectory temp)
    {
        temp.WriteFile("sys.md", Block(
            Node("STK-001", "StakeholderRequirement", Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", Links(
                ("allocated_to", "SYSARCH-001"),
                ("allocated_to", "SYS-002"),
                ("verified_by", "SYSTEST-001"))),
            Node("SYS-002", "SystemRequirement", Links(("verified_by", "SYSTEST-001"))),
            Node("SYSARCH-001", "SystemArchitecture", Links(("verified_by", "SYSINT-001"))),
            Node("SYSINT-001", "SystemIntegrationTest"),
            Node("SYSTEST-001", "SystemQualificationTest")));
    }

    private static string Node(string id, string kind, string? links = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"id\":\"").Append(id).Append("\",\"kind\":\"").Append(kind).Append('"');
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

    private sealed record KnowledgeRect(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;

        public double Bottom => Y + Height;

        public bool Intersects(KnowledgeRect other) =>
            X < other.Right - 0.01 &&
            other.X < Right - 0.01 &&
            Y < other.Bottom - 0.01 &&
            other.Y < Bottom - 0.01;
    }
}
