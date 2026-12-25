using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using PolyPane.Core.Traceability;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Tests;

public sealed class TraceReviewExportTests
{
    [Fact]
    public async Task Export_writes_html_docx_xlsx_pdf_and_a_hashed_manifest()
    {
        using var temp = new TempDirectory();
        var (baseline, revision) = await CreateBaselineAsync(temp.Root);
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "05-review.md"), "# Changed after freezing\n");
        var exportedAt = new DateTimeOffset(2026, 12, 23, 10, 30, 0, TimeSpan.Zero);

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            Enum.GetValues<TraceExportFormat>(),
            exportedAt);

        Assert.StartsWith(baseline.BaselineId, Path.GetFileName(result.DirectoryPath), StringComparison.Ordinal);
        Assert.Equal(4, result.Files.Count);
        Assert.True(File.Exists(result.ManifestPath));
        Assert.Equal(
            ["trace-review.docx", "trace-review.html", "trace-review.pdf", "trace-review.xlsx"],
            result.Files.Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains(baseline.BaselineId, html, StringComparison.Ordinal);
        Assert.Contains(revision, html, StringComparison.Ordinal);
        Assert.Contains("Approval", html, StringComparison.Ordinal);
        Assert.Contains("Reviewer narrative &lt;keep&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Reviewer narrative <keep>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("```polypane", html, StringComparison.Ordinal);

        using (var word = WordprocessingDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.docx"), false))
        {
            var text = word.MainDocumentPart!.Document.Body!.InnerText;
            Assert.Contains(baseline.BaselineId, text, StringComparison.Ordinal);
            Assert.Contains(revision, text, StringComparison.Ordinal);
            Assert.Contains("Approval", text, StringComparison.Ordinal);
            Assert.Contains("STKH-001", text, StringComparison.Ordinal);
            Assert.Contains("Reviewer narrative <keep>", text, StringComparison.Ordinal);
        }

        using (var sheet = SpreadsheetDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.xlsx"), false))
        {
            var text = sheet.WorkbookPart!.WorksheetParts.Select(part => part.Worksheet.InnerText)
                .Aggregate(string.Concat);
            Assert.Contains(baseline.BaselineId, text, StringComparison.Ordinal);
            Assert.Contains(revision, text, StringComparison.Ordinal);
            Assert.Contains("Approval", text, StringComparison.Ordinal);
            Assert.Contains("STKH-001", text, StringComparison.Ordinal);
        }

        var pdf = await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "trace-review.pdf"));
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF-"u8.ToArray(), pdf[..5]);

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        Assert.Equal(baseline.BaselineId, manifest.RootElement.GetProperty("baselineId").GetString());
        foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var name = file.GetProperty("name").GetString()!;
            var expectedHash = file.GetProperty("sha256").GetString()!;
            var actualHash = TraceBaselineHasher.ComputeSha256(
                await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, name)));
            Assert.Equal(expectedHash, actualHash);
        }
    }

    [Fact]
    public async Task Export_matrix_matches_the_frozen_baseline_and_cross_checks_links()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Xlsx, TraceExportFormat.Pdf],
            new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero));

        var matrix = TraceMatrix.FromBaseline(baseline);
        Assert.Equal(baseline.Nodes.Count, matrix.Rows.Count);
        Assert.True(matrix.FindRow("STKH-001")!["SYS.2"].IsCoverage);
        Assert.True(matrix.FindRow("SYSIT-001")!["SYS.3"].IsSource);

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("Traceability matrix", html, StringComparison.Ordinal);
        Assert.Contains("covers (refines)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("%", SliceMatrixSection(html), StringComparison.Ordinal);

        using var sheet = SpreadsheetDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.xlsx"), false);
        var workbook = sheet.WorkbookPart!.Workbook;
        Assert.Contains("Matrix", workbook.Descendants<S.Sheet>().Select(item => item.Name?.Value));
        var sheetTexts = sheet.WorkbookPart.WorksheetParts
            .Select(part => part.Worksheet.InnerText)
            .ToList();
        Assert.Contains(
            sheetTexts,
            text => text.Contains("SYS.1", StringComparison.Ordinal) &&
                    text.Contains("covers (refines)", StringComparison.Ordinal));

        var pdf = await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "trace-review.pdf"));
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF-"u8.ToArray(), pdf[..5]);
    }

    [Fact]
    public async Task Export_adds_scope_gaps_and_link_evidence_for_auditors()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Xlsx, TraceExportFormat.Pdf],
            new DateTimeOffset(2026, 12, 23, 11, 30, 0, TimeSpan.Zero));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("Coverage scope", html, StringComparison.Ordinal);
        Assert.Contains("of 21 processes", html, StringComparison.Ordinal);
        Assert.Contains("HWE.1", html, StringComparison.Ordinal);
        Assert.Contains("Trace gaps", html, StringComparison.Ordinal);
        Assert.Contains("Link evidence", html, StringComparison.Ordinal);
        Assert.Contains(".md:", html, StringComparison.Ordinal);

        var matrix = TraceMatrix.FromBaseline(baseline);
        var gaps = matrix.Rows
            .SelectMany(row => row.Cells
                .Where(cell => cell.HasGap)
                .Select(cell => (row.Node.Id, cell.Process)))
            .ToList();

        using var sheet = SpreadsheetDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.xlsx"), false);
        var workbook = sheet.WorkbookPart!;
        var names = workbook.Workbook.Sheets!.Elements<S.Sheet>().Select(item => item.Name?.Value).ToList();
        Assert.Contains("Scope", names);
        Assert.Contains("Gaps", names);
        Assert.Contains("Evidence", names);

        var text = workbook.WorksheetParts.Select(part => part.Worksheet.InnerText).Aggregate(string.Concat);
        Assert.Contains("HWE.1", text, StringComparison.Ordinal);
        Assert.Contains(".md:", text, StringComparison.Ordinal);
        foreach (var gap in gaps)
        {
            Assert.Contains(gap.Id, text, StringComparison.Ordinal);
        }

        var pdf = await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "trace-review.pdf"));
        Assert.True(pdf.Length > 1000);
    }

    [Fact]
    public async Task Export_writes_the_coverage_page_sheet_and_manifest_counts()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);
        var coverage = TraceTestCoverage.Build(baseline.ToGraph());

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Xlsx],
            new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        var section = SliceSection(html, "<h2>Test coverage</h2>", "<h2>Managed documents</h2>");
        Assert.Contains(
            System.Net.WebUtility.HtmlEncode(TraceReviewContent.CoverageSummary(coverage)),
            section,
            StringComparison.Ordinal);
        Assert.DoesNotContain("%", section, StringComparison.Ordinal);
        Assert.DoesNotContain("pass rate", section, StringComparison.OrdinalIgnoreCase);

        using var sheet = SpreadsheetDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.xlsx"), false);
        var workbook = sheet.WorkbookPart!;
        var coverageSheet = Assert.Single(
            workbook.Workbook.Sheets!.Elements<S.Sheet>(),
            item => string.Equals(item.Name?.Value, "Coverage", StringComparison.Ordinal));
        var worksheet = ((WorksheetPart)workbook.GetPartById(coverageSheet.Id!)).Worksheet;
        var text = worksheet.InnerText;
        Assert.Contains("Requirement", text, StringComparison.Ordinal);
        foreach (var entry in coverage.Entries)
        {
            Assert.Contains(entry.RequirementId, text, StringComparison.Ordinal);
        }

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        var counts = manifest.RootElement.GetProperty("coverage");
        Assert.Equal(coverage.Covered, counts.GetProperty("covered").GetInt32());
        Assert.Equal(coverage.Failed, counts.GetProperty("failed").GetInt32());
        Assert.Equal(coverage.Blocked, counts.GetProperty("blocked").GetInt32());
        Assert.Equal(coverage.NotRun, counts.GetProperty("notRun").GetInt32());
        Assert.Equal(coverage.Uncovered, counts.GetProperty("uncovered").GetInt32());
    }

    [Fact]
    public void Coverage_csv_repeats_the_counts_and_lists_every_requirement()
    {
        var coverage = new TraceTestCoverage
        {
            Entries =
            [
                new TraceCoverageEntry
                {
                    RequirementId = "SYS-001",
                    State = TraceCoverageState.Covered,
                    TestIds = ["SYSQ-001"]
                },
                new TraceCoverageEntry { RequirementId = "SYS-002", State = TraceCoverageState.Uncovered }
            ],
            Covered = 1,
            Uncovered = 1
        };

        var csv = TraceCoverageExport.RenderCsv(coverage);

        Assert.Contains("# covered=1,failed=0,blocked=0,not_run=0,uncovered=1", csv, StringComparison.Ordinal);
        Assert.Contains("Requirement,State,VerificationTests", csv, StringComparison.Ordinal);
        Assert.Contains("SYS-001,covered,SYSQ-001", csv, StringComparison.Ordinal);
        Assert.Contains("SYS-002,uncovered,", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_writes_the_chain_table_sheet_and_manifest_counts()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);
        var chains = TraceChain.BuildAll(baseline.ToGraph());

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Xlsx],
            new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        var section = SliceSection(html, "<h2>Trace chains</h2>", "<h2>Traceability matrix</h2>");
        Assert.Contains("<th>Requirement</th>", section, StringComparison.Ordinal);
        Assert.Contains("<th>Verification tests</th>", section, StringComparison.Ordinal);
        Assert.Contains("SYSR-001", section, StringComparison.Ordinal);
        Assert.Contains("SWDD-001", section, StringComparison.Ordinal);
        Assert.Contains("UT-001", section, StringComparison.Ordinal);

        using var sheet = SpreadsheetDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.xlsx"), false);
        var workbook = sheet.WorkbookPart!;
        var chainSheet = Assert.Single(
            workbook.Workbook.Sheets!.Elements<S.Sheet>(),
            item => string.Equals(item.Name?.Value, "Chains", StringComparison.Ordinal));
        var text = ((WorksheetPart)workbook.GetPartById(chainSheet.Id!)).Worksheet.InnerText;
        Assert.Contains("Verification tests", text, StringComparison.Ordinal);
        foreach (var chain in chains)
        {
            Assert.Contains(chain.RootId, text, StringComparison.Ordinal);
        }

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        var counts = manifest.RootElement.GetProperty("chains");
        Assert.Equal(chains.Count, counts.GetProperty("requirements").GetInt32());
        Assert.Equal(0, counts.GetProperty("withBreaks").GetInt32());
    }

    private static string SliceSection(string html, string start, string end)
    {
        var from = html.IndexOf(start, StringComparison.Ordinal);
        if (from < 0)
        {
            return string.Empty;
        }

        var to = html.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? html[from..] : html[from..to];
    }

    private static string SliceMatrixSection(string html)
    {
        const string marker = "Traceability matrix";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = html.IndexOf("<h2>Source documents</h2>", start, StringComparison.Ordinal);
        return end < 0 ? html[start..] : html[start..end];
    }

    [Fact]
    public async Task Export_uses_the_frozen_item_set_and_generated_markdown_never_enters_a_scan()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);
        var unrelated = temp.WriteFile("unrelated.md", """
            # Unrelated

            ```polypane
            {"id":"AFTER-001","kind":"SystemRequirement","processes":["SYS.2"]}
            ```
            """);

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html],
            DateTimeOffset.UtcNow);

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("STKH-001", html, StringComparison.Ordinal);
        Assert.DoesNotContain("AFTER-001", html, StringComparison.Ordinal);
        Assert.True(File.Exists(unrelated));

        temp.WriteFile("exports/derived/ignored.md", """
            ```polypane
            {"id":"DERIVED-001","kind":"SystemRequirement","processes":["SYS.2"]}
            ```
            """);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        Assert.Contains(scan.Declarations, node => node.Id == "AFTER-001");
        Assert.DoesNotContain(scan.Declarations, node => node.Id == "DERIVED-001");
    }

    [Fact]
    public async Task Export_rejects_a_baseline_whose_markdown_snapshot_was_tampered_with()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);
        var tampered = baseline with
        {
            SourceDocuments =
            [
                .. baseline.SourceDocuments.Select(document => document with
                {
                    Markdown = document.Markdown + "\nChanged without refreezing."
                })
            ]
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => new TraceReviewExporter(temp.Root).ExportAsync(
            tampered,
            [TraceExportFormat.Pdf],
            DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Export_requires_at_least_one_format()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);

        await Assert.ThrowsAsync<ArgumentException>(() => new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [],
            DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Export_includes_closed_reviews_for_the_same_baseline_only()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root);
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var store = new TraceReviewStore(temp.Root);

        var matching = TraceReview.Create("ASPICE review", baseline, null, "alice", now);
        matching = TraceReview.AddComment(
            matching,
            baseline,
            baseline.Nodes[0].Id,
            TraceReviewCommentKind.Concern,
            "Owner missing.",
            "bob",
            now);
        matching = TraceReview.Close(matching, TraceReviewOutcome.AcceptedWithFollowUp, "Follow up.", "bob", now);
        await store.SaveAsync(matching);

        await store.SaveAsync(TraceReview.Create("Open review", baseline, null, "alice", now));
        var other = TraceReview.Create("Other baseline review", baseline, null, "alice", now) with
        {
            BaselineId = "BL-OTHER",
            BaselineContentHash = "sha256:other"
        };
        await store.SaveAsync(TraceReview.Close(other, TraceReviewOutcome.Accepted, null, "bob", now));

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Pdf],
            now);

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("Reviews", html, StringComparison.Ordinal);
        Assert.Contains("ASPICE review", html, StringComparison.Ordinal);
        Assert.Contains("Owner missing.", html, StringComparison.Ordinal);
        Assert.Contains("AcceptedWithFollowUp", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Open review", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Other baseline review", html, StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        var reviews = manifest.RootElement.GetProperty("reviews").EnumerateArray().ToList();
        var entry = Assert.Single(reviews);
        Assert.Equal(matching.Id, entry.GetProperty("id").GetString());
        var expectedHash = TraceBaselineHasher.ComputeSha256(
            await File.ReadAllBytesAsync(store.GetPath(matching.Id)));
        Assert.Equal(expectedHash, entry.GetProperty("sha256").GetString());
    }

    private static async Task<(TraceBaseline Baseline, string Revision)> CreateBaselineAsync(string root)
    {
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(root, file.Key), file.Value);
        }

        await File.WriteAllTextAsync(Path.Combine(root, "05-review.md"), """
            # Review note

            Reviewer narrative <keep> & approve.

            ```polypane-doc
            {"id":"DOC-REVIEW","title":"Review note","version":"1.0","status":"approved","owner":"qa","approvedBy":"manager","links":["STKH-001"]}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        var graph = TraceGraphBuilder.Build(scan);
        var documents = await new SupDocumentScanner().ScanAsync(root);
        var document = Assert.Single(documents.Documents);
        var freeze = await new TraceBaselineStore(root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero),
            documents.Documents);
        Assert.True(freeze.Frozen);
        Assert.NotEmpty(freeze.Baseline!.SourceDocuments);
        Assert.True(document.IsApproved);
        return (freeze.Baseline, scan.Revision);
    }
}
