using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceChainTests
{
    [Fact]
    public async Task Chain_walks_from_a_requirement_to_design_code_and_tests()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var chain = TraceChain.Build(graph, "SYSR-001");

        Assert.NotNull(chain);
        Assert.Equal("SYSR-001", chain.RootId);
        Assert.Equal(
            ["SWAR-001", "SWDD-001", "SYSA-001"],
            chain.DesignIds.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(["CODE-001"], chain.CodeIds);
        Assert.Equal(
            ["SWEQ-001", "SWIT-001", "SYSIT-001", "SYSQ-001", "UT-001"],
            chain.TestIds.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(11, chain.Nodes.Count);

        var unitTest = Assert.Single(chain.Nodes, node => node.Id == "UT-001");
        Assert.Equal(TraceChainStage.Test, unitTest.Stage);
        Assert.Equal(TraceRelationKind.VerifiedBy, unitTest.ReachedBy);
        Assert.Equal("CODE-001", unitTest.ParentId);

        // The software requirement reached through allocation stays a requirement member.
        var softwareRequirement = Assert.Single(chain.Nodes, node => node.Id == "SWER-001");
        Assert.Equal(TraceChainStage.Requirement, softwareRequirement.Stage);
        Assert.Equal(TraceRelationKind.AllocatedTo, softwareRequirement.ReachedBy);
        Assert.Equal(1, softwareRequirement.Depth);

        var root = Assert.Single(chain.Nodes, node => node.ReachedBy is null);
        Assert.Equal("SYSR-001", root.Id);
        Assert.Equal(TraceChainStage.Requirement, root.Stage);
    }

    [Fact]
    public async Task A_complete_chain_reports_no_breaks_and_ignores_the_missing_result_warning()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var chain = TraceChain.Build(graph, "SYSR-001")!;

        Assert.False(chain.HasBreaks);
        Assert.Empty(chain.Breaks);
        Assert.Contains(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingTestResult &&
                          diagnostic.NodeId == "SWEQ-001");
    }

    [Fact]
    public async Task A_missing_verification_shows_up_as_a_break_carried_from_the_diagnostics()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);
        var withoutVerification = new TraceGraph(
            graph.Nodes,
            graph.Relations.Where(relation =>
                !(relation.From == "SYSR-001" && relation.Kind == TraceRelationKind.VerifiedBy)));

        var chain = TraceChain.Build(withoutVerification, "SYSR-001")!;

        var chainBreak = Assert.Single(chain.Breaks);
        Assert.Equal("SYSR-001", chainBreak.ItemId);
        Assert.Equal(TraceDiagnosticCode.MissingVerification, chainBreak.Code);
        Assert.Contains(
            withoutVerification.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingVerification &&
                          diagnostic.NodeId == "SYSR-001" &&
                          diagnostic.Message == chainBreak.Summary);
        Assert.DoesNotContain("SYSQ-001", chain.TestIds);
    }

    [Fact]
    public async Task Only_requirements_start_a_chain()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        Assert.Null(TraceChain.Build(graph, "SYSA-001"));
        Assert.Null(TraceChain.Build(graph, "UT-001"));
        Assert.Null(TraceChain.Build(graph, "MISSING-001"));
        Assert.Null(TraceChain.Build(graph, null));
        Assert.NotNull(TraceChain.Build(graph, "STKH-001"));
        Assert.NotNull(TraceChain.Build(graph, "SWER-001"));
    }

    [Fact]
    public void Retracted_links_and_links_to_unsupported_kinds_are_skipped()
    {
        var graph = new TraceGraph(
            [
                Node("REQ-001", TraceNodeKind.SystemRequirement, "SYS.2"),
                Node("DES-001", TraceNodeKind.SystemArchitecture, "SYS.3"),
                Node("EVD-001", TraceNodeKind.Evidence, "SYS.2")
            ],
            [
                new TraceRelation
                {
                    From = "REQ-001",
                    To = "DES-001",
                    Kind = TraceRelationKind.AllocatedTo,
                    Status = TraceLinkStatus.Retracted
                },
                new TraceRelation
                {
                    From = "REQ-001",
                    To = "EVD-001",
                    Kind = TraceRelationKind.Affects,
                    Status = TraceLinkStatus.Active
                }
            ]);

        var chain = TraceChain.Build(graph, "REQ-001")!;

        Assert.Single(chain.Nodes);
        Assert.Empty(chain.DesignIds);
        Assert.DoesNotContain(chain.Nodes, node => node.Id is "DES-001" or "EVD-001");
    }

    [Fact]
    public void A_cycle_is_visited_once()
    {
        var graph = new TraceGraph(
            [
                Node("REQ-001", TraceNodeKind.SystemRequirement, "SYS.2"),
                Node("DES-001", TraceNodeKind.SystemArchitecture, "SYS.3")
            ],
            [
                Relation("REQ-001", "DES-001", TraceRelationKind.AllocatedTo),
                Relation("DES-001", "REQ-001", TraceRelationKind.Implements)
            ]);

        var chain = TraceChain.Build(graph, "REQ-001")!;

        Assert.Equal(["REQ-001", "DES-001"], chain.Nodes.Select(node => node.Id));
    }

    [Fact]
    public void The_depth_limit_stops_a_runaway_chain()
    {
        var nodes = new List<TraceNode> { Node("REQ-000", TraceNodeKind.SystemRequirement, "SYS.2") };
        var relations = new List<TraceRelation>();
        var previous = "REQ-000";
        for (var index = 1; index <= 12; index++)
        {
            var id = $"DES-{index:D3}";
            nodes.Add(Node(id, TraceNodeKind.SystemArchitecture, "SYS.3"));
            relations.Add(Relation(previous, id, TraceRelationKind.AllocatedTo));
            previous = id;
        }

        var chain = TraceChain.Build(new TraceGraph(nodes, relations), "REQ-000")!;

        Assert.Equal(9, chain.Nodes.Count);
        Assert.Equal(8, chain.Nodes.Max(node => node.Depth));
    }

    [Fact]
    public async Task Build_all_returns_one_chain_per_requirement()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var chains = TraceChain.BuildAll(graph);

        Assert.Equal(
            ["STKH-001", "SWER-001", "SYSR-001"],
            chains.Select(chain => chain.RootId).OrderBy(id => id, StringComparer.Ordinal));
        Assert.All(chains, chain => Assert.False(chain.HasBreaks));
        Assert.Equal(
            ["CODE-001"],
            chains.Single(chain => chain.RootId == "SWER-001").CodeIds);
    }

    private static TraceRelation Relation(string from, string to, TraceRelationKind kind) => new()
    {
        From = from,
        To = to,
        Kind = kind,
        Status = TraceLinkStatus.Active
    };

    private static TraceNode Node(string id, TraceNodeKind kind, string process) => new()
    {
        Id = id,
        Kind = kind,
        Title = id,
        Processes = [process],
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
