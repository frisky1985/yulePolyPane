using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceabilityTests
{
    [Fact]
    public void Business_codes_normalize_width_case_and_whitespace()
    {
        Assert.Equal("REQ-001", TraceIdentity.Normalize("  ＲＥＱ－００１  "));
        Assert.Equal(TraceIdentity.CreateKey("REQ－001"), TraceIdentity.CreateKey("req-001"));
        Assert.True(TraceIdentity.IsSameId("SYS.REQ-01", "sys.req－01"));
        Assert.False(TraceIdentity.IsSameId("REQ-001", "REQ-002"));
    }

    [Fact]
    public async Task Node_identity_survives_a_move_while_content_changes_create_a_new_revision()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("requirements.md", Block(Node("SYS-001", "SystemRequirement")));
        var first = await ScanAsync(temp);

        File.Move(Path.Combine(temp.Root, "requirements.md"), Path.Combine(temp.Root, "moved.md"));
        var afterMove = await ScanAsync(temp);

        var original = Assert.Single(first.Nodes);
        var moved = Assert.Single(afterMove.Nodes);
        Assert.Equal(original.Id, moved.Id);
        Assert.Equal(original.Revision, moved.Revision);
        Assert.NotEqual(original.Source.FilePath, moved.Source.FilePath);

        temp.WriteFile("moved.md", Block(Node("SYS-001", "SystemRequirement", title: "Edited requirement")));
        var afterEdit = await ScanAsync(temp);

        var edited = Assert.Single(afterEdit.Nodes);
        Assert.Equal(original.Id, edited.Id);
        Assert.NotEqual(original.Revision, edited.Revision);
    }

    [Fact]
    public async Task One_edge_is_queryable_in_both_directions_without_a_stored_reverse_copy()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "SWE-001"))),
            Node("SWE-001", "SoftwareRequirement")));

        var graph = await ScanAsync(temp);

        var downstream = Assert.Single(graph.GetDirectDownstream("sys-001"));
        Assert.Equal("SWE-001", downstream.End.Id);
        Assert.Equal(TraceRelationKind.AllocatedTo, Assert.Single(downstream.Relations).Kind);

        var upstream = Assert.Single(graph.GetDirectUpstream("swE-001"));
        Assert.Equal("SYS-001", upstream.Start.Id);
        Assert.Single(graph.Relations);
    }

    [Fact]
    public async Task Transitive_traversal_terminates_on_cycles_and_returns_paths()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("A", "SystemRequirement", links: Links(("refines", "B"))),
            Node("B", "SystemArchitecture", links: Links(("refines", "C"))),
            Node("C", "SoftwareRequirement", links: Links(("refines", "A")))));

        var graph = await ScanAsync(temp);
        var downstream = graph.GetTransitiveDownstream("A");

        Assert.Equal(2, downstream.Count);
        Assert.Contains(downstream, path => path.Describe() == "A --refines--> B --refines--> C");
        Assert.All(downstream, path => Assert.True(path.Depth <= 2));
        Assert.Equal(2, graph.GetTransitiveUpstream("C").Count);
    }

    [Fact]
    public async Task Changed_upstream_revision_marks_relations_suspect_but_not_old_snapshots()
    {
        using var temp = new TempDirectory();
        var requirementPath = temp.WriteFile("sys.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "SWE-001")))));
        temp.WriteFile("swe.md", Block(Node("SWE-001", "SoftwareRequirement")));

        var first = await ScanAsync(temp);
        var snapshot = TraceSnapshot.Capture(first, "rev-1", DateTimeOffset.UnixEpoch);
        Assert.Equal(TraceLinkStatus.Active, Assert.Single(snapshot.Relations).Status);

        temp.WriteFile("sys.md", Block(
            Node("SYS-001", "SystemRequirement", title: "Revised allocation", links: Links(("allocated_to", "SWE-001")))));
        var second = await ScanAsync(temp);
        var reconciled = TraceReconciler.Reconcile(first, second);

        var relation = Assert.Single(reconciled.Relations);
        Assert.Equal(TraceLinkStatus.Suspect, relation.Status);
        Assert.Contains(reconciled.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.SuspectRelation);

        Assert.Equal(TraceLinkStatus.Active, Assert.Single(snapshot.Relations).Status);
        Assert.NotEqual(
            Assert.Single(first.Nodes, node => node.Id == "SYS-001").Revision,
            Assert.Single(second.Nodes, node => node.Id == "SYS-001").Revision);
    }

    [Fact]
    public async Task Removed_relations_are_retracted_instead_of_deleted()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "SWE-001"))),
            Node("SWE-001", "SoftwareRequirement")));
        var first = await ScanAsync(temp);

        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement"),
            Node("SWE-001", "SoftwareRequirement")));
        var second = await ScanAsync(temp);
        var reconciled = TraceReconciler.Reconcile(first, second);

        Assert.Equal(TraceLinkStatus.Retracted, Assert.Single(reconciled.Relations).Status);
    }

    [Fact]
    public async Task A_relation_recorded_after_the_upstream_change_is_not_suspect()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement"),
            Node("SWE-001", "SoftwareRequirement")));
        var first = await ScanAsync(temp);

        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement", title: "Revised allocation", links: Links(("allocated_to", "SWE-001"))),
            Node("SWE-001", "SoftwareRequirement")));
        var second = await ScanAsync(temp);
        var reconciled = TraceReconciler.Reconcile(first, second);

        Assert.Equal(TraceLinkStatus.Active, Assert.Single(reconciled.Relations).Status);
    }

    [Fact]
    public async Task Validation_reports_duplicate_ids_dangling_targets_missing_links_and_isolated_nodes()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("duplicates.md", Block(
            Node("DUP-001", "SoftwareRequirement", links: Links(("verified_by", "TEST-001"))),
            Node("DUP-001", "SoftwareRequirement")));
        temp.WriteFile("dangling.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "MISSING-001")))));
        temp.WriteFile("isolated.md", Block(Node("CODE-001", "CodeUnit")));

        var graph = await ScanAsync(temp);
        var codes = graph.Diagnostics.Select(diagnostic => diagnostic.Code).ToHashSet();

        Assert.Contains(TraceDiagnosticCode.DuplicateId, codes);
        Assert.Contains(TraceDiagnosticCode.DanglingTarget, codes);
        Assert.Contains(TraceDiagnosticCode.MissingVerification, codes);
        Assert.Contains(TraceDiagnosticCode.IsolatedNode, codes);
    }

    [Fact]
    public async Task Scanner_reads_polypane_blocks_only_and_keeps_going_after_invalid_json()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("requirements.md", """
            # System requirements

            ```json
            {"id": "NOT-TRACED", "kind": "SystemRequirement"}
            ```

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"allocated_to","target":"SWE-001"}]}
            ```
            """);
        temp.WriteFile("broken.md", """
            ```polypane
            {"id": ,
            ```
            """);
        temp.WriteFile("software.md", Block(Node("SWE-001", "SoftwareRequirement", processes: """["SWE.1"]""")));

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);

        Assert.Equal(2, scan.Declarations.Count);
        Assert.Equal("System requirements", graph.Nodes.Single(node => node.Id == "SYS-001").Title);
        Assert.Contains(scan.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidJson);
        Assert.DoesNotContain(graph.Nodes, node => node.Id == "NOT-TRACED");
        Assert.Equal(new[] { "SYS.2" }, graph.Nodes.Single(node => node.Id == "SYS-001").Processes);
    }

    [Fact]
    public async Task Snapshot_round_trips_through_json_and_is_not_mutated_by_later_scans()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "SWE-001"))),
            Node("SWE-001", "SoftwareRequirement")));
        var graph = await ScanAsync(temp);
        var snapshot = TraceSnapshot.Capture(graph, "rev-1", DateTimeOffset.UnixEpoch);

        var json = TraceSnapshotStore.Serialize(snapshot);
        var restored = TraceSnapshotStore.Deserialize(json);

        Assert.Equal(json, TraceSnapshotStore.Serialize(restored));
        Assert.Equal(snapshot.Revision, restored.Revision);
        Assert.Equal(TraceLinkStatus.Active, Assert.Single(restored.Relations).Status);

        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement", title: "Changed", links: Links(("allocated_to", "SWE-001"))),
            Node("SWE-001", "SoftwareRequirement")));
        var second = await ScanAsync(temp);
        _ = TraceReconciler.Reconcile(graph, second);

        Assert.Equal(TraceLinkStatus.Active, Assert.Single(snapshot.Relations).Status);
        Assert.Equal(json, TraceSnapshotStore.Serialize(snapshot));
    }

    [Fact]
    public async Task Snapshot_store_writes_one_atomic_file_and_loads_the_latest()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(Node("SYS-001", "SystemRequirement", links: Links(("verified_by", "TEST-001"))),
            Node("TEST-001", "SystemQualificationTest")));
        var graph = await ScanAsync(temp);
        var store = new TraceSnapshotStore(temp.Root);

        var first = TraceSnapshot.Capture(graph, "rev-1", DateTimeOffset.UnixEpoch);
        var second = TraceSnapshot.Capture(graph, "rev-2", DateTimeOffset.UnixEpoch.AddMinutes(1));
        await store.SaveAsync(first);
        await store.SaveAsync(second);

        var files = Directory.GetFiles(store.DirectoryPath);
        Assert.Equal(2, files.Length);
        Assert.DoesNotContain(files, file => file.EndsWith(".tmp", StringComparison.Ordinal));

        var latest = await store.LoadLatestAsync();
        Assert.NotNull(latest);
        Assert.Equal("rev-2", latest.Revision);
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static string Node(
        string id,
        string kind,
        string? links = null,
        string? processes = null,
        string? title = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"id\":\"").Append(id).Append("\",\"kind\":\"").Append(kind).Append('"');
        if (title is not null)
        {
            builder.Append(",\"title\":\"").Append(title).Append('"');
        }

        if (processes is not null)
        {
            builder.Append(",\"processes\":").Append(processes);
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
