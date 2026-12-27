using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PolyPane.Core.Team;
using PolyPane.Core.Traceability;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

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
        Assert.Contains("of 22 processes", html, StringComparison.Ordinal);
        Assert.Contains("SUP.7", html, StringComparison.Ordinal);
        Assert.Contains("Process evidence", html, StringComparison.Ordinal);
        Assert.Contains("Evidence gaps", html, StringComparison.Ordinal);
        Assert.Contains("not a compliance certification", html, StringComparison.Ordinal);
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

    [Fact]
    public async Task Export_publishes_formal_markdown_shared_sections_and_docx_release_parts()
    {
        using var temp = new TempDirectory();
        var (baseline, revision) = await CreateBaselineAsync(temp.Root, "aspice-baseline");

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Docx, TraceExportFormat.Pdf],
            new DateTimeOffset(2026, 12, 27, 14, 15, 0, TimeSpan.Zero));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "trace-review.html"));
        Assert.Contains("<section class=\"cover\">", html, StringComparison.Ordinal);
        var cover = SliceSection(html, "<section class=\"cover\">", "<h2>Review metadata</h2>");
        Assert.Contains("data:image/png;base64,", cover, StringComparison.Ordinal);
        Assert.Contains("ASPICE engineering traceability review", html, StringComparison.Ordinal);
        Assert.Contains($"PP-TRACE-{baseline.BaselineId}", html, StringComparison.Ordinal);
        Assert.Contains("Publication date", html, StringComparison.Ordinal);
        Assert.Contains("2026-12-27", html, StringComparison.Ordinal);
        Assert.Contains(
            $"{baseline.Documents.Count(document => document.IsApproved)}/{baseline.Documents.Count} managed documents approved",
            html,
            StringComparison.Ordinal);
        Assert.Contains("<h2>Review metadata</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<h2>Declaration sources</h2>", html, StringComparison.Ordinal);
        Assert.Contains("05-review.md:", html, StringComparison.Ordinal);
        Assert.Contains(revision, html, StringComparison.Ordinal);

        var source = SliceSection(html, "<h2>Source documents</h2>", "<h2>Declaration sources</h2>");
        Assert.Contains("<h4>Detailed review</h4>", source, StringComparison.Ordinal);
        Assert.Contains("<th>Alpha</th>", source, StringComparison.Ordinal);
        Assert.Contains("<th>Beta</th>", source, StringComparison.Ordinal);
        Assert.Contains("<ol>", source, StringComparison.Ordinal);
        Assert.Contains("<li>First step</li>", source, StringComparison.Ordinal);
        Assert.Contains("<blockquote>", source, StringComparison.Ordinal);
        Assert.Contains("Quoted reviewer evidence.", source, StringComparison.Ordinal);
        Assert.Contains("language-csharp", source, StringComparison.Ordinal);
        Assert.Contains("var approved = true;", source, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", source, StringComparison.Ordinal);
        Assert.Contains("Reviewer narrative &lt;keep&gt; &amp; approve.", source, StringComparison.Ordinal);
        Assert.DoesNotContain("```", source, StringComparison.Ordinal);
        Assert.DoesNotContain("| Alpha |", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\"id\":\"DOC-REVIEW\"", source, StringComparison.Ordinal);

        using (var word = WordprocessingDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.docx"), false))
        {
            var main = word.MainDocumentPart!;
            var text = main.Document.Body!.InnerText;
            var styles = main.StyleDefinitionsPart!.Styles!.Descendants<W.Style>()
                .Select(style => style.StyleId?.Value)
                .ToList();
            Assert.All(
                main.Document.Body.Descendants<W.TableRow>(),
                row => Assert.NotNull(row.TableRowProperties?.GetFirstChild<W.CantSplit>()));
            Assert.Contains("Title", styles);
            Assert.Contains("Heading1", styles);
            Assert.Contains("BodyText", styles);
            Assert.Contains("TableText", styles);
            Assert.Contains("Code", styles);
            Assert.Contains("Quote", styles);
            Assert.NotNull(main.NumberingDefinitionsPart);
            Assert.NotEmpty(main.HeaderParts);
            Assert.NotEmpty(main.FooterParts);
            Assert.True(main.ImageParts.Count() >= 2);
            Assert.Contains(main.HeaderParts, part => part.Header.InnerText.Contains("Trace review", StringComparison.Ordinal));
            var instructions = main.FooterParts.SelectMany(part => part.Footer.Descendants<W.FieldCode>())
                .Select(field => field.Text)
                .Concat(main.FooterParts.SelectMany(part => part.Footer.Descendants<W.SimpleField>())
                    .Select(field => field.Instruction?.Value ?? string.Empty))
                .Aggregate(string.Concat);
            Assert.Contains("PAGE", instructions, StringComparison.Ordinal);
            Assert.Contains("NUMPAGES", instructions, StringComparison.Ordinal);
            Assert.Contains("Page 1 / 1", main.FooterParts.Single().Footer.InnerText, StringComparison.Ordinal);
            var spacingText = main.FooterParts.Single().Footer.Descendants<W.Text>()
                .Where(node => node.Text.StartsWith("Revision ", StringComparison.Ordinal) || node.Text == " / ")
                .ToList();
            Assert.Equal(2, spacingText.Count);
            Assert.All(
                spacingText,
                node => Assert.Equal(SpaceProcessingModeValues.Preserve, node.Space?.Value));
            Assert.Contains("ASPICE engineering traceability review", text, StringComparison.Ordinal);
            Assert.Contains($"PP-TRACE-{baseline.BaselineId}", text, StringComparison.Ordinal);
            Assert.Contains("Detailed review", text, StringComparison.Ordinal);
            Assert.Contains("First step", text, StringComparison.Ordinal);
            Assert.Contains("Quoted reviewer evidence.", text, StringComparison.Ordinal);
            Assert.Contains("var approved = true;", text, StringComparison.Ordinal);
            Assert.Contains("Reviewer narrative <keep> & approve.", text, StringComparison.Ordinal);
            Assert.Contains("Declaration sources", text, StringComparison.Ordinal);
            Assert.Contains("05-review.md:", text, StringComparison.Ordinal);
            Assert.DoesNotContain("```", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"id\":\"DOC-REVIEW\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Export_pdf_renders_the_shared_cover_formal_blocks_and_declaration_appendix()
    {
        using var temp = new TempDirectory();
        var (baseline, _) = await CreateBaselineAsync(temp.Root, "aspice-baseline");

        var result = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Pdf],
            new DateTimeOffset(2026, 12, 27, 14, 15, 0, TimeSpan.Zero));

        using var pdf = PdfPigDocument.Open(Path.Combine(result.DirectoryPath, "trace-review.pdf"));
        var pages = pdf.GetPages().ToList();
        var text = string.Join("\n", pages.Select(page => page.Text));
        Assert.True(pdf.NumberOfPages >= 10);
        Assert.True(pages[0].Width < pages[0].Height);
        Assert.NotEmpty(pages[0].GetImages());
        Assert.Contains("ASPICE engineering traceability review", text, StringComparison.Ordinal);
        Assert.Contains($"PP-TRACE-{baseline.BaselineId}", text, StringComparison.Ordinal);
        Assert.Contains("Detailed review", text, StringComparison.Ordinal);
        Assert.Contains("First step", text, StringComparison.Ordinal);
        Assert.Contains("Quoted reviewer evidence.", text, StringComparison.Ordinal);
        Assert.Contains("var approved = true;", text, StringComparison.Ordinal);
        var sourcePage = pages.First(page => page.Text.Contains("Detailed review", StringComparison.Ordinal));
        Assert.NotEmpty(sourcePage.GetImages());
        var narrative = sourcePage.Text;
        Assert.Contains("Reviewer narrative <keep> & approve.", narrative, StringComparison.Ordinal);
        Assert.Contains("Formal narrative", text, StringComparison.Ordinal);
        Assert.Contains("Declaration sources", text, StringComparison.Ordinal);
        Assert.Contains("05-review.md:", text, StringComparison.Ordinal);
        Assert.Contains(
            pages,
            page => page.Width > page.Height && page.Text.Contains("Traceability matrix", StringComparison.Ordinal));
        Assert.DoesNotContain("```", text, StringComparison.Ordinal);
        Assert.DoesNotContain("| Alpha |", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"id\":\"DOC-REVIEW\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Publication_model_limits_templates_to_presentation_and_preserves_exact_declaration_locations()
    {
        using var temp = new TempDirectory();
        var (baseline, revision) = await CreateBaselineAsync(temp.Root);
        var exportedAt = new DateTimeOffset(2026, 12, 27, 14, 15, 0, TimeSpan.Zero);
        var package = TraceReviewContent.Load(temp.Root, baseline, exportedAt);
        var originalHash = baseline.ContentHash;
        var template = new OrganizationTemplate
        {
            Id = "custom-publication",
            Name = "Custom publication",
            Publication = new TemplatePublication
            {
                CoverTitle = "Custom cover",
                LogoPath = "../outside.png",
                DocumentNumberPrefix = "ORG",
                Version = "9.4"
            }
        };

        var model = TracePublicationModel.Build(package, template);

        Assert.Equal("Custom cover", model.CoverTitle);
        Assert.Equal($"ORG-{baseline.BaselineId}", model.DocumentNumber);
        Assert.Equal("9.4", model.Version);
        Assert.Equal("2026-12-27", model.PublicationDate);
        Assert.Equal(baseline.SourceRevision, model.SourceRevision);
        Assert.Equal(package.ApprovalSummary, model.ApprovalSummary);
        Assert.Equal(originalHash, baseline.ContentHash);
        Assert.True(TraceBaselineHasher.Verify(baseline));
        Assert.NotNull(model.Logo);
        Assert.False(model.Logo!.HasContent);
        Assert.Contains(model.Metadata, item => item.Label == "Source revision" && item.Value == revision);
        Assert.Contains(model.Metadata, item => item.Label == "Approval" && item.Value == package.ApprovalSummary);

        var appendix = model.Sections.Single(section => section.Title == "Declaration sources");
        var rows = appendix.Elements.OfType<TracePublicationTable>().Single().Rows;
        var document = Assert.Single(baseline.Documents);
        Assert.Contains(rows, row => row[0] == document.Id &&
                                     row[1] == "Document" &&
                                     row[2] == $"05-review.md:{document.Source.Line}" &&
                                     row[3] == document.Revision);
    }

    [Fact]
    public void Markdown_publication_hides_managed_json_and_keeps_unavailable_images_as_references()
    {
        using var temp = new TempDirectory();
        var blocks = TraceMarkdownPublication.Parse(
            """
            # Narrative

            ```polypane
            {"id":"SECRET-ITEM","kind":"SystemRequirement"}
            ```

            ```polypane-doc
            {"id":"SECRET-DOC","title":"Hidden declaration"}
            ```

            ```text
            visible code
            ```

            ![External](https://example.com/figure.png)

            ![Escaping](../outside.png)
            """,
            "docs/review.md",
            temp.Root);

        var text = string.Join("\n", blocks.Select(block => block.Text)
            .Concat(blocks.SelectMany(block => block.Items)));
        Assert.DoesNotContain("SECRET-ITEM", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-DOC", text, StringComparison.Ordinal);
        Assert.Contains("visible code", text, StringComparison.Ordinal);
        var images = blocks.Where(block => block.Kind == TraceMarkdownBlockKind.Image)
            .Select(block => block.Image!)
            .ToList();
        Assert.Equal(2, images.Count);
        Assert.All(images, image => Assert.False(image.HasContent));
        Assert.Equal("https://example.com/figure.png", images[0].Reference);
        Assert.Equal("../outside.png", images[1].Reference);
    }

    private static async Task<(TraceBaseline Baseline, string Revision)> CreateBaselineAsync(
        string root,
        string? templateId = null)
    {
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(root, file.Key), file.Value);
        }

        Directory.CreateDirectory(Path.Combine(root, "assets"));
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(Path.Combine(root, "assets", "review.png"), png);
        await File.WriteAllBytesAsync(Path.Combine(root, "assets", "aspice-logo.png"), png);
        await File.WriteAllTextAsync(Path.Combine(root, "05-review.md"), """
            # Review note

            Reviewer narrative <keep> & approve.

            ## Detailed review

            | Alpha | Beta |
            | --- | --- |
            | First cell | Second cell |

            1. First step
            2. Second step

            - Evidence item
            - Follow-up item

            ```csharp
            var approved = true;
            ```

            > Quoted reviewer evidence.

            ![Review diagram](assets/review.png)

            ```polypane-doc
            {"id":"DOC-REVIEW","title":"Review note","version":"1.0","status":"approved","owner":"qa","approvedBy":"manager","links":["STKH-001"]}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        var graph = TraceGraphBuilder.Build(scan);
        var documents = await new SupDocumentScanner().ScanAsync(root);
        var document = Assert.Single(documents.Documents);
        var context = templateId is null
            ? null
            : TraceBaselineExecutionContext.Create(
                "2.26.0",
                templateId,
                Aspice31EvidenceCatalog.CatalogVersion,
                null,
                null);
        var freeze = await new TraceBaselineStore(root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero),
            documents.Documents,
            context);
        Assert.True(freeze.Frozen);
        Assert.NotEmpty(freeze.Baseline!.SourceDocuments);
        Assert.True(document.IsApproved);
        return (freeze.Baseline, scan.Revision);
    }
}
