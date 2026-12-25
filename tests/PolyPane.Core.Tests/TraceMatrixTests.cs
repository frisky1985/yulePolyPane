using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceMatrixTests
{
    [Fact]
    public async Task Demo_matrix_has_one_row_per_node_and_the_eleven_process_columns()
    {
        var graph = await ScanDemoAsync();

        var matrix = TraceMatrix.Build(graph);

        Assert.Equal(12, matrix.Rows.Count);
        Assert.Equal(graph.Nodes.Count, matrix.Rows.Count);
        Assert.Equal(TraceProcessValues.All, matrix.Processes);
        Assert.All(matrix.Rows, row =>
        {
            Assert.Equal(TraceProcessValues.All.Count, row.Cells.Count);
            Assert.Equal(TraceProcessValues.All, row.Cells.Select(cell => cell.Process));
        });
        Assert.Equal(11, matrix.ActiveProcesses.Count);
        Assert.DoesNotContain("HWE.1", matrix.ActiveProcesses);
    }

    [Fact]
    public async Task Rows_are_grouped_by_process_then_by_id()
    {
        var graph = await ScanDemoAsync();

        var matrix = TraceMatrix.Build(graph);

        Assert.Equal(
            [
                "STKH-001", "SYSR-001", "SYSA-001", "SYSIT-001", "SYSQ-001",
                "SWER-001", "SWAR-001", "CODE-001", "SWDD-001", "UT-001", "SWIT-001", "SWEQ-001"
            ],
            matrix.Rows.Select(row => row.Node.Id));
    }

    [Fact]
    public async Task Cell_records_self_coverage_source_and_empty_alignments()
    {
        var graph = await ScanDemoAsync();

        var matrix = TraceMatrix.Build(graph);
        var requirement = matrix.FindRow("SYSR-001");
        Assert.NotNull(requirement);

        Assert.True(requirement["SYS.2"].IsSelf);
        Assert.False(requirement["SYS.2"].IsCoverage);
        Assert.False(requirement["SYS.2"].IsSource);

        Assert.True(requirement["SYS.1"].IsSource);
        Assert.Equal([TraceRelationKind.Refines], requirement["SYS.1"].RelationKinds);

        Assert.True(requirement["SYS.3"].IsCoverage);
        Assert.Equal([TraceRelationKind.AllocatedTo], requirement["SYS.3"].RelationKinds);
        Assert.True(requirement["SWE.1"].IsCoverage);
        Assert.True(requirement["SYS.5"].IsCoverage);
        Assert.Equal([TraceRelationKind.VerifiedBy], requirement["SYS.5"].RelationKinds);

        Assert.True(requirement["SWE.4"].IsEmpty);
        Assert.False(requirement["SWE.4"].IsSelf);

        var stakeholder = matrix.FindRow("STKH-001");
        Assert.NotNull(stakeholder);
        Assert.True(stakeholder["SYS.1"].IsSelf);
        Assert.True(stakeholder["SYS.2"].IsCoverage);
        Assert.Equal([TraceRelationKind.Refines], stakeholder["SYS.2"].RelationKinds);
        Assert.True(stakeholder["SYS.3"].IsEmpty);
    }

    [Fact]
    public async Task Demo_matrix_has_no_gaps_and_no_suspect_cells()
    {
        var graph = await ScanDemoAsync();

        var matrix = TraceMatrix.Build(graph);

        Assert.All(matrix.Rows, row =>
        {
            Assert.False(row.HasGap);
            Assert.False(row.HasSuspect);
            Assert.All(row.Cells, cell =>
            {
                Assert.Empty(cell.Gaps);
                Assert.False(cell.IsSuspect);
            });
        });
    }

    [Fact]
    public async Task Missing_links_are_reported_as_gaps_only_in_their_own_process_column()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md", """
            ```polypane
            {"id":"SYSR-001","kind":"SystemRequirement"}
            ```
            """);

        var graph = await ScanAsync(temp);

        var matrix = TraceMatrix.Build(graph);
        var row = Assert.Single(matrix.Rows);
        var cell = row["SYS.2"];

        Assert.True(cell.IsSelf);
        Assert.True(cell.HasGap);
        Assert.Contains(TraceDiagnosticCode.MissingAllocation, cell.Gaps);
        Assert.Contains(TraceDiagnosticCode.MissingVerification, cell.Gaps);
        Assert.Contains(TraceDiagnosticCode.IsolatedNode, cell.Gaps);
        Assert.All(
            row.Cells.Where(candidate => candidate.Process != "SYS.2"),
            candidate => Assert.False(candidate.HasGap));
    }

    [Fact]
    public void Retracted_and_dangling_relations_leave_the_cell_empty()
    {
        var graph = new TraceGraph(
            [Node("SYS-001", TraceNodeKind.SystemRequirement), Node("SWE-001", TraceNodeKind.SoftwareRequirement)],
            [
                new TraceRelation
                {
                    From = "SYS-001",
                    To = "SWE-001",
                    Kind = TraceRelationKind.AllocatedTo,
                    Status = TraceLinkStatus.Retracted
                },
                new TraceRelation
                {
                    From = "SYS-001",
                    To = "MISSING-001",
                    Kind = TraceRelationKind.VerifiedBy
                }
            ]);

        var matrix = TraceMatrix.Build(graph);

        var coverage = matrix.FindRow("SYS-001")!["SWE.1"];
        Assert.False(coverage.IsCoverage);
        Assert.Empty(coverage.RelationKinds);
        Assert.True(coverage.IsEmpty);
        Assert.True(matrix.FindRow("SWE-001")!["SYS.2"].IsEmpty);
    }

    [Fact]
    public void Suspect_relation_marks_both_ends_without_hiding_coverage_or_source()
    {
        var graph = new TraceGraph(
            [Node("SYS-001", TraceNodeKind.SystemRequirement), Node("SWE-001", TraceNodeKind.SoftwareRequirement)],
            [
                new TraceRelation
                {
                    From = "SYS-001",
                    To = "SWE-001",
                    Kind = TraceRelationKind.AllocatedTo,
                    Status = TraceLinkStatus.Suspect
                }
            ]);

        var matrix = TraceMatrix.Build(graph);

        var coverage = matrix.FindRow("SYS-001")!["SWE.1"];
        Assert.True(coverage.IsCoverage);
        Assert.True(coverage.IsSuspect);
        Assert.Equal([TraceRelationKind.AllocatedTo], coverage.RelationKinds);

        var source = matrix.FindRow("SWE-001")!["SYS.2"];
        Assert.True(source.IsSource);
        Assert.True(source.IsSuspect);
        Assert.True(matrix.FindRow("SWE-001")!.HasSuspect);
    }

    [Fact]
    public async Task Matrix_built_from_a_snapshot_matches_the_snapshot_nodes()
    {
        var graph = await ScanDemoAsync();
        var snapshot = TraceSnapshot.Capture(graph, "rev-1", DateTimeOffset.UnixEpoch);

        var matrix = TraceMatrix.FromSnapshot(snapshot);

        Assert.Equal(snapshot.Nodes.Count, matrix.Rows.Count);
        Assert.True(matrix.FindRow("SYSR-001")!["SYS.3"].IsCoverage);
        Assert.True(matrix.FindRow("SYSIT-001")!["SYS.3"].IsSource);
    }

    private static async Task<TraceGraph> ScanDemoAsync()
    {
        using var temp = new TempDirectory();
        var directory = temp.CreateDirectory(DemoTraceProject.FolderName);
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(directory, file.Key), file.Value);
        }

        return await ScanAsync(directory);
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp) =>
        await ScanAsync(temp.Root);

    private static async Task<TraceGraph> ScanAsync(string root)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        return TraceGraphBuilder.Build(scan);
    }

    private static TraceNode Node(string id, TraceNodeKind kind) => new()
    {
        Id = id,
        Kind = kind,
        Source = new TraceSourceLocation("trace.md", 1),
        Revision = "rev-1"
    };
}
