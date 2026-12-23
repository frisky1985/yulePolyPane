using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceTableTests
{
    [Fact]
    public async Task Build_projects_ids_titles_attributes_and_gap_counts()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp.Root);

        var rows = TraceTable.Build(graph);

        Assert.Equal(5, rows.Count);
        var requirement = rows.Single(row => row.Id == "SYS-001");
        Assert.Equal("Braking", requirement.Title);
        Assert.Equal("SYS.2", requirement.Processes);
        Assert.Equal("alice", requirement.Owner);
        Assert.Equal("approved", requirement.Status);
        Assert.Equal("test", requirement.Verification);

        var code = rows.Single(row => row.Id == "CODE-001");
        Assert.Equal("alice", code.Owner);
        Assert.Equal(string.Empty, code.Status);

        foreach (var row in rows)
        {
            var expected = graph.Diagnostics.Count(diagnostic =>
                diagnostic.NodeId is not null &&
                TraceIdentity.IsSameId(diagnostic.NodeId, row.Id) &&
                TraceGapCodes.IsGap(diagnostic.Code));
            Assert.Equal(expected, row.GapCount);
        }
    }

    [Fact]
    public async Task Query_searches_titles_ids_owners_and_processes()
    {
        using var temp = new TempDirectory();
        var rows = TraceTable.Build(await ScanAsync(temp.Root));

        Assert.Equal(
            new[] { "CODE-001", "SYS-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Search = "ALICE", Column = TraceTableColumn.Id })
                .Select(row => row.Id));
        Assert.Equal(
            new[] { "SWEQ-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Search = "hil" }).Select(row => row.Id));
        Assert.Equal(
            new[] { "SWE-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Search = "swe.1" }).Select(row => row.Id));
        Assert.Equal(
            new[] { "SWE-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Search = "bob draft" }).Select(row => row.Id));
    }

    [Fact]
    public async Task Query_filters_by_kind_and_process()
    {
        using var temp = new TempDirectory();
        var rows = TraceTable.Build(await ScanAsync(temp.Root));

        Assert.Equal(
            new[] { "CODE-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Kind = TraceNodeKind.CodeUnit }).Select(row => row.Id));
        Assert.Equal(
            new[] { "SWEQ-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Process = "swe.6" }).Select(row => row.Id));
        Assert.Equal(
            new[] { "CODE-001" },
            TraceTable.Apply(rows, new TraceTableQuery
            {
                Kind = TraceNodeKind.CodeUnit,
                Process = "SWE.3"
            }).Select(row => row.Id));
        Assert.Empty(TraceTable.Apply(rows, new TraceTableQuery
        {
            Kind = TraceNodeKind.CodeUnit,
            Process = "SYS.2"
        }));
    }

    [Fact]
    public async Task Query_sorts_by_text_and_kind_in_both_directions()
    {
        using var temp = new TempDirectory();
        var rows = TraceTable.Build(await ScanAsync(temp.Root));

        Assert.Equal(
            new[] { "Wheel speed", "Vehicle test", "HIL test", "Braking", "AbsController" },
            TraceTable.Apply(rows, new TraceTableQuery
            {
                Column = TraceTableColumn.Title,
                Descending = true
            }).Select(row => row.Title));

        Assert.Equal(
            new[] { "SYS-001", "SYSQ-001", "SWE-001", "CODE-001", "SWEQ-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Column = TraceTableColumn.Kind }).Select(row => row.Id));

        Assert.Equal(
            new[] { "CODE-001", "SYS-001", "SWE-001" },
            TraceTable.Apply(rows, new TraceTableQuery { Column = TraceTableColumn.Owner })
                .Where(row => row.Owner.Length > 0)
                .Select(row => row.Id));

        Assert.Equal(
            new[] { "SWEQ-001", "SWE-001" },
            TraceTable.Apply(rows, new TraceTableQuery
            {
                Column = TraceTableColumn.Id,
                Descending = true
            }).Where(row => row.Id.StartsWith("SWE", StringComparison.Ordinal)).Select(row => row.Id));
    }

    private static async Task<TraceGraph> ScanAsync(string root)
    {
        await File.WriteAllTextAsync(Path.Combine(root, "trace.md"), """
            # Requirements

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Braking","processes":["SYS.2"],"attributes":{"owner":"alice","status":"approved","verification":"test"},"links":[{"type":"allocated_to","target":"SWE-001"},{"type":"verified_by","target":"SYSQ-001"}]}
            ```

            ```polypane
            {"id":"SWE-001","kind":"SoftwareRequirement","title":"Wheel speed","processes":["SWE.1"],"attributes":{"owner":"bob","status":"draft"},"links":[{"type":"implements","target":"CODE-001"},{"type":"verified_by","target":"SWEQ-001"}]}
            ```

            ```polypane
            {"id":"CODE-001","kind":"CodeUnit","title":"AbsController","processes":["SWE.3"],"attributes":{"owner":"alice","verification":"inspection"},"links":[]}
            ```

            ```polypane
            {"id":"SYSQ-001","kind":"SystemQualificationTest","title":"Vehicle test","processes":["SYS.5"]}
            ```

            ```polypane
            {"id":"SWEQ-001","kind":"SoftwareQualificationTest","title":"HIL test","processes":["SWE.6"]}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        return TraceGraphBuilder.Build(scan);
    }
}
