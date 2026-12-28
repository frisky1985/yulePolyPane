using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class KnowledgePageTests
{
    private const string WikiPage = """
        # Logging Convention

        ```polypane-doc
        {"id":"WIKI-LOG","title":"Logging Convention","kind":"wiki","tags":["runtime","conventions"],"owner":"arch","links":["SYSR-001"]}
        ```

        Logs carry a correlation id.
        """;

    [Fact]
    public async Task Wiki_pages_declare_kind_tags_and_no_default_process()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/wiki/logging.md", WikiPage);

        var document = Assert.Single((await new SupDocumentScanner().ScanAsync(temp.Root)).Documents);

        Assert.Equal(SupDocumentKinds.Wiki, document.Kind);
        Assert.True(document.IsWiki);
        Assert.Equal(["runtime", "conventions"], document.Tags);
        Assert.Empty(document.Processes);
        Assert.Equal(["SYSR-001"], document.Links);
    }

    [Fact]
    public async Task Documents_without_kind_stay_requirements_with_the_sup7_default()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/srs.md", """
            ```polypane-doc
            {"id":"SRS-1","version":"1.0","status":"Approved","owner":"qa","approvedBy":"lead"}
            ```
            """);

        var document = Assert.Single((await new SupDocumentScanner().ScanAsync(temp.Root)).Documents);

        Assert.Equal(SupDocumentKinds.Requirement, document.Kind);
        Assert.False(document.IsWiki);
        Assert.Empty(document.Tags);
        Assert.Equal(["SUP.7"], document.Processes);
    }

    [Fact]
    public async Task An_unknown_kind_warns_and_is_treated_as_a_requirement()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/note.md", """
            ```polypane-doc
            {"id":"DOC-1","kind":"wiki-page","version":"1.0","status":"Draft","owner":"qa"}
            ```
            """);

        var result = await new SupDocumentScanner().ScanAsync(temp.Root);
        var document = Assert.Single(result.Documents);

        Assert.Equal(SupDocumentKinds.Requirement, document.Kind);
        Assert.Equal(["SUP.7"], document.Processes);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(TraceDiagnosticCode.UnknownDocumentKind, diagnostic.Code);
        Assert.Equal(TraceDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("wiki-page", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Wiki_pages_do_not_count_as_sup7_evidence()
    {
        var wiki = new SupDocument
        {
            Id = "WIKI-LOG",
            Kind = SupDocumentKinds.Wiki,
            Version = "1.0",
            Status = SupDocumentStatus.Released,
            Owner = "arch",
            ApprovedBy = "lead",
            Source = new TraceSourceLocation("/project/docs/wiki/logging.md", 3),
            Revision = "rev"
        };

        var entries = TraceProcessEvidence.Evaluate([wiki]);

        Assert.Equal(TraceProcessEvidenceState.Missing, entries.First(item => item.SlotId == "SUP.7-CONTROLLED").State);
        Assert.Equal(TraceProcessEvidenceState.Missing, entries.First(item => item.SlotId == "SUP.7-APPROVAL").State);
    }

    [Fact]
    public void Wiki_pages_with_explicit_processes_participate_as_evidence()
    {
        var wiki = new SupDocument
        {
            Id = "WIKI-LOG",
            Kind = SupDocumentKinds.Wiki,
            Version = "1.0",
            Status = SupDocumentStatus.Released,
            Owner = "arch",
            ApprovedBy = "lead",
            Processes = ["SUP.7"],
            Source = new TraceSourceLocation("/project/docs/wiki/logging.md", 3),
            Revision = "rev"
        };

        var entries = TraceProcessEvidence.Evaluate([wiki]);

        Assert.Equal(TraceProcessEvidenceState.Available, entries.First(item => item.SlotId == "SUP.7-CONTROLLED").State);
    }

    [Fact]
    public async Task Wiki_links_are_still_validated_against_the_graph()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/wiki/logging.md", WikiPage);

        var scan = await new SupDocumentScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));
        var diagnostics = SupDocuments.ValidateLinks(scan.Documents, graph);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(TraceDiagnosticCode.UnknownDocumentLink, diagnostic.Code);
        Assert.Contains("SYSR-001", diagnostic.Message, StringComparison.Ordinal);
    }
}
