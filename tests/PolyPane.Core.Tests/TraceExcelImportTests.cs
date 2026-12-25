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
        Assert.Equal("alice", item.Owner);
        Assert.Equal("approved", item.Status);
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
    public void Hardware_sheet_names_map_to_hardware_kinds()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "hardware.xlsx"),
            ("硬件需求清单", [
                ["需求标识 ID", "标题 Title"],
                ["HWR-001", "电源管理"]
            ]),
            ("硬件架构元素清单", [
                ["架构元素标识 ID", "标题 Title"],
                ["HWA-001", "电源模块"]
            ]),
            ("硬件详细设计清单", [
                ["设计标识 ID", "标题 Title"],
                ["HWD-001", "稳压电路"]
            ]),
            ("硬件验证清单", [
                ["验证标识 ID", "标题 Title"],
                ["HWQ-001", "电源验证"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Equal(4, result.Items.Count);
        Assert.Equal(
            TraceNodeKind.HardwareRequirement,
            Assert.Single(result.Items, item => item.Id == "HWR-001").Kind);
        Assert.Equal(
            TraceNodeKind.HardwareArchitecture,
            Assert.Single(result.Items, item => item.Id == "HWA-001").Kind);
        Assert.Equal(
            TraceNodeKind.HardwareDetailedDesign,
            Assert.Single(result.Items, item => item.Id == "HWD-001").Kind);
        Assert.Equal(
            TraceNodeKind.HardwareQualificationTest,
            Assert.Single(result.Items, item => item.Id == "HWQ-001").Kind);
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
    public void Merged_title_rows_are_flattened_and_the_real_header_is_detected()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.CreateMerged(
            Path.Combine(temp.Root, "merged.xlsx"),
            "A1:C1",
            ("Data", [
                ["Window anti-pinch traceability", "", ""],
                [],
                ["id", "title", "owner"],
                ["SYSR-300", "Merged header", "alice"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        var item = Assert.Single(result.Items);
        Assert.Equal("SYSR-300", item.Id);
        Assert.Contains("## Data", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("| id | title | owner |", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Window anti-pinch traceability", result.Markdown, StringComparison.Ordinal);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.FlattenedMergedCells);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.SkippedMetadataRow);
    }

    [Fact]
    public void Rows_above_the_header_become_metadata_notes()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "tracking.xlsx"),
            ("Tracking", [
                ["Project", "PolyPane"],
                ["Version", "1.0"],
                [],
                ["id", "title"],
                ["SYSR-500", "Anti pinch"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        var item = Assert.Single(result.Items);
        Assert.Equal("SYSR-500", item.Id);
        Assert.Contains("| id | title |", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| Project |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.SkippedMetadataRow
                                                   && entry.Message.Contains("above the header", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Downstream_and_test_columns_become_links()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "links.xlsx"),
            ("系统需求清单", [
                ["id", "title", "下游元素", "测试用例"],
                ["SYS2-001", "Anti pinch force", "SYS3-001", "SYS5-001"]
            ]),
            ("系统架构元素清单", [
                ["id", "title"],
                ["SYS3-001", "Anti pinch architecture"]
            ]),
            ("系统合格性验证清单", [
                ["id", "title"],
                ["SYS5-001", "Anti pinch qualification"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Equal(3, result.ItemCount);
        Assert.Equal(TraceNodeKind.SystemArchitecture, result.Items[1].Kind);
        Assert.Equal(TraceNodeKind.SystemQualificationTest, result.Items[2].Kind);
        Assert.Empty(result.Checklist);

        temp.WriteFile("imports/links.md", result.Markdown);
        var graph = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));
        Assert.Equal(2, graph.Relations.Count);
        Assert.Contains(graph.Relations, relation =>
            relation.From == "SYS2-001" &&
            relation.To == "SYS3-001" &&
            relation.Kind == TraceRelationKind.AllocatedTo);
        Assert.Contains(graph.Relations, relation =>
            relation.From == "SYS2-001" &&
            relation.To == "SYS5-001" &&
            relation.Kind == TraceRelationKind.VerifiedBy);
    }

    [Fact]
    public async Task Identifier_lists_accept_separators_brackets_and_titles()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "separators.xlsx"),
            ("系统需求清单", [
                ["id", "title", "下游元素"],
                ["SYS2-010", "Anti pinch", "[[SYS3-001]]; SYS3-002，SYS3-003、SYS3-004\nSYS3-005 防夹架构"]
            ]),
            ("系统架构元素清单", [
                ["id", "title"],
                ["SYS3-001", "A"],
                ["SYS3-002", "B"],
                ["SYS3-003", "C"],
                ["SYS3-004", "D"],
                ["SYS3-005", "E"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Empty(result.Checklist);
        temp.WriteFile("imports/separators.md", result.Markdown);
        var graph = TraceGraphBuilder.Build(await new MarkdownTraceScanner().ScanAsync(temp.Root));
        var relations = graph.Relations.Where(relation => relation.Kind == TraceRelationKind.AllocatedTo).ToList();
        Assert.Equal(5, relations.Count);
        Assert.Contains(relations, relation => relation.To == "SYS3-005");
    }

    [Fact]
    public void Unknown_link_targets_are_reported_and_skipped()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "unknown-link.xlsx"),
            ("系统需求清单", [
                ["id", "下游元素"],
                ["SYS2-020", "SYS3-999"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownLinkTarget
                                                   && entry.Message.Contains("SYS3-999", StringComparison.Ordinal));
        Assert.DoesNotContain("\"type\"", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Link_inference_can_be_disabled()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "nodes-only.xlsx"),
            ("系统需求清单", [
                ["id", "下游元素"],
                ["SYS2-030", "SYS3-001"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path, new TraceExcelImportOptions { InferLinks = false });

        Assert.Single(result.Items);
        Assert.DoesNotContain("\"type\"", result.Markdown, StringComparison.Ordinal);
        Assert.Empty(result.Checklist);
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

    [Fact]
    public async Task Status_words_from_real_templates_map_to_canonical_values()
    {
        using var temp = new TempDirectory();
        var path = ExcelWorkbookBuilder.Create(
            Path.Combine(temp.Root, "tracking.xlsx"),
            ("系统需求清单", [
                ["系统需求标识 System Requirement ID", "标题 Title", "负责人 Owner", "状态 Status",
                 "验证方法 Verification Method", "验证结果 Verification Result"],
                ["SYS2-001", "防夹力限制", "张伟", "接受", "测试", "通过"],
                ["SYS2-002", "反转响应时间", "李娜", "开发", "评审", "未执行"],
                ["SYS2-003", "异常处理", "王强", "待评审", "分析", "阻塞"],
                ["SYS2-004", "未知状态", "赵敏", "??", "??", "??"]
            ]));

        var result = TraceExcelImporter.ConvertFile(path);

        Assert.Equal("approved", Assert.Single(result.Items, item => item.Id == "SYS2-001").Status);
        Assert.Equal("draft", Assert.Single(result.Items, item => item.Id == "SYS2-002").Status);
        Assert.Equal("in_review", Assert.Single(result.Items, item => item.Id == "SYS2-003").Status);
        Assert.Equal("test", Assert.Single(result.Items, item => item.Id == "SYS2-001").Verification);
        Assert.Equal("inspection", Assert.Single(result.Items, item => item.Id == "SYS2-002").Verification);
        Assert.Equal("pass", Assert.Single(result.Items, item => item.Id == "SYS2-001").Result);
        Assert.Equal("not_run", Assert.Single(result.Items, item => item.Id == "SYS2-002").Result);
        Assert.Equal("blocked", Assert.Single(result.Items, item => item.Id == "SYS2-003").Result);
        Assert.Equal(string.Empty, Assert.Single(result.Items, item => item.Id == "SYS2-004").Status);
        Assert.Equal(string.Empty, Assert.Single(result.Items, item => item.Id == "SYS2-004").Verification);
        Assert.Equal(string.Empty, Assert.Single(result.Items, item => item.Id == "SYS2-004").Result);
        Assert.All(result.Items, item => Assert.False(string.IsNullOrWhiteSpace(item.Owner)));
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownStatus);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownVerification);
        Assert.Contains(result.Checklist, entry => entry.Code == TraceImportChecklistCode.UnknownResult);

        temp.WriteFile("imports/tracking.md", result.Markdown);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var approved = Assert.Single(scan.Declarations, item => item.Id == "SYS2-001");
        Assert.Equal("approved", approved.GetAttribute(TraceAttributeNames.Status));
        Assert.Equal("张伟", approved.GetAttribute(TraceAttributeNames.Owner));
        Assert.Equal("test", approved.GetAttribute(TraceAttributeNames.Verification));
        Assert.Equal("pass", approved.GetAttribute(TraceAttributeNames.Result));
    }
}
