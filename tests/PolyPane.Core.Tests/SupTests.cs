using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class SupTests
{
    [Fact]
    public async Task Scanner_reads_document_blocks_and_ignores_trace_blocks()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/srs.md", """
            # Software Requirements

            ```polypane
            {"id":"SWE-001","kind":"SoftwareRequirement"}
            ```

            ```polypane-doc
            {"id":"SRS-SWE","version":"1.2","status":"Approved","owner":"qa","approvedBy":"lead","links":["SWE-001"]}
            ```
            """);

        var result = await new SupDocumentScanner().ScanAsync(temp.Root);
        var document = Assert.Single(result.Documents);

        Assert.Equal("SRS-SWE", document.Id);
        Assert.Equal("Software Requirements", document.Title);
        Assert.Equal("1.2", document.Version);
        Assert.Equal("v1.2", document.VersionText);
        Assert.Equal(SupDocumentStatus.Approved, document.Status);
        Assert.Equal("qa", document.Owner);
        Assert.Equal("lead", document.ApprovedBy);
        Assert.True(document.IsApproved);
        Assert.Matches("^[0-9a-f]{64}$", document.Revision);
        Assert.Empty(result.Diagnostics);

        var graph = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));
        Assert.True(graph.TryGetNode("SWE-001", out _));
    }

    [Fact]
    public async Task Scanner_reports_document_structure_problems()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("bad.md", """
            ```polypane-doc
            {"id":
            ```

            ```polypane-doc
            {"version":"1.0","status":"Draft"}
            ```

            ```polypane-doc
            {"id":"DOC-X","version":"1.0","status":"Unknown"}
            ```

            ```polypane-doc
            {"id":"DOC-Y","status":"InReview"}
            ```

            ```polypane-doc
            {"id":"DOC-Y","version":"2.0","status":"Approved"}
            ```
            """);

        var result = await new SupDocumentScanner().ScanAsync(temp.Root);

        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.InvalidDocumentJson);
        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.MissingDocumentId);
        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.UnknownDocumentStatus &&
                                                    item.Severity == TraceDiagnosticSeverity.Error);
        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.MissingDocumentVersion &&
                                                    item.Severity == TraceDiagnosticSeverity.Warning);
        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.DuplicateDocumentId);

        var document = Assert.Single(result.Documents);
        Assert.Equal("DOC-Y", document.Id);
        Assert.Equal(string.Empty, document.Version);
        Assert.Equal(SupDocumentStatus.InReview, document.Status);
    }

    [Fact]
    public async Task Unapproved_documents_block_freezing()
    {
        using var temp = new TempDirectory();
        var graph = MinimalGraph();
        var draft = Document("SRS-001", SupDocumentStatus.Draft, "1.0", "rev-a");

        var blockers = TraceBaselineFactory.GetBlockers(graph, [draft]);
        var blocker = Assert.Single(blockers, item => item.Code == TraceDiagnosticCode.UnapprovedDocument);
        Assert.Equal(TraceDiagnosticSeverity.Error, blocker.Severity);
        Assert.Equal("SRS-001", blocker.NodeId);

        var store = new TraceBaselineStore(temp.Root);
        var rejected = await store.FreezeAsync(graph, "rev-1", DateTimeOffset.UnixEpoch, [draft]);

        Assert.False(rejected.Frozen);
        Assert.Contains(rejected.Blockers, item => item.Code == TraceDiagnosticCode.UnapprovedDocument);
        var files = Directory.Exists(store.DirectoryPath)
            ? Directory.GetFiles(store.DirectoryPath, "baseline-*.json")
            : [];
        Assert.Empty(files);

        var approved = draft with { Status = SupDocumentStatus.Approved };
        var frozen = await store.FreezeAsync(graph, "rev-1", DateTimeOffset.UnixEpoch, [approved]);

        Assert.True(frozen.Frozen);
        Assert.Equal(1, frozen.Baseline!.DocumentCount);
        Assert.Equal(SupDocumentStatus.Approved, frozen.Baseline.Documents[0].Status);
        Assert.True(TraceBaselineHasher.Verify(frozen.Baseline));
    }

    [Fact]
    public void Baseline_digest_covers_document_state_and_round_trips()
    {
        var graph = MinimalGraph();
        var document = Document("SRS-001", SupDocumentStatus.Approved, "1.0", "rev-a");
        var baseline = TraceBaselineFactory.Create(
            graph,
            "rev-1",
            null,
            DateTimeOffset.UnixEpoch,
            [document]);

        Assert.True(TraceBaselineHasher.Verify(baseline));

        var statusChanged = baseline with
        {
            Documents = [document with { Status = SupDocumentStatus.Released }]
        };
        Assert.False(TraceBaselineHasher.Verify(statusChanged));

        var contentChanged = baseline with
        {
            Documents = [document with { Revision = "rev-b" }]
        };
        Assert.False(TraceBaselineHasher.Verify(contentChanged));

        var restored = TraceBaselineStore.Deserialize(TraceBaselineStore.Serialize(baseline));
        Assert.Equal(1, restored.DocumentCount);
        Assert.Equal("1.0", restored.Documents[0].Version);
        Assert.Equal(SupDocumentStatus.Approved, restored.Documents[0].Status);
        Assert.True(TraceBaselineHasher.Verify(restored));

        var withoutDocuments = TraceBaselineFactory.Create(graph, "rev-1", null, DateTimeOffset.UnixEpoch);
        Assert.Equal(0, withoutDocuments.DocumentCount);
        Assert.True(TraceBaselineHasher.Verify(withoutDocuments));
    }

    [Fact]
    public void Document_links_are_validated_against_nodes_and_documents()
    {
        var graph = MinimalGraph();
        var document = Document("SRS-001", SupDocumentStatus.Approved, "1.0") with
        {
            Links = ["SYS-001", "DOC-002", "MISSING-9"]
        };
        var other = Document("DOC-002", SupDocumentStatus.Approved, "1.0");

        var warnings = SupDocuments.ValidateLinks([document, other], graph);

        var warning = Assert.Single(warnings);
        Assert.Equal(TraceDiagnosticCode.UnknownDocumentLink, warning.Code);
        Assert.Equal(TraceDiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("SRS-001", warning.NodeId);
        Assert.Contains("MISSING-9", warning.Message);
    }

    [Fact]
    public void Configuration_items_and_status_counts_cover_nodes_and_documents()
    {
        var graph = MinimalGraph();
        var documents = new[]
        {
            Document("SRS-001", SupDocumentStatus.Approved, "1.0"),
            Document("SRS-002", SupDocumentStatus.Draft, "0.1")
        };

        var items = SupConfiguration.Collect(graph, documents);

        Assert.Equal(4, items.Count);
        Assert.Equal(
            ["NODE:SYS-001", "NODE:SYSTEST-001", "DOC:SRS-001", "DOC:SRS-002"],
            items.Select(item => item.Key));
        Assert.Equal(SupConfigurationItemKind.WorkProduct, items[0].Kind);
        Assert.Equal(SupConfigurationItemKind.Document, items[3].Kind);
        Assert.Equal("Draft", items[3].State);

        var status = SupConfiguration.Summarize(graph, documents, baselineCount: 1, evidenceCount: 0);

        Assert.Equal(2, status.WorkProductCount);
        Assert.Equal(2, status.DocumentCount);
        Assert.Equal(1, status.ApprovedDocumentCount);
        Assert.Equal(1, status.UnapprovedDocumentCount);
        Assert.Equal(1, status.DocumentsByStatus[SupDocumentStatus.Draft]);
        Assert.Contains("1 unapproved", status.Summary);
        Assert.Contains("1 baseline(s)", status.Summary);
    }

    [Fact]
    public void Configuration_changes_distinguish_controlled_and_uncontrolled_documents()
    {
        var baselineGraph = BuildGraph(
            ("SYS-001", TraceNodeKind.SystemRequirement, "rev-1"),
            ("SYSTEST-001", TraceNodeKind.SystemQualificationTest, "rev-1"));
        var baselineDocuments = new[]
        {
            Document("SRS-001", SupDocumentStatus.Approved, "1.0", "rev-a")
        };
        var baseline = TraceBaselineFactory.Create(
            baselineGraph,
            "rev-1",
            null,
            DateTimeOffset.UnixEpoch,
            baselineDocuments);

        var currentGraph = BuildGraph(
            ("SYS-001", TraceNodeKind.SystemRequirement, "rev-2"),
            ("NEW-001", TraceNodeKind.UnitTest, "rev-1"));
        var currentDocuments = new[]
        {
            Document("SRS-001", SupDocumentStatus.Draft, "1.1", "rev-b"),
            Document("DOC-NEW", SupDocumentStatus.Approved, "1.0", "rev-c")
        };

        var report = SupConfiguration.CompareToBaseline(baseline, currentGraph, currentDocuments);

        Assert.Equal(baseline.BaselineId, report.BaselineId);
        Assert.Contains(report.Changes, change =>
            change.ItemKind == SupConfigurationItemKind.WorkProduct &&
            change.Id == "SYS-001" &&
            change.Kind == SupConfigurationChangeKind.Modified &&
            !change.Uncontrolled);
        Assert.Contains(report.Changes, change =>
            change.Id == "NEW-001" && change.Kind == SupConfigurationChangeKind.Added);
        Assert.Contains(report.Changes, change =>
            change.Id == "SYSTEST-001" && change.Kind == SupConfigurationChangeKind.Removed);
        Assert.Contains(report.Changes, change =>
            change.ItemKind == SupConfigurationItemKind.Document &&
            change.Id == "SRS-001" &&
            change.Kind == SupConfigurationChangeKind.Modified &&
            change.Uncontrolled);
        Assert.Contains(report.Changes, change =>
            change.Id == "DOC-NEW" && change.Kind == SupConfigurationChangeKind.Added && !change.Uncontrolled);
        Assert.Equal(1, report.UncontrolledCount);
        Assert.Contains("1 uncontrolled", report.Summary);

        var empty = SupConfiguration.CompareToBaseline(null, currentGraph, currentDocuments);
        Assert.False(empty.HasChanges);
        Assert.Null(empty.BaselineId);
    }

    [Fact]
    public async Task Evidence_package_seals_documents_and_stays_compatible_without_them()
    {
        using var temp = new TempDirectory();
        var graph = MinimalGraph();
        var documents = new[] { Document("SRS-001", SupDocumentStatus.Approved, "1.0", "rev-a") };
        var baseline = TraceBaselineFactory.Create(
            graph,
            "rev-1",
            null,
            DateTimeOffset.UnixEpoch,
            documents);
        var store = new TraceEvidenceStore(temp.Root);

        var package = await store.CreateAsync(
            graph,
            "rev-1",
            baseline,
            DateTimeOffset.UnixEpoch,
            documents);

        Assert.Contains(package.Manifest.Files, file => file.Name == "documents.json");
        Assert.True(File.Exists(Path.Combine(package.DirectoryPath, "documents.json")));
        Assert.Equal(
            ["assessment.json", "documents.json", "manifest.json", "manifest.sha256", "snapshot.json"],
            Directory.GetFiles(package.DirectoryPath)
                .Select(Path.GetFileName)
                .OrderBy(name => name, StringComparer.Ordinal));

        var verified = await TraceEvidenceStore.VerifyAsync(package.DirectoryPath);
        Assert.True(verified.IsValid);

        await File.AppendAllTextAsync(
            Path.Combine(package.DirectoryPath, "documents.json"),
            "\n",
            new UTF8Encoding(false));
        var tampered = await TraceEvidenceStore.VerifyAsync(package.DirectoryPath);
        Assert.False(tampered.IsValid);
        Assert.Contains(tampered.Problems, problem => problem.Contains("documents.json"));

        var plain = await store.CreateAsync(graph, "rev-1", baseline, DateTimeOffset.UnixEpoch);
        Assert.DoesNotContain(plain.Manifest.Files, file => file.Name == "documents.json");
        Assert.Equal(
            ["assessment.json", "manifest.json", "manifest.sha256", "snapshot.json"],
            Directory.GetFiles(plain.DirectoryPath)
                .Select(Path.GetFileName)
                .OrderBy(name => name, StringComparer.Ordinal));
        Assert.True((await TraceEvidenceStore.VerifyAsync(plain.DirectoryPath)).IsValid);
    }

    private static SupDocument Document(
        string id,
        SupDocumentStatus status,
        string version,
        string revision = "rev-doc") => new()
    {
        Id = id,
        Title = id,
        Version = version,
        Status = status,
        Source = new TraceSourceLocation("/virtual/doc.md", 1),
        Revision = revision
    };

    private static TraceGraph MinimalGraph() => BuildGraph(
        [
            ("SYS-001", TraceNodeKind.SystemRequirement, "rev-1"),
            ("SYSTEST-001", TraceNodeKind.SystemQualificationTest, "rev-1")
        ],
        verifiedBy: true);

    private static TraceGraph BuildGraph(
        params (string Id, TraceNodeKind Kind, string Revision)[] nodes) =>
        BuildGraph(nodes, verifiedBy: false);

    private static TraceGraph BuildGraph(
        (string Id, TraceNodeKind Kind, string Revision)[] nodes,
        bool verifiedBy)
    {
        var declarations = new List<TraceDeclaration>();
        for (var index = 0; index < nodes.Length; index++)
        {
            var (id, kind, revision) = nodes[index];
            var links = new List<TraceLinkDeclaration>();
            if (verifiedBy && id == "SYS-001")
            {
                links.Add(new TraceLinkDeclaration(TraceRelationKind.VerifiedBy, "SYSTEST-001"));
            }

            declarations.Add(new TraceDeclaration
            {
                Id = id,
                Kind = kind,
                Links = links,
                Source = new TraceSourceLocation($"/virtual/{id}.md", index + 1),
                Revision = revision
            });
        }

        return TraceGraphBuilder.Build(new TraceScanResult
        {
            RootPath = "/virtual",
            Revision = "rev-1",
            Declarations = declarations
        });
    }
}
