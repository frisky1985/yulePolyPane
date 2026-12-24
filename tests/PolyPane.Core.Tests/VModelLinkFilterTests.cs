using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class VModelLinkFilterTests
{
    [Fact]
    public async Task One_hop_keeps_the_focus_and_its_direct_neighbours()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            FocusId = "STKH-001",
            Hops = 1
        });

        Assert.Equal(["STKH-001", "SYSR-001"], map.Nodes.Select(node => node.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Single(map.Edges);
        AssertOnlyVisibleEndpoints(map);
    }

    [Fact]
    public async Task Two_hops_reach_transitive_neighbours()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            FocusId = "STKH-001",
            Hops = 2
        });

        Assert.Equal(
            ["STKH-001", "SWER-001", "SYSA-001", "SYSQ-001", "SYSR-001"],
            map.Nodes.Select(node => node.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(4, map.Edges.Count);
        AssertOnlyVisibleEndpoints(map);
    }

    [Fact]
    public async Task Focus_walks_incoming_links_too()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            FocusId = "SYSQ-001",
            Hops = 1
        });

        Assert.Equal(["SYSQ-001", "SYSR-001"], map.Nodes.Select(node => node.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Single(map.Edges);
    }

    [Fact]
    public async Task Relation_filter_drops_links_and_the_nodes_left_without_any()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            Relations = Enum.GetValues<TraceRelationKind>()
                .Where(kind => kind != TraceRelationKind.VerifiedBy)
                .ToHashSet()
        });

        Assert.DoesNotContain(map.Edges, edge => edge.Kind == TraceRelationKind.VerifiedBy);
        Assert.Equal(7, map.Nodes.Count);
        Assert.DoesNotContain(map.Nodes, node => node.Id is "SYSQ-001" or "SYSIT-001" or "SWIT-001" or "UT-001" or "SWEQ-001");
        AssertOnlyVisibleEndpoints(map);
    }

    [Fact]
    public void Status_filter_hides_suspect_links()
    {
        var relation = new TraceRelation
        {
            From = "A-001",
            To = "B-001",
            Kind = TraceRelationKind.AllocatedTo,
            Status = TraceLinkStatus.Suspect
        };
        var graph = new TraceGraph([Node("A-001"), Node("B-001")], [relation]);

        var visible = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            Statuses = new HashSet<TraceLinkStatus> { TraceLinkStatus.Active }
        });
        var all = VModelLinkLayout.Build(graph, 900, 360);

        Assert.Empty(visible.Nodes);
        Assert.Empty(visible.Edges);
        Assert.Single(all.Edges);
        Assert.Equal(TraceLinkStatus.Suspect, all.Edges[0].Status);
    }

    [Fact]
    public void Suspect_link_stays_visible_with_its_status_when_the_filter_allows_it()
    {
        var relation = new TraceRelation
        {
            From = "A-001",
            To = "B-001",
            Kind = TraceRelationKind.VerifiedBy,
            Status = TraceLinkStatus.Suspect
        };
        var graph = new TraceGraph([Node("A-001"), Node("B-001")], [relation]);

        var map = VModelLinkLayout.Build(graph, 900, 360, VModelLinkFilter.All);

        var edge = Assert.Single(map.Edges);
        Assert.Equal(TraceLinkStatus.Suspect, edge.Status);
        Assert.Equal(2, map.Nodes.Count);
    }

    [Fact]
    public async Task Unknown_focus_falls_back_to_the_whole_graph()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            FocusId = "NOPE-404",
            Hops = 2
        });

        Assert.Equal(graph.Nodes.Count, map.Nodes.Count);
        Assert.Equal(graph.Relations.Count, map.Edges.Count);
    }

    [Fact]
    public async Task Zero_hops_means_no_focus_restriction()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            FocusId = "STKH-001",
            Hops = 0
        });

        Assert.Equal(graph.Nodes.Count, map.Nodes.Count);
    }

    [Fact]
    public async Task An_unbounded_hop_radius_keeps_the_whole_upstream_and_downstream_closure()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var closure = VModelLinkLayout.Build(graph, 900, 360, new VModelLinkFilter
        {
            FocusId = "STKH-001",
            Hops = int.MaxValue
        });
        var whole = VModelLinkLayout.Build(graph, 900, 360, VModelLinkFilter.All);

        // The demo graph is a chain, so the closure of one end is the whole graph.
        Assert.Equal(whole.Nodes.Count, closure.Nodes.Count);
        Assert.Equal(whole.Edges.Count, closure.Edges.Count);
        AssertOnlyVisibleEndpoints(closure);
    }

    private static void AssertOnlyVisibleEndpoints(VModelLinkMap map)
    {
        var ids = map.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(map.Edges, edge =>
        {
            Assert.Contains(edge.From, ids);
            Assert.Contains(edge.To, ids);
        });
    }

    private static TraceNode Node(string id) => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = id,
        Processes = ["SYS.2"],
        Source = new TraceSourceLocation("01-sys.md", 1),
        Revision = "r1"
    };

    private static async Task<TraceGraph> ScanDemoAsync(string root)
    {
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(root, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        return TraceGraphBuilder.Build(scan);
    }
}
