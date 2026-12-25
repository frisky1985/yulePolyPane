using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Traceability;

internal static class TraceReviewOpenXml
{
    private static readonly string[] ItemHeaders = ["ID", "Kind", "Title", "Process", "Owner", "Status", "Verification", "Revision", "Outgoing links"];
    private static readonly string[] LinkHeaders = ["From", "Relation", "To", "Status", "Provenance"];
    private static readonly string[] DocumentHeaders = ["ID", "Title", "Version", "Status", "Owner", "Approved by", "Links"];
    private static readonly string[] ProcessHeaders = ["Process", "Status", "Items", "Gaps", "Suspect", "Errors"];
    private static readonly string[] CoverageHeaders = ["Requirement", "State", "Verification tests"];
    private static readonly string[] ChainHeaders = ["Requirement", "Design", "Code", "Verification tests", "Breaks"];

    public static void WriteDocx(string path, TraceReviewPackage package)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        mainPart.Document = new W.Document(new W.Body());
        var body = mainPart.Document.Body!;

        AddParagraph(body, $"{package.ProjectName} · Trace review", 36, true, "155EEF", 140);
        AddParagraph(body, "Generated from a frozen baseline. Markdown remains the only source of truth.", 19, false, "5E6B78", 180);
        foreach (var (label, value) in TraceReviewContent.Metadata(package))
        {
            AddParagraph(body, $"{label}: {value}", 20, label is "Baseline" or "Approval", null, 40);
        }

        AddTable(body, "Process assurance", ProcessHeaders, TraceReviewContent.ProcessRows(package));
        AddTable(body, "Coverage scope", TraceReviewEvidence.ScopeHeaders(), TraceReviewEvidence.ScopeRows(package));
        AddTable(body, "Trace gaps", TraceReviewEvidence.GapHeaders(), TraceReviewEvidence.GapRows(package));
        AddTable(body, "Managed documents", DocumentHeaders, TraceReviewContent.DocumentRows(package));
        AddTable(body, "Trace items", ItemHeaders, TraceReviewContent.ItemRows(package));
        AddTable(body, "Trace links", LinkHeaders, TraceReviewContent.LinkRows(package));
        AddTable(body, "Link evidence", TraceReviewEvidence.EvidenceHeaders(), TraceReviewEvidence.EvidenceRows(package));

