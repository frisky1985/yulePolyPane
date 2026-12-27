using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class VerificationRunTests
{
    private static TraceVerificationRun Run(
        string runId = "RUN-1",
        string testId = "SYS-001",
        TraceVerificationResult result = TraceVerificationResult.Pass,
        DateTimeOffset? executedAt = null) => new()
    {
        RunId = runId,
        TestId = testId,
        Build = "build-7",
        Commit = "abc123",
        Environment = "ci/linux",
        ExecutedAt = executedAt ?? new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero),
        ExecutedBy = "ci-bot",
        Result = result,
        Source = "gitlab-pipeline"
    };

    [Fact]
    public void Validator_detects_missing_and_tampered_attachments()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("logs/run.txt", "observed log");
        var path = Path.Combine(temp.Root, "logs/run.txt");
        var hash = TraceVerificationRunValidator.ComputeSha256(path);
        var run = Run() with
        {
            AttachmentPath = "logs/run.txt",
            AttachmentSize = new FileInfo(path).Length,
            AttachmentSha256 = hash
        };

        Assert.Empty(TraceVerificationRunValidator.Validate(run, temp.Root));

        var missing = TraceVerificationRunValidator.Validate(
            run with { AttachmentPath = "logs/missing.txt" }, temp.Root);
        Assert.Contains(missing, issue => issue.Code == TraceVerificationRunValidator.AttachmentMissing);

        var badHash = TraceVerificationRunValidator.Validate(
            run with { AttachmentSha256 = new string('0', 64) }, temp.Root);
        Assert.Contains(badHash, issue => issue.Code == TraceVerificationRunValidator.AttachmentHashMismatch);

        var badSize = TraceVerificationRunValidator.Validate(
            run with { AttachmentSize = 1 }, temp.Root);
        Assert.Contains(badSize, issue => issue.Code == TraceVerificationRunValidator.AttachmentSizeMismatch);

        var escape = TraceVerificationRunValidator.Validate(
            run with { AttachmentPath = "../secret.txt" }, temp.Root);
        Assert.Contains(escape, issue => issue.Code == TraceVerificationRunValidator.AttachmentPathInvalid);
    }

    [Fact]
    public void Import_previews_added_unchanged_and_conflicting_runs_without_overwriting()
    {
        var stored = Run();
        var same = JsonSerializer.Serialize(new[] { stored });
        var unchanged = TraceVerificationRunImport.Preview(same, [stored]);
        Assert.Equal(1, unchanged.Unchanged);
        Assert.False(unchanged.HasChanges);

        var changed = Run(result: TraceVerificationResult.Fail);
        var conflict = TraceVerificationRunImport.Preview(JsonSerializer.Serialize(new[] { changed }), [stored]);
        Assert.Equal(1, conflict.Conflicts);
        Assert.False(conflict.HasChanges);
        Assert.Same(stored, TraceVerificationRunImport.Apply(conflict, [stored]).Single());

        var added = Run(runId: "RUN-2", testId: "SYS-002");
        var preview = TraceVerificationRunImport.Preview(
            JsonSerializer.Serialize(new { runs = new[] { added } }),
            [stored]);
        Assert.Equal(1, preview.Added);
        Assert.True(preview.HasChanges);
        Assert.Equal(2, TraceVerificationRunImport.Apply(preview, [stored]).Count);
    }

    [Fact]
    public void Import_reports_duplicate_ids_and_invalid_json()
    {
        var duplicate = TraceVerificationRunImport.Preview(
            JsonSerializer.Serialize(new[] { Run(), Run() with { Result = TraceVerificationResult.Fail } }),
            []);
        Assert.Contains(duplicate.Problems, problem => problem.Contains("more than once", StringComparison.Ordinal));
        Assert.Empty(duplicate.Changes);

        var invalid = TraceVerificationRunImport.Preview("{not json", []);
        Assert.NotEmpty(invalid.Problems);
    }

    [Fact]
    public void Ledger_uses_the_newest_run_per_test()
    {
        var old = Run(runId: "RUN-1", result: TraceVerificationResult.Fail);
        var latest = Run(
            runId: "RUN-2",
            result: TraceVerificationResult.Pass,
            executedAt: old.ExecutedAt.AddHours(1));
        var ledger = TraceVerificationLedger.Build([latest, old], string.Empty);

        Assert.Equal("RUN-2", ledger.Latest("SYS-001")?.RunId);
        Assert.Equal(2, ledger.Runs.Count);
        Assert.Single(ledger.LatestByTest);
    }

    [Fact]
    public async Task Baseline_freezes_runs_and_detects_tampering()
    {
        using var temp = new TempDirectory();
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Root, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var testId = graph.Nodes.First(node => TraceTestCoverage.IsTestKind(node.Kind)).Id;
        var runs = new[] { Run(testId: testId) };
        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero),
            [],
            executionContext: null,
            cancellationToken: default,
            verificationRuns: runs);

        Assert.True(freeze.Frozen);
        var baseline = freeze.Baseline!;
        Assert.Single(baseline.VerificationRuns);
        Assert.True(TraceBaselineHasher.Verify(baseline));

        var tampered = baseline with { VerificationRuns = [Run(testId: testId, result: TraceVerificationResult.Fail)] };
        Assert.False(TraceBaselineHasher.Verify(tampered));

        var package = new TraceReviewPackage
        {
            ProjectName = "demo",
            Baseline = baseline,
            ExportedAt = DateTimeOffset.UtcNow,
            ApprovalSummary = string.Empty,
            SourceDocuments = [],
            ProjectRoot = temp.Root
        };
        var rows = TraceVerificationComparison.Rows(package);
        Assert.Contains(rows, row => row.TestId == testId && row.LatestObserved == "Pass");
        Assert.Contains(rows, row => row.TestId == testId && row.Declared == "pass");
    }

    [Fact]
    public async Task Export_keeps_declared_and_observed_results_separate()
    {
        using var temp = new TempDirectory();
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Root, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var testNode = graph.Nodes.First(node => TraceTestCoverage.IsTestKind(node.Kind));
        var runs = new[] { Run(testId: testNode.Id, result: TraceVerificationResult.Fail) };
        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero),
            [],
            executionContext: null,
            cancellationToken: default,
            verificationRuns: runs);
        Assert.True(freeze.Frozen);

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            freeze.Baseline!,
            [TraceExportFormat.Html, TraceExportFormat.Docx, TraceExportFormat.Xlsx, TraceExportFormat.Pdf],
            new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("Observed verification", html, StringComparison.Ordinal);
        Assert.Contains(testNode.Id, html, StringComparison.Ordinal);
        Assert.Contains("Latest observed", html, StringComparison.Ordinal);

        using (var sheet = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(
                   Path.Combine(result.DirectoryPath, "trace-review.xlsx"),
                   false))
        {
            var names = sheet.WorkbookPart!.Workbook.Sheets!
                .Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>()
                .Select(item => item.Name?.Value)
                .ToList();
            Assert.Contains("Observed Verification", names);
        }

        using (var document = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(
                   Path.Combine(result.DirectoryPath, "trace-review.docx"),
                   false))
        {
            var text = document.MainDocumentPart!.Document.Body!.InnerText;
            Assert.Contains("Observed verification", text, StringComparison.Ordinal);
            Assert.Contains(testNode.Id, text, StringComparison.Ordinal);
        }

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        var verification = manifest.RootElement.GetProperty("verification");
        Assert.Equal(1, verification.GetProperty("runs").GetInt32());
        Assert.Equal(1, verification.GetProperty("observedTests").GetInt32());
        Assert.Equal(0, verification.GetProperty("anomalies").GetInt32());
        Assert.Equal(
            freeze.Baseline!.VerificationRunsSha256,
            verification.GetProperty("sha256").GetString());
    }

    [Fact]
    public void Audit_trends_count_facts_and_connector_staleness_without_a_score()
    {
        var now = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        var entries = new[]
        {
            Entry(1, TraceAuditActions.ApprovalSubmit, now.AddDays(-10)),
            Entry(2, TraceAuditActions.ApprovalDecide, now.AddDays(-9)),
            Entry(3, TraceAuditActions.DocumentTransition, now.AddDays(-8)),
            Entry(4, TraceAuditActions.VerificationImport, now.AddDays(-2)),
            Entry(5, TraceAuditActions.FeishuSync, now.AddDays(-3))
        };

        var trend = TraceAuditTrends.Build(entries, now);
        Assert.Equal(5, trend.Total);
        Assert.Equal(2, trend.ApprovalEvents);
        Assert.Equal(1, trend.DocumentTransitions);
        Assert.Equal(1, trend.VerificationImports);
        Assert.Equal(3, trend.ConnectorStaleDays);
        Assert.Equal(TraceAuditActions.FeishuSync, trend.LastConnectorAction);
        Assert.Contains("audit event", trend.Describe(), StringComparison.Ordinal);
        Assert.DoesNotContain("score", trend.Describe(), StringComparison.OrdinalIgnoreCase);
    }

    private static TraceAuditEntry Entry(long sequence, string action, DateTimeOffset at) => new()
    {
        Sequence = sequence,
        At = at,
        Action = action,
        Target = "demo",
        Actor = "Ada",
        PreviousHash = string.Empty,
        Hash = string.Empty
    };

    [Fact]
    public async Task Store_round_trips_runs_and_reports_malformed_files()
    {
        using var temp = new TempDirectory();
        var run = Run();
        await TraceVerificationRunStore.SaveAsync(temp.Root, [run]);
        var loaded = TraceVerificationRunStore.Load(temp.Root);
        Assert.Single(loaded.Runs);
        Assert.Equal(run.RunId, loaded.Runs[0].RunId);
        Assert.Empty(loaded.Problems);

        temp.WriteFile(TraceVerificationRunStore.RelativePath, "{not json");
        var broken = TraceVerificationRunStore.Load(temp.Root);
        Assert.Empty(broken.Runs);
        Assert.NotEmpty(broken.Problems);
    }
}
