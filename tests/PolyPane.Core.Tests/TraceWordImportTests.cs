using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceWordImportTests
{
    [Fact]
    public void Headings_and_body_text_become_markdown_blocks()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Heading("System requirements", 1),
            WordDocxBuilder.Paragraph("The system shall apply service braking."),
            WordDocxBuilder.Heading("Braking", 2),
            WordDocxBuilder.Paragraph("Deceleration shall stay below 6 m/s^2 in normal mode."));

        var result = TraceWordImporter.ConvertFile(path);

        Assert.Equal("spec.docx", result.SourceFileName);
        Assert.Empty(result.Items);
        Assert.Empty(result.Checklist);
        Assert.Contains("# System requirements", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Braking", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("The system shall apply service braking.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Deceleration shall stay below 6 m/s^2 in normal mode.", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("```polypane", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Suggested_path_stays_inside_the_imports_folder()
    {
        Assert.Equal("imports/system-spec.md", TraceImportPaths.SuggestedPath("system spec.docx"));
        Assert.Equal("imports/a-b-c.md", TraceImportPaths.SuggestedPath("../a:b|c.docx"));
        Assert.Equal("imports/import.md", TraceImportPaths.SuggestedPath(" .docx"));
    }

    [Fact]
    public async Task Identifier_paragraphs_become_polypane_items_that_round_trip()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Heading("Requirements", 1),
            WordDocxBuilder.Paragraph("SYSR-001 Service braking"),
            WordDocxBuilder.Paragraph("The system shall apply service braking within 100 ms."),
            WordDocxBuilder.Paragraph("SYSR-002 Antilock braking"),
            WordDocxBuilder.Paragraph("The system shall prevent wheel lock under emergency braking."));

        var result = TraceWordImporter.ConvertFile(path);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal("SYSR-001", result.Items[0].Id);
        Assert.Equal("Service braking", result.Items[0].Title);
        Assert.Equal(TraceNodeKind.SystemRequirement, result.Items[0].Kind);
        Assert.Equal("SYSR-002", result.Items[1].Id);
        Assert.Empty(result.Checklist);

        temp.WriteFile("requirements/imported.md", result.Markdown);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        Assert.Equal(2, scan.Declarations.Count);
        var first = scan.Declarations.Single(item => item.Id == "SYSR-001");
        Assert.Equal("Service braking", first.Title);
        Assert.Equal(["SYS.2"], first.Processes);
        Assert.Equal("draft", first.GetAttribute(TraceAttributeNames.Status));
        Assert.Contains("within 100 ms", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_become_markdown_tables_with_escaped_pipes()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Table(
                ["ID", "Title"],
                ["SYSR-001", "Braking | ABS"],
                ["SYSR-002", "Steering"]));

        var result = TraceWordImporter.ConvertFile(path);

        Assert.Contains("| ID | Title |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("| --- | --- |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Braking \\| ABS", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("| SYSR-002 | Steering |", result.Markdown, StringComparison.Ordinal);
        Assert.Empty(result.Checklist);
    }

    [Fact]
    public void Checklist_reports_duplicates_lost_numbering_and_skipped_content()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Heading("Requirements", 1),
            WordDocxBuilder.Paragraph("SYSR-001 Service braking"),
            WordDocxBuilder.Paragraph("SYSR-001 Repeated identifier"),
            WordDocxBuilder.NumberedParagraph("Apply braking within 100 ms."),
            WordDocxBuilder.DrawingParagraph(),
            WordDocxBuilder.EmptyParagraph());

        var result = TraceWordImporter.ConvertFile(path);

        Assert.Equal("SYSR-001", Assert.Single(result.Items).Id);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.DuplicateIdentifier);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.LostNumbering);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.SkippedImage);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.SkippedEmptyParagraph);
        Assert.Contains("Repeated identifier", result.Markdown, StringComparison.Ordinal);
        Assert.Single(
            result.Markdown.Split("```polypane", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void Checklist_reports_tables_with_merged_cells_as_unsupported()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(Path.Combine(temp.Root, "spec.docx"), WordDocxBuilder.TableWithMergedCells());

        var result = TraceWordImporter.ConvertFile(path);

        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnsupportedTable);
        Assert.DoesNotContain("| Merged |", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writer_rejects_duplicate_ids_and_keeps_the_existing_source()
    {
        using var temp = new TempDirectory();
        var writer = new TraceTemplateWriter(temp.Root);
        var existing = await writer.CreateItemAsync(new TraceItemTemplateRequest
        {
            Id = "SYSR-001",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Existing requirement",
            Body = "Do not overwrite."
        });
        var before = await File.ReadAllTextAsync(existing.Path);
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Paragraph("SYSR-001 Service braking"));
        var result = TraceWordImporter.ConvertFile(path);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            writer.AppendImportAsync("imports/spec.md", result));

        Assert.Equal(before, await File.ReadAllTextAsync(existing.Path));
        Assert.False(File.Exists(Path.Combine(temp.Root, "imports", "spec.md")));
        Assert.False(File.Exists(Path.Combine(temp.Root, "imports", "spec.checklist.md")));
    }

    [Fact]
    public async Task Writer_appends_an_import_and_rejects_a_second_run()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Paragraph("SYSR-070 Service braking"));
        var result = TraceWordImporter.ConvertFile(path);
        var writer = new TraceTemplateWriter(temp.Root);

        var written = await writer.AppendImportAsync("imports/spec.md", result);

        Assert.False(written.Appended);
        Assert.Equal(1, written.ItemCount);
        Assert.EndsWith("imports/spec.checklist.md", written.ChecklistPath.Replace('\\', '/'), StringComparison.Ordinal);
        var checklist = await File.ReadAllTextAsync(written.ChecklistPath);
        Assert.Contains("No review notes", checklist, StringComparison.Ordinal);
        Assert.Contains("imports/spec.md", checklist, StringComparison.Ordinal);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        Assert.Equal("SYSR-070", Assert.Single(scan.Declarations).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            writer.AppendImportAsync("imports/spec.md", result));
    }

    [Fact]
    public async Task Writer_saves_review_notes_next_to_the_import()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Paragraph("SYSR-072 First"),
            WordDocxBuilder.Paragraph("SYSR-072 Duplicate"));
        var result = TraceWordImporter.ConvertFile(path);

        var written = await new TraceTemplateWriter(temp.Root)
            .AppendImportAsync("imports/spec.md", result);

        var checklist = await File.ReadAllTextAsync(written.ChecklistPath);
        Assert.Contains("Review notes: 1", checklist, StringComparison.Ordinal);
        Assert.Contains("DuplicateIdentifier", checklist, StringComparison.Ordinal);
        Assert.Contains("SYSR-072", checklist, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writer_rejects_paths_outside_the_project()
    {
        using var temp = new TempDirectory();
        var path = WordDocxBuilder.Create(
            Path.Combine(temp.Root, "spec.docx"),
            WordDocxBuilder.Paragraph("SYSR-071 Service braking"));
        var result = TraceWordImporter.ConvertFile(path);
        var writer = new TraceTemplateWriter(temp.Root);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            writer.AppendImportAsync("../outside.md", result));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            writer.AppendImportAsync("imports/spec.txt", result));

        Assert.False(File.Exists(Path.Combine(temp.Root, "..", "outside.md")));
    }
}
