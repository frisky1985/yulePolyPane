using DocumentFormat.OpenXml.Packaging;
using PolyPane.Core.Traceability;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Tests;

public sealed class TraceExcelTemplateExportTests
{
    private const string TemplateMarkdown = """
        # Demo project

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"防夹力限制","attributes":{"owner":"张伟","status":"approved","verification":"test","result":"pass"},"links":[{"type":"allocated_to","target":"SYS3-001"}]}
        ```

        ```polypane
        {"id":"SYS2-002","kind":"SystemRequirement","title":"反转响应时间","attributes":{"owner":"张伟","status":"approved"},"links":[{"type":"allocated_to","target":"SYS3-001"}]}
        ```

        ```polypane
        {"id":"SYS3-001","kind":"SystemArchitecture","title":"防夹架构","attributes":{"owner":"李娜","status":"approved"},"links":[]}
        ```
        """;

    [Fact]
    public async Task Export_fills_the_data_rows_and_keeps_the_template_layout()
    {
        using var temp = new TempDirectory();
        var template = ExcelWorkbookBuilder.CreateMerged(
            Path.Combine(temp.Root, "template.xlsx"),
            "A1:E1",
            ("系统需求清单", [
                ["系统需求清单 System Requirement List"],
                ["项目名称 Project", "XXX项目"],
                [],
                [
                    "系统需求标识 System Requirement ID", "标题 Title", "负责人 Owner",
                    "状态 Status", "下游元素 Downstream Element", "测试用例 Test Case",
                    "验证方法 Verification Method", "验证结果 Verification Result"
                ],
                ["SYS2-900", "模板示例", "张三", "工程", "SYS3-900", "", "", ""]
            ]),
            ("系统架构元素清单", [
                ["系统架构元素标识 System Architectural Element ID", "标题 Title", "负责人 Owner"],
                ["SYS3-900", "模板示例", "李四"]
            ]));
        var graph = await BuildGraphAsync(temp, TemplateMarkdown);
        var exported = Path.Combine(temp.Root, "exports", "trace-template.xlsx");

        var result = TraceExcelTemplateExporter.ExportFile(template, exported, graph);

        Assert.Equal(3, result.NodeCount);
        Assert.Equal(2, result.LinkCount);
        Assert.Equal(2, result.SheetCount);
        Assert.Empty(result.Notes);
        Assert.Equal(64, result.Hash.Length);

        // Written: identifier, title, owner, status and both relation columns.
        Assert.Equal("SYS2-001", ReadCell(exported, "系统需求清单", "A5"));
        Assert.Equal("防夹力限制", ReadCell(exported, "系统需求清单", "B5"));
        Assert.Equal("张伟", ReadCell(exported, "系统需求清单", "C5"));
        Assert.Equal("approved", ReadCell(exported, "系统需求清单", "D5"));
        Assert.Equal("SYS3-001", ReadCell(exported, "系统需求清单", "E5"));
        Assert.Equal("test", ReadCell(exported, "系统需求清单", "G5"));
        Assert.Equal("pass", ReadCell(exported, "系统需求清单", "H5"));
        Assert.Equal("SYS2-002", ReadCell(exported, "系统需求清单", "A6"));
        Assert.Equal("SYS3-001", ReadCell(exported, "系统架构元素清单", "A2"));

        // Kept: the merged title row and the cover row above the header.
        Assert.Equal("系统需求清单 System Requirement List", ReadCell(exported, "系统需求清单", "A1"));
        Assert.Equal("项目名称 Project", ReadCell(exported, "系统需求清单", "A2"));
        Assert.Equal("XXX项目", ReadCell(exported, "系统需求清单", "B2"));
        using (var document = SpreadsheetDocument.Open(exported, false))
        {
            var worksheet = FirstWorksheet(document);
            var merge = worksheet.GetFirstChild<S.MergeCells>()?.Elements<S.MergeCell>().SingleOrDefault();
            Assert.Equal("A1:E1", merge?.Reference?.Value);
        }

        // The template itself is untouched.
        Assert.Equal("SYS2-900", ReadCell(template, "系统需求清单", "A5"));
    }