        if (package.SourceDocuments.Count > 0)
        {
            body.Append(new W.Paragraph(new W.Run(new W.Break { Type = W.BreakValues.Page })));
            AddParagraph(body, "Source documents", 28, true, "155EEF", 160);
            foreach (var source in package.SourceDocuments)
            {
                AddParagraph(body, source.Title, 25, true, null, 100);
                AddParagraph(body, $"{source.RelativePath} · items: {string.Join(", ", source.ItemIds)}", 17, false, "5E6B78", 80);
                foreach (var line in source.Markdown.Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("#", StringComparison.Ordinal))
                    {
                        AddParagraph(body, trimmed.TrimStart('#').Trim(), 22, true, null, 70);
                    }
                    else if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                    {
                        AddParagraph(body, "• " + trimmed[2..], 19, false, null, 30);
                    }
                    else
                    {
                        AddParagraph(body, line, 19, false, null, 30);
                    }
                }
            }
        }

        body.Append(new W.SectionProperties(new W.PageMargin
        {
            Top = 720,
            Bottom = 720,
            Left = 720,
            Right = 720,
            Header = 360,
            Footer = 360
        }));
        mainPart.Document.Save();
    }

    public static void WriteXlsx(string path, TraceReviewPackage package)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = CreateStylesheet();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());

        var overview = new List<IReadOnlyList<string>>
        {
            (IReadOnlyList<string>)["PolyPane trace review", package.ProjectName]
        };
        overview.AddRange(TraceReviewContent.Metadata(package).Select(item => (IReadOnlyList<string>)[item.Label, item.Value]));
        AddSheet(workbookPart, sheets, "Overview", ["Field", "Value"], overview);

        AddSheet(workbookPart, sheets, "Processes", ProcessHeaders, TraceReviewContent.ProcessRows(package));
        AddSheet(workbookPart, sheets, "Scope", TraceReviewEvidence.ScopeHeaders(), TraceReviewEvidence.ScopeRows(package));
        AddSheet(workbookPart, sheets, "Gaps", TraceReviewEvidence.GapHeaders(), TraceReviewEvidence.GapRows(package));
        AddSheet(workbookPart, sheets, "Evidence", TraceReviewEvidence.EvidenceHeaders(), TraceReviewEvidence.EvidenceRows(package));
        AddSheet(workbookPart, sheets, "Coverage", CoverageHeaders, TraceReviewContent.CoverageRows(package));
        AddSheet(workbookPart, sheets, "Documents", DocumentHeaders, TraceReviewContent.DocumentRows(package));
        AddSheet(workbookPart, sheets, "Items", ItemHeaders, TraceReviewContent.ItemRows(package));
        AddSheet(workbookPart, sheets, "Links", LinkHeaders, TraceReviewContent.LinkRows(package));
        AddSheet(workbookPart, sheets, "Chains", ChainHeaders, TraceReviewContent.ChainRows(package));
        AddSheet(workbookPart, sheets, "Matrix", TraceReviewContent.MatrixHeaders(), TraceReviewContent.MatrixRows(package));

        var sources = new List<IReadOnlyList<string>>();
        foreach (var source in package.SourceDocuments)
        {
            var lines = source.Markdown.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                sources.Add([source.RelativePath, source.Title, (index + 1).ToString(), lines[index]]);
            }
        }

        AddSheet(workbookPart, sheets, "Source Markdown", ["File", "Document", "Line", "Text"], sources);
        workbookPart.Workbook.Save();
    }

    private static void AddParagraph(
        W.Body body,
        string text,
        int fontSize,
        bool bold,
        string? color,
        int spaceAfter)
    {
        var runProperties = new W.RunProperties(new W.FontSize { Val = fontSize.ToString() });
        if (bold)
        {
            runProperties.Append(new W.Bold());
        }

        if (color is not null)
        {
            runProperties.Append(new W.Color { Val = color });
        }

        body.Append(new W.Paragraph(
            new W.ParagraphProperties(new W.SpacingBetweenLines { After = spaceAfter.ToString() }),
            new W.Run(runProperties, new W.Text(CleanText(text)) { Space = SpaceProcessingModeValues.Preserve })));
    }

    private static void AddTable(
        W.Body body,
        string title,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        AddParagraph(body, title, 26, true, "155EEF", 80);
        if (rows.Count == 0)
        {
            AddParagraph(body, "No entries.", 19, false, "5E6B78", 120);
            return;
        }

        var table = new W.Table(new W.TableProperties(
            new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Pct },
            new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.BottomBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.LeftBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.RightBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" })));
        table.Append(CreateWordRow(headers, true));
        foreach (var row in rows)
        {
            table.Append(CreateWordRow(row, false));
        }

        body.Append(table);
        AddParagraph(body, string.Empty, 8, false, null, 80);
    }

    private static W.TableRow CreateWordRow(IReadOnlyList<string> values, bool header)
    {
        var row = new W.TableRow();
        if (header)
        {
            row.Append(new W.TableRowProperties(new W.TableHeader()));
        }

        foreach (var value in values)
        {
            var properties = new W.TableCellProperties(new W.TableCellMargin(
                new W.TopMargin { Width = "70", Type = W.TableWidthUnitValues.Dxa },
                new W.BottomMargin { Width = "70", Type = W.TableWidthUnitValues.Dxa },
                new W.LeftMargin { Width = "70", Type = W.TableWidthUnitValues.Dxa },
                new W.RightMargin { Width = "70", Type = W.TableWidthUnitValues.Dxa }));
            if (header)
            {
                properties.Append(new W.Shading { Fill = "EAF0F6" });
            }

            var runProperties = new W.RunProperties(new W.FontSize { Val = "17" });
            if (header)
            {
                runProperties.Append(new W.Bold());
            }

            row.Append(new W.TableCell(
                properties,
                new W.Paragraph(new W.Run(runProperties, new W.Text(CleanText(value)) { Space = SpaceProcessingModeValues.Preserve }))));
        }

        return row;
    }

    private static void AddSheet(
        WorkbookPart workbookPart,
        S.Sheets sheets,
        string name,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new S.SheetData();
        sheetData.Append(CreateSheetRow(headers, true));
        foreach (var row in rows)
        {
            sheetData.Append(CreateSheetRow(row, false));
        }

        var columns = new S.Columns();
        for (var index = 1; index <= headers.Count; index++)
        {
            columns.Append(new S.Column
            {
                Min = (uint)index,
                Max = (uint)index,
                Width = name == "Source Markdown" && index == 4 ? 100 : index == 2 ? 32 : 22,
                CustomWidth = true
            });
        }

        worksheetPart.Worksheet = new S.Worksheet(columns, sheetData);
        var sheet = new S.Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = (uint)(sheets.Count() + 1),
            Name = name
        };
        sheets.Append(sheet);
        worksheetPart.Worksheet.Save();
    }

    private static S.Row CreateSheetRow(IReadOnlyList<string> values, bool header)
    {
        var row = new S.Row();
        foreach (var value in values)
        {
            row.Append(new S.Cell(
                new S.InlineString(new S.Text(CleanText(value)) { Space = SpaceProcessingModeValues.Preserve }))
            {
                DataType = S.CellValues.InlineString,
                StyleIndex = header ? 1U : 0U
            });
        }

        return row;
    }

    private static S.Stylesheet CreateStylesheet() => new(
        new S.Fonts(
            new S.Font(new S.FontSize { Val = 10 }, new S.FontName { Val = "Segoe UI" }),
            new S.Font(new S.Bold(), new S.Color { Rgb = "FFFFFFFF" }, new S.FontSize { Val = 10 }, new S.FontName { Val = "Segoe UI" })),
        new S.Fills(
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }),
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 }),
            new S.Fill(new S.PatternFill(new S.ForegroundColor { Rgb = "FF155EEF" }) { PatternType = S.PatternValues.Solid })),
        new S.Borders(new S.Border()),
        new S.CellStyleFormats(new S.CellFormat()),
        new S.CellFormats(
            new S.CellFormat { FontId = 0, FillId = 0, BorderId = 0 },
            new S.CellFormat
            {
                FontId = 1,
                FillId = 2,
                BorderId = 0,
                ApplyFont = true,
                ApplyFill = true,
                Alignment = new S.Alignment { WrapText = true, Vertical = S.VerticalAlignmentValues.Center }
            }));

    private static string CleanText(string value)
    {
        var clean = new string(value.Where(character =>
            !char.IsControl(character) || character is '\r' or '\n' or '\t').ToArray());
        return clean.Length <= 32767 ? clean : clean[..32767];
    }
}
