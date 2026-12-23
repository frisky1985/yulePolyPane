using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceExcelImportTests
{
    [Fact]
    public void Worksheets_become_markdown_sections_with_tables()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "requirements.xlsx"),
            ("Requirements",
            [
                ["ID", "Title", "Owner"],
                ["SYSR-101", "Service braking", "alice"],
                [],
                ["SYSR-102", "Antilock braking", "bob"]
            ]),
            ("Notes", [["Topic"], ["Braking"]]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Equal("requirements.xlsx", result.SourceFileName);
        Assert.Contains("## Requirements", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("| ID | Title | Owner |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("| SYSR-102 | Antilock braking | bob |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Notes", result.Markdown, StringComparison.Ordinal);
        Assert.Equal(["SYSR-101", "SYSR-102"], result.Items.Select(item => item.Id));
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.SkippedEmptyRow);
    }

    [Fact]
    public async Task Id_kind_owner_and_status_columns_become_declarations_that_round_trip()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "swe.xlsx"),
            ("SWE", [
                ["id", "kind", "title", "owner", "status"],
                ["SWER-001", "SoftwareRequirement", "Braking controller", "alice", "approved"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        var item = Assert.Single(result.Items);
        Assert.Equal("SWER-001", item.Id);
        Assert.Equal("Braking controller", item.Title);
        Assert.Equal(TraceNodeKind.SoftwareRequirement, item.Kind);
        Assert.Empty(result.Checklist);

        temp.WriteFile("imports/swe.md", result.Markdown);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var declaration = Assert.Single(scan.Declarations);
        Assert.Equal("SWER-001", declaration.Id);
        Assert.Equal("Braking controller", declaration.Title);
        Assert.Equal(["SWE.1"], declaration.Processes);
        Assert.Equal("alice", declaration.GetAttribute(TraceAttributeNames.Owner));
        Assert.Equal("approved", declaration.GetAttribute(TraceAttributeNames.Status));
    }

    [Fact]
    public void Checklist_reports_missing_duplicate_unknown_kind_and_status()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "review.xlsx"),
            ("Review", [
                ["id", "kind", "title", "status"],
                ["SYS-200", "SystemRequirement", "Valid row", "approved"],
                ["", "SystemRequirement", "No identifier", "approved"],
                ["sys-200", "SystemRequirement", "Duplicate row", "approved"],
                ["SYS-201", "SomethingElse", "Unknown kind", "weird"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Equal(["SYS-200", "SYS-201"], result.Items.Select(item => item.Id));
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.MissingIdentifier);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.DuplicateIdentifier);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownKind
                                                   && entry.Message.Contains("SomethingElse", StringComparison.Ordinal));
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownStatus
                                                   && entry.Message.Contains("weird", StringComparison.Ordinal));
    }

    [Fact]
    public void Merged_cells_skip_the_sheet()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.CreateMerged(
            Path.Combine(temp.Root, "merged.xlsx"),
            "A1:B1",
            ("Data", [
                ["id", "title"],
                ["SYSR-300", "Merged header"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Empty(result.Items);
        Assert.DoesNotContain("## Data", result.Markdown, StringComparison.Ordinal);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnsupportedTable);
    }

    [Fact]
    public void Sheet_names_and_header_aliases_drive_the_kind()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "inferred.xlsx"),
            ("SWE.1", [["identifier", "name"], ["SWER-401", "Inferred from sheet"]]));

        var result = TraceExcelImporter.ConvertFile(path);

        var item = Assert.Single(result.Items);
        Assert.Equal("SWER-401", item.Id);
        Assert.Equal("Inferred from sheet", item.Title);
        Assert.Equal(TraceNodeKind.SoftwareRequirement, item.Kind);
        Assert.Empty(result.Checklist);
    }

    [Fact]
    public void Kind_aliases_accept_friendly_values()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "features.xlsx"),
            ("Features", [["id", "type", "name"], ["SYS-402", "feature", "Friendly kind"]]));
        var options = new TraceExcelImportOptions
        {
            KindAliases = new Dictionary<string, TraceNodeKind>
            {
                ["feature"] = TraceNodeKind.SystemRequirement
            }
        };

        var result = TraceExcelImporter.ConvertFile(path, options);

        Assert.Equal(TraceNodeKind.SystemRequirement, Assert.Single(result.Items).Kind);
        Assert.DoesNotContain(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownKind);
    }

    [Fact]
    public void Date_formatted_cells_become_iso_dates()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.CreateWithDates(
            Path.Combine(temp.Root, "milestones.xlsx"),
            "Milestones",
            ("Braking freeze", 45292));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Contains("| Braking freeze | 2024-01-01 |", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_sheet_is_reported()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "empty.xlsx"),
            ("Empty", [[], []]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Empty(result.Items);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnsupportedTable
                                                   && entry.Message.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }
}
