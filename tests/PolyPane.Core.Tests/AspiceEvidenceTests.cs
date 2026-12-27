using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using PolyPane.Core.Traceability;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Tests;

public sealed class AspiceEvidenceTests
{
    [Fact]
    public void Catalog_covers_twenty_two_processes_with_unique_slots()
    {
        Assert.Equal("ASPICE 3.1", Aspice31EvidenceCatalog.Standard);
        Assert.Equal(22, Aspice31EvidenceCatalog.ProcessNames.Count);
        Assert.Equal(22, Aspice31EvidenceCatalog.ProcessNames.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("SUP.7", Aspice31EvidenceCatalog.ProcessNames);
        Assert.Contains("MAN.3", Aspice31EvidenceCatalog.ProcessNames);
        Assert.Contains("SUP.10", Aspice31EvidenceCatalog.ProcessNames);

        var slots = Aspice31EvidenceCatalog.AllSlots;
        Assert.NotEmpty(slots);
        Assert.Equal(slots.Count, slots.Select(slot => slot.SlotId).Distinct(StringComparer.Ordinal).Count());
        Assert.All(slots, slot =>
        {
            Assert.NotEmpty(slot.GpGroups);
            Assert.All(slot.GpGroups, group => Assert.StartsWith("GP 2.", group, StringComparison.Ordinal));
            Assert.NotEmpty(slot.EvidenceType);
            Assert.NotEmpty(slot.OwnerRole);
            Assert.NotEmpty(slot.Sources);
        });

        // Engineering rules must keep the original fifteen processes.
        Assert.Equal(15, TraceProcessValues.All.Count);
        Assert.DoesNotContain("MAN.3", TraceProcessValues.All);
        Assert.DoesNotContain("SUP.7", TraceProcessValues.All);
    }

    [Fact]
    public void Every_process_lists_the_twelve_gp_practices_without_scoring()
    {
        Assert.Equal(12, Aspice31EvidenceCatalog.GpPractices.Count);
        Assert.Equal(12, Aspice31EvidenceCatalog.GpPractices.Select(gp => gp.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(6, Aspice31EvidenceCatalog.GpPractices.Count(gp => gp.Id.StartsWith("GP 2.1.", StringComparison.Ordinal)));
        Assert.Equal(6, Aspice31EvidenceCatalog.GpPractices.Count(gp => gp.Id.StartsWith("GP 2.2.", StringComparison.Ordinal)));

        Assert.All(Aspice31EvidenceCatalog.Processes, process =>
        {
            Assert.Equal(12, process.GpPractices.Count);
            Assert.All(process.GpPractices, gp =>
            {
                Assert.NotEmpty(gp.Title);
                Assert.NotEmpty(gp.Expectation);
            });
        });

        // The catalog is descriptive: no field carries a score, rating or pass flag.
        var properties = typeof(AspiceGpPractice).GetProperties().Select(property => property.Name).ToList();
        Assert.DoesNotContain("Score", properties);
        Assert.DoesNotContain("Rating", properties);
        Assert.DoesNotContain("Passed", properties);
    }

    [Fact]
    public async Task Scanner_reads_process_evidence_fields()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/risk.md", """
            # Risk register

            ```polypane-doc
            {"id":"RISK-1","version":"1.0","status":"Approved","owner":"risk","approvedBy":"lead","processes":["man.5"],"evidenceType":"risk-register","externalRef":"https://example.invalid/risks"}
            ```
            """);

        var result = await new SupDocumentScanner().ScanAsync(temp.Root);
        var document = Assert.Single(result.Documents);

        Assert.Equal(["MAN.5"], document.Processes);
        Assert.Equal("risk-register", document.EvidenceType);
        Assert.Equal("https://example.invalid/risks", document.ExternalRef);
        Assert.False(document.NotApplicable);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task Scanner_defaults_legacy_documents_to_sup7()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/legacy.md", """
            ```polypane-doc
            {"id":"DOC-LEGACY","version":"1.0","status":"Approved","owner":"qa","approvedBy":"lead"}
            ```
            """);

        var result = await new SupDocumentScanner().ScanAsync(temp.Root);
        var document = Assert.Single(result.Documents);

        Assert.Equal(["SUP.7"], document.Processes);
        Assert.Equal(string.Empty, document.EvidenceType);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task Scanner_reports_unknown_process_and_incomplete_exemption()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/bad.md", """
            ```polypane-doc
            {"id":"DOC-A","version":"1.0","status":"Approved","owner":"qa","processes":["XYZ.9"],"evidenceType":"not-a-type"}
            ```

            ```polypane-doc
            {"id":"DOC-B","version":"1.0","status":"Approved","owner":"","processes":["SUP.9"],"evidenceType":"problem-record","notApplicable":true}
            ```
            """);

        var result = await new SupDocumentScanner().ScanAsync(temp.Root);

        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.UnknownDocumentProcess);
        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.UnknownDocumentEvidenceType);
        Assert.Contains(result.Diagnostics, item => item.Code == TraceDiagnosticCode.IncompleteNotApplicableDocument);
        var document = result.Documents.Single(item => item.Id == "DOC-A");
        Assert.Empty(document.Processes);
    }

    [Fact]
    public void Evidence_states_follow_record_facts()
    {
        var available = Document("MAN.3", "project-plan", SupDocumentStatus.Approved, owner: "pm", approvedBy: "lead");
        var draft = Document("MAN.3", "project-plan", SupDocumentStatus.Draft, owner: "pm");
        var external = Document(
            "MAN.3",
            "project-plan",
            SupDocumentStatus.Approved,
            owner: "pm",
            approvedBy: "lead",
            external: "https://example.invalid/plan");
        var exemption = Document(
            "MAN.5",
            "risk-register",
            SupDocumentStatus.Approved,
            owner: "risk",
            approvedBy: "lead",
            notApplicable: true,
            rationale: "No supplier risks in this project.");
        var incompleteExemption = Document(
            "MAN.5",
            "risk-register",
            SupDocumentStatus.Approved,
            owner: "risk",
            approvedBy: "lead",
            notApplicable: true);

        Assert.Equal(TraceProcessEvidenceState.Available, State([available], "MAN.3-PLAN"));
        Assert.Equal(TraceProcessEvidenceState.NeedsReview, State([draft], "MAN.3-PLAN"));
        Assert.Equal(TraceProcessEvidenceState.NeedsReview, State([external], "MAN.3-PLAN"));
        Assert.Equal(TraceProcessEvidenceState.NotApplicable, State([exemption], "MAN.5-REGISTER"));
        Assert.Equal(TraceProcessEvidenceState.NeedsReview, State([incompleteExemption], "MAN.5-REGISTER"));
        Assert.Equal(TraceProcessEvidenceState.Missing, State([], "MAN.3-PLAN"));
    }

    [Fact]
    public void Legacy_approved_document_satisfies_sup7_slots()
    {
        var released = new SupDocument
        {
            Id = "DOC-1",
            Version = "1.0",
            Status = SupDocumentStatus.Released,
            Owner = "qa",
            ApprovedBy = "lead",
            Source = new TraceSourceLocation("/project/docs/doc.md", 4),
            Revision = "rev"
        };

        var entries = TraceProcessEvidence.Evaluate([released]);

        Assert.Equal(TraceProcessEvidenceState.Available, Find(entries, "SUP.7-CONTROLLED").State);
        Assert.Equal(TraceProcessEvidenceState.Available, Find(entries, "SUP.7-APPROVAL").State);
        Assert.Equal(TraceProcessEvidenceState.Available, Find(entries, "SUP.7-RELEASE").State);
        Assert.Equal(TraceProcessEvidenceState.Missing, Find(entries, "MAN.3-PLAN").State);
    }

    [Fact]
    public void Policy_loads_overrides_and_rejects_unknown_slots()
    {
        var loaded = TraceEvidencePolicy.Parse("""
            {"mode":"block","catalogVersion":"aspice31-evidence-1","slots":{"MAN.5-REVIEW":{"required":false}}}
            """);
        Assert.True(loaded.IsValid);
        Assert.Equal(TraceEvidencePolicyMode.Block, loaded.Policy.Mode);
        Assert.False(loaded.Policy.IsRequired(Aspice31EvidenceCatalog.FindSlot("MAN.5-REVIEW")!));
        Assert.True(loaded.Policy.IsRequired(Aspice31EvidenceCatalog.FindSlot("MAN.5-REGISTER")!));

        var unknownSlot = TraceEvidencePolicy.Parse("""{"mode":"warn","slots":{"NOPE-1":{"required":false}}}""");
        Assert.False(unknownSlot.IsValid);
        Assert.Contains(unknownSlot.Diagnostics, item => item.Code == TraceDiagnosticCode.InvalidEvidencePolicy);

        var unknownMode = TraceEvidencePolicy.Parse("""{"mode":"strict"}""");
        Assert.False(unknownMode.IsValid);

        var broken = TraceEvidencePolicy.Parse("{not json");
        Assert.False(broken.IsValid);

        var missing = TraceEvidencePolicy.Parse(null);
        Assert.True(missing.IsValid);
        Assert.Equal(TraceEvidencePolicyMode.Warn, missing.Policy.Mode);
    }

    [Fact]
    public void Warn_mode_never_blocks_and_block_mode_skips_optional_slots()
    {
        var entries = TraceProcessEvidence.Evaluate([]);
        Assert.Empty(TraceProcessEvidence.GetBlockers(entries, TraceEvidencePolicy.Default));

        var optional = TraceEvidencePolicy.Parse("""{"mode":"block","slots":{"MAN.3-PLAN":{"required":false}}}""");
        Assert.True(optional.IsValid);
        var withOverride = TraceProcessEvidence.Evaluate([], optional.Policy);
        Assert.False(Find(withOverride, "MAN.3-PLAN").Required);

        var blockers = TraceProcessEvidence.GetBlockers(withOverride, optional.Policy);
        Assert.Contains(blockers, item => item.Code == TraceDiagnosticCode.MissingProcessEvidence);
        Assert.DoesNotContain(blockers, item => item.Message.Contains("MAN.3-PLAN", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Baseline_freezes_context_and_replays_without_the_workspace()
    {
        using var temp = new TempDirectory();
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Root, file.Key), file.Value);
        }

        temp.WriteFile("docs/plan.md", """
            # Project plan

            ```polypane-doc
            {"id":"MAN3-PLAN","version":"1.0","status":"Approved","owner":"pm","approvedBy":"lead","processes":["MAN.3"],"evidenceType":"project-plan"}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var documents = (await new SupDocumentScanner().ScanAsync(temp.Root)).Documents;
        var policyJson = """{"mode":"warn"}""";
        var context = TraceBaselineExecutionContext.Create(
            "2.24.0",
            "org-default",
            Aspice31EvidenceCatalog.CatalogVersion,
            """{"rules":"default"}""",
            policyJson);

        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero),
            documents,
            context);

        Assert.True(freeze.Frozen);
        var baseline = freeze.Baseline!;
        Assert.NotNull(baseline.ExecutionContext);
        Assert.NotEmpty(baseline.ProcessEvidence);
        Assert.Equal(
            TraceProcessEvidenceState.Available,
            Find(baseline.ProcessEvidence, "MAN.3-PLAN").State);
        Assert.True(TraceBaselineHasher.Verify(baseline));

        var replay = TraceBaselineRecompute.Verify(baseline);
        Assert.True(replay.IsConsistent);

        // A later workspace policy edit must not change the replay.
        temp.WriteFile(
            TraceEvidencePolicy.RelativePath,
            """{"mode":"block","slots":{"MAN.3-PLAN":{"required":false}}}""");
        Assert.True(TraceBaselineRecompute.Verify(baseline).IsConsistent);

        var tamperedContext = baseline with
        {
            ExecutionContext = baseline.ExecutionContext! with { RuleConfigurationJson = "changed" }
        };
        Assert.False(TraceBaselineHasher.Verify(tamperedContext));

        var tamperedEvidence = baseline with
        {
            ProcessEvidence = [.. baseline.ProcessEvidence.Select(entry =>
                entry.SlotId == "MAN.3-PLAN"
                    ? entry with { State = TraceProcessEvidenceState.Missing }
                    : entry)]
        };
        Assert.False(TraceBaselineHasher.Verify(tamperedEvidence));
    }

    [Fact]
    public async Task Block_mode_stops_freezing_on_required_gaps()
    {
        using var temp = new TempDirectory();
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Root, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var context = TraceBaselineExecutionContext.Create(
            "2.24.0",
            string.Empty,
            Aspice31EvidenceCatalog.CatalogVersion,
            "{}",
            """{"mode":"block"}""");

        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero),
            [],
            context);

        Assert.False(freeze.Frozen);
        Assert.Contains(freeze.Blockers, item => item.Code == TraceDiagnosticCode.MissingProcessEvidence);
    }

    [Fact]
    public async Task Export_writes_process_evidence_pages_and_manifest_hashes()
    {
        using var temp = new TempDirectory();
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Root, file.Key), file.Value);
        }

        temp.WriteFile("docs/plan.md", """
            # Project plan

            ```polypane-doc
            {"id":"MAN3-PLAN","version":"1.0","status":"Approved","owner":"pm","approvedBy":"lead","processes":["MAN.3"],"evidenceType":"project-plan"}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var documents = (await new SupDocumentScanner().ScanAsync(temp.Root)).Documents;
        var context = TraceBaselineExecutionContext.Create(
            "2.24.0",
            "org-default",
            Aspice31EvidenceCatalog.CatalogVersion,
            """{"rules":"default"}""",
            """{"mode":"warn"}""");
        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 27, 11, 0, 0, TimeSpan.Zero),
            documents,
            context);
        var baseline = freeze.Baseline!;

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Xlsx, TraceExportFormat.Pdf],
            new DateTimeOffset(2026, 12, 27, 11, 30, 0, TimeSpan.Zero));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("Process evidence", html, StringComparison.Ordinal);
        Assert.Contains("MAN.3-PLAN", html, StringComparison.Ordinal);
        Assert.Contains("Available", html, StringComparison.Ordinal);
        Assert.Contains("MAN.5-REGISTER", html, StringComparison.Ordinal);
        Assert.Contains(Aspice31EvidenceCatalog.CatalogVersion, html, StringComparison.Ordinal);
        Assert.Contains("Evidence gaps", html, StringComparison.Ordinal);
        Assert.DoesNotContain("compliance score", html, StringComparison.OrdinalIgnoreCase);

        using (var sheet = SpreadsheetDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.xlsx"), false))
        {
            var workbook = sheet.WorkbookPart!;
            var names = workbook.Workbook.Sheets!.Elements<S.Sheet>().Select(item => item.Name?.Value).ToList();
            Assert.Contains("Process Evidence", names);
            Assert.Contains("Evidence Gaps", names);
            var text = workbook.WorksheetParts.Select(part => part.Worksheet.InnerText).Aggregate(string.Concat);
            Assert.Contains("MAN.3-PLAN", text, StringComparison.Ordinal);
            Assert.Contains("MAN.5-REGISTER", text, StringComparison.Ordinal);
        }

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        Assert.Equal(
            Aspice31EvidenceCatalog.CatalogVersion,
            manifest.RootElement.GetProperty("evidenceCatalogVersion").GetString());
        Assert.False(string.IsNullOrEmpty(
            manifest.RootElement.GetProperty("processEvidenceSha256").GetString()));
        Assert.True(manifest.RootElement.GetProperty("processEvidence").GetProperty("available").GetInt32() >= 1);
        Assert.False(string.IsNullOrEmpty(
            manifest.RootElement.GetProperty("executionContextHash").GetString()));
    }

    private static TraceProcessEvidenceState State(
        IReadOnlyList<SupDocument> documents,
        string slotId) => Find(TraceProcessEvidence.Evaluate(documents), slotId).State;

    private static TraceProcessEvidenceEntry Find(
        IReadOnlyList<TraceProcessEvidenceEntry> entries,
        string slotId) =>
        entries.Single(entry => string.Equals(entry.SlotId, slotId, StringComparison.Ordinal));

    private static SupDocument Document(
        string process,
        string evidenceType,
        SupDocumentStatus status,
        string owner = "",
        string approvedBy = "",
        bool notApplicable = false,
        string rationale = "",
        string external = "") => new()
    {
        Id = $"DOC-{process}-{evidenceType}",
        Version = "1.0",
        Status = status,
        Owner = owner,
        ApprovedBy = approvedBy,
        Processes = [process],
        EvidenceType = evidenceType,
        NotApplicable = notApplicable,
        Rationale = rationale,
        ExternalRef = external,
        Source = new TraceSourceLocation("/project/docs/evidence.md", 7),
        Revision = $"rev-{process}"
    };
}