    [Fact]
    public async Task Export_marks_the_copy_so_the_importer_can_warn()
    {
        using var temp = new TempDirectory();
        var template = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "template.xlsx"),
            ("系统需求清单", [
                ["系统需求标识 System Requirement ID", "标题 Title", "下游元素 Downstream Element"],
                ["SYS2-900", "模板示例", ""]
            ]));
        var graph = await BuildGraphAsync(temp, TemplateMarkdown);
        var exported = Path.Combine(temp.Root, "exports", "trace-template.xlsx");
        TraceExcelTemplateExporter.ExportFile(template, exported, graph);

        var reimport = TraceExcelImporter.ConvertFile(exported);

        Assert.Contains(reimport.Checklist, entry => entry.Code == TraceImportChecklistCode.ExportedCopy);
        Assert.Contains(reimport.Items, item => item.Id == "SYS2-001");
        Assert.Contains(reimport.Items, item => item.Id == "SYS2-002");
        Assert.Contains(reimport.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownLinkTarget);
    }

    [Fact]
    public async Task Export_round_trips_links_through_the_template_columns()
    {
        using var temp = new TempDirectory();
        var template = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "template.xlsx"),
            ("系统需求清单", [
                ["系统需求标识 System Requirement ID", "标题 Title", "下游元素 Downstream Element"],
                ["SYS2-900", "模板示例", ""]
            ]),
            ("系统架构元素清单", [
                ["系统架构元素标识 System Architectural Element ID", "标题 Title"],
                ["SYS3-900", "模板示例"]
            ]));
        var graph = await BuildGraphAsync(temp, TemplateMarkdown);
        var exported = Path.Combine(temp.Root, "exports", "trace-template.xlsx");
        TraceExcelTemplateExporter.ExportFile(template, exported, graph);

        var reimport = TraceExcelImporter.ConvertFile(exported);
        temp.WriteFile("round-trip.md", reimport.Markdown);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var rebuilt = TraceGraphBuilder.Build(scan);

        Assert.Equal(3, rebuilt.Nodes.Count);
        Assert.Equal(2, rebuilt.Relations.Count);
        Assert.All(rebuilt.Relations, relation => Assert.Equal(TraceRelationKind.AllocatedTo, relation.Kind));
        Assert.Contains(rebuilt.Relations, relation =>
            relation.From == "SYS2-001" && relation.To == "SYS3-001");
    }

    [Fact]
    public async Task Export_refuses_to_overwrite_the_template()
    {
        using var temp = new TempDirectory();
        var template = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "template.xlsx"),
            ("系统需求清单", [
                ["id", "title"],
                ["SYS2-900", "模板示例"]
            ]));
        var graph = await BuildGraphAsync(temp, TemplateMarkdown);

        var exception = Assert.Throws<ArgumentException>(() =>
            TraceExcelTemplateExporter.ExportFile(template, template, graph));
        Assert.Contains("read-only", exception.Message, StringComparison.Ordinal);
        Assert.Equal("SYS2-900", ReadCell(template, "系统需求清单", "A2"));
    }

    [Fact]
    public async Task Sheets_without_an_identifier_column_are_left_untouched()
    {
        using var temp = new TempDirectory();
        var template = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "template.xlsx"),
            ("系统需求清单", [
                ["Topic", "标题 Title"],
                ["SYS2-900", "模板示例"]
            ]));
        var graph = await BuildGraphAsync(temp, TemplateMarkdown);
        var exported = Path.Combine(temp.Root, "exports", "trace-template.xlsx");

        var result = TraceExcelTemplateExporter.ExportFile(template, exported, graph);

        Assert.Equal(0, result.NodeCount);
        Assert.Contains(result.Notes, note => note.Contains("no identifier column", StringComparison.Ordinal));
        Assert.Equal("模板示例", ReadCell(exported, "系统需求清单", "B2"));
    }

    private static async Task<TraceGraph> BuildGraphAsync(TempDirectory temp, string markdown)
    {
        var root = Path.Combine(temp.Root, "project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "trace.md"), markdown);
        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        return TraceGraphBuilder.Build(scan);
    }

    private static S.Worksheet FirstWorksheet(SpreadsheetDocument document)
    {
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidOperationException("no workbook part");
        var sheet = workbookPart.Workbook.Sheets!.Elements<S.Sheet>().First();
        return ((WorksheetPart)workbookPart.GetPartById(sheet.Id!.Value!)).Worksheet;
    }

    private static string ReadCell(string path, string sheetName, string reference)
    {
        using var document = SpreadsheetDocument.Open(path, false);
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidOperationException("no workbook part");
        var sheet = workbookPart.Workbook.Sheets!.Elements<S.Sheet>()
            .Single(candidate => candidate.Name == sheetName);
        var worksheet = ((WorksheetPart)workbookPart.GetPartById(sheet.Id!.Value!)).Worksheet;
        var cell = worksheet.Descendants<S.Cell>()
            .FirstOrDefault(candidate => candidate.CellReference == reference);
        if (cell is null)
        {
            return string.Empty;
        }

        var raw = cell.CellValue?.InnerText ?? string.Empty;
        if (cell.DataType?.Value == S.CellValues.SharedString)
        {
            return workbookPart.SharedStringTablePart!.SharedStringTable.ChildElements[int.Parse(raw)].InnerText;
        }

        return cell.DataType?.Value == S.CellValues.InlineString
            ? cell.InlineString?.InnerText ?? string.Empty
            : raw;
    }
}
