using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GalaxyLayoutTests
{
    [Fact]
    public async Task Types_group_items_by_kind_and_documents_by_their_declared_kind()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var documents = new[]
        {
            Document("SRS-1", SupDocumentStatus.Approved, "SYS-001"),
            Document("WIKI-1", SupDocumentStatus.Released, "SYS-001") with { Kind = SupDocumentKinds.Wiki }
        };

        var types = TraceKnowledgeGalaxy.DescribeTypes(graph, documents);
        var map = TraceKnowledgeGalaxy.Build(graph, documents, 900);

        Assert.Equal(
            ["item:StakeholderRequirement", "item:SystemRequirement", "item:SystemArchitecture",
             "item:SystemIntegrationTest", "item:SystemQualificationTest",
             "doc:requirement", "doc:wiki"],
            types.Select(type => type.Key));
        Assert.Equal(2, types.Single(type => type.Key == "item:SystemRequirement").Count);
        Assert.Equal(
            "System Requirement",
            types.Single(type => type.Key == "item:SystemRequirement").Label);
        Assert.Equal("Document · wiki", types.Single(type => type.Key == "doc:wiki").Label);
        Assert.True(types.Single(type => type.Key == "doc:wiki").IsDocument);
        Assert.Equal(types.Count, map.Clusters.Count);
        Assert.Equal(8, map.Nodes.Count);
    }

    [Fact]
    public async Task Every_node_sits_inside_its_own_cluster_bubble()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var map = TraceKnowledgeGalaxy.Build(graph, [Document("SRS-1", SupDocumentStatus.Approved, "SYS-001")], 900);

        foreach (var cluster in map.Clusters)
        {
            var members = map.Nodes.Where(node => node.ClusterKey == cluster.Key).ToList();
            Assert.Equal(cluster.Count, members.Count);
            Assert.NotEmpty(members);
            Assert.All(members, node =>
            {
                Assert.InRange(node.X, cluster.X, cluster.X + cluster.Width - TraceKnowledgeGalaxy.NodeWidth);
                Assert.InRange(node.Y, cluster.Y, cluster.Y + cluster.Height - TraceKnowledgeGalaxy.NodeHeight);
            });
        }
    }

    [Fact]
    public async Task Cluster_bubbles_never_overlap_and_stay_inside_the_canvas()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, documents) = await ScanAsync(temp);

        var map = TraceKnowledgeGalaxy.Build(graph, documents, 900);

        for (var outer = 0; outer < map.Clusters.Count; outer++)
        {
            var left = map.Clusters[outer];
            Assert.InRange(left.X, 0, map.Width - left.Width);
            Assert.InRange(left.Y, 0, map.Height - left.Height);
            for (var inner = outer + 1; inner < map.Clusters.Count; inner++)
            {
                var right = map.Clusters[inner];
                var overlaps =
                    left.X < right.X + right.Width &&
                    right.X < left.X + left.Width &&
                    left.Y < right.Y + right.Height &&
                    right.Y < left.Y + left.Height;
                Assert.False(overlaps, $"'{left.Key}' overlaps '{right.Key}'");
            }
        }

        Assert.InRange(map.HubX, 0, map.Width);
        Assert.InRange(map.HubY, 0, map.Height);
    }

    [Fact]
    public async Task The_type_filter_keeps_only_the_selected_cluster()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);

        var map = TraceKnowledgeGalaxy.Build(
            graph,
            [Document("SRS-1", SupDocumentStatus.Approved, "SYS-001")],
            900,
            null,
            new HashSet<string>(["item:SystemRequirement"], StringComparer.Ordinal));

        var cluster = Assert.Single(map.Clusters);
        Assert.Equal("item:SystemRequirement", cluster.Key);
        Assert.Equal(2, cluster.Count);
        Assert.All(map.Nodes, node => Assert.Equal("item:SystemRequirement", node.ClusterKey));
        Assert.True(map.HiddenCount > 0);
        Assert.All(
            map.Edges,
            edge => Assert.Contains(map.Nodes, node => node.Key == edge.From || node.Key == edge.To));
    }

    [Fact]
    public async Task The_layout_is_deterministic()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, documents) = await ScanAsync(temp);

        var first = TraceKnowledgeGalaxy.Build(graph, documents, 900);
        var second = TraceKnowledgeGalaxy.Build(graph, documents, 900);

        Assert.Equal(
            first.Nodes.Select(node => (node.Key, node.X, node.Y)).ToList(),
            second.Nodes.Select(node => (node.Key, node.X, node.Y)).ToList());
        Assert.Equal(
            first.Clusters.Select(cluster => (cluster.Key, cluster.X, cluster.Y, cluster.Width)).ToList(),
            second.Clusters.Select(cluster => (cluster.Key, cluster.X, cluster.Y, cluster.Width)).ToList());
    }

    [Fact]
    public async Task Gaps_match_the_swimlane_map()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var (graph, _) = await ScanAsync(temp);
        var documents = new[] { Document("SRS-1", SupDocumentStatus.Draft, "SYS-001") };

        var lanes = TraceKnowledgeGraph.Build(graph, documents, 900);
        var galaxy = TraceKnowledgeGalaxy.Build(graph, documents, 900);

        Assert.Equal(
            lanes.Nodes.Select(node => (node.Key, node.Gaps)).ToList(),
            galaxy.Nodes.Select(node => (node.Key, node.Gaps)).ToList());
        Assert.Equal(lanes.Edges.Count, galaxy.Edges.Count);
    }

    [Fact]
    public void An_empty_graph_produces_an_empty_map()
    {
        var map = TraceKnowledgeGalaxy.Build(TraceGraph.Empty, [], 800);

        Assert.Empty(map.Clusters);
        Assert.Empty(map.Nodes);
        Assert.Empty(TraceKnowledgeGalaxy.DescribeTypes(TraceGraph.Empty, []));
        Assert.Equal(0, map.HiddenCount);
        Assert.True(map.Width >= TraceKnowledgeGalaxy.MinimumWidth);
    }

    private static async Task<(TraceGraph Graph, IReadOnlyList<SupDocument> Documents)> ScanAsync(TempDirectory temp)
    {
        var graph = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));
        var documents = (await new SupDocumentScanner().ScanAsync(temp.Root)).Documents;
        return (graph, documents);
    }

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
}
