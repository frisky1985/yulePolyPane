using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using WP = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Traceability;

internal static class TraceReviewOpenXml
{
    private static readonly string[] ItemHeaders = ["ID", "Kind", "Title", "Process", "Owner", "Status", "Verification", "Revision", "Outgoing links"];
    private static readonly string[] LinkHeaders = ["From", "Relation", "To", "Status", "Provenance"];
    private static readonly string[] DocumentHeaders = ["ID", "Kind", "Title", "Version", "Status", "Owner", "Approved by", "Links"];
    private static readonly string[] ProcessHeaders = ["Process", "Status", "Items", "Gaps", "Suspect", "Errors"];
    private static readonly string[] CoverageHeaders = ["Requirement", "State", "Verification tests"];
    private static readonly string[] ChainHeaders = ["Requirement", "Design", "Code", "Verification tests", "Breaks"];

    public static void WriteDocx(string path, TraceReviewPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var model = TracePublicationModel.Build(package);
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        mainPart.Document = new W.Document(new W.Body());
        var body = mainPart.Document.Body!;
        AddWordStyles(mainPart);
        AddWordNumbering(mainPart);
        var headerPart = AddWordHeader(mainPart, model);
        var footerPart = AddWordFooter(mainPart, model);

        if (model.Logo is not null)
        {
            AddWordImage(body, mainPart, model.Logo, 2011680, 822960);
        }

        AddParagraph(body, model.CoverTitle, "Title");
        AddParagraph(body, model.ProjectName, "Subtitle");
        AddParagraph(body, $"Document number: {model.DocumentNumber}", "BodyText", true);
        AddParagraph(body, $"Version: {model.Version}", "BodyText");
        AddParagraph(body, $"Publication date: {model.PublicationDate}", "BodyText");
        AddParagraph(body, $"Approval: {model.ApprovalSummary}", "BodyText", true);
        AddParagraph(body, $"Baseline: {model.BaselineId}", "BodyText");
        AddParagraph(body, $"Source revision: {model.SourceRevision}", "BodyText");
        AddParagraph(body, "Generated from a frozen baseline. Markdown remains the only source of truth.", "Quote");

        foreach (var section in model.Sections)
        {
            AddPageBreak(body);
            AddWordSection(body, mainPart, section);
        }

        body.Append(new W.SectionProperties(
            new W.HeaderReference { Type = W.HeaderFooterValues.Default, Id = mainPart.GetIdOfPart(headerPart) },
            new W.FooterReference { Type = W.HeaderFooterValues.Default, Id = mainPart.GetIdOfPart(footerPart) },
            new W.PageSize { Width = 16838, Height = 11906, Orient = W.PageOrientationValues.Landscape },
            new W.PageMargin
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
        AddSheet(workbookPart, sheets, "Process Evidence", TraceReviewContent.ProcessEvidenceHeaders(), TraceReviewContent.ProcessEvidenceRows(package));
        AddSheet(workbookPart, sheets, "Evidence Gaps", TraceReviewContent.ProcessEvidenceHeaders(), TraceReviewContent.ProcessEvidenceGapRows(package));
        AddSheet(workbookPart, sheets, "Observed Verification", TraceReviewContent.VerificationHeaders(), TraceReviewContent.VerificationRows(package));
        AddSheet(workbookPart, sheets, "Scope", TraceReviewEvidence.ScopeHeaders(), TraceReviewEvidence.ScopeRows(package));
        AddSheet(workbookPart, sheets, "Gaps", TraceReviewEvidence.GapHeaders(), TraceReviewEvidence.GapRows(package));
        AddSheet(workbookPart, sheets, "Evidence", TraceReviewEvidence.EvidenceHeaders(), TraceReviewEvidence.EvidenceRows(package));
        AddSheet(workbookPart, sheets, "Coverage", CoverageHeaders, TraceReviewContent.CoverageRows(package));
        AddSheet(workbookPart, sheets, "Documents", DocumentHeaders, TraceReviewContent.DocumentRows(package));
        AddSheet(workbookPart, sheets, "Confirmations", ReqGenExport.Headers, ReqGenExport.Cells(package.Confirmations));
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

    private static void AddWordSection(
        W.Body body,
        MainDocumentPart mainPart,
        TracePublicationSection section)
    {
        AddParagraph(body, section.Title, "Heading1");
        if (section.Note.Length > 0)
        {
            AddParagraph(body, section.Note, "Quote");
        }

        foreach (var element in section.Elements)
        {
            AddWordElement(body, mainPart, element);
        }
    }

    private static void AddWordElement(
        W.Body body,
        MainDocumentPart mainPart,
        TracePublicationElement element)
    {
        switch (element)
        {
            case TracePublicationHeading heading:
                AddParagraph(body, heading.Text, $"Heading{Math.Clamp(heading.Level - 1, 2, 6)}");
                break;
            case TracePublicationParagraph paragraph:
                AddParagraph(body, paragraph.Text);
                break;
            case TracePublicationTable table:
                AddPublicationTable(body, table);
                break;
            case TracePublicationMarkdown markdown:
                AddMarkdownBlocks(body, mainPart, markdown.Blocks);
                break;
        }
    }

    private static void AddMarkdownBlocks(
        W.Body body,
        MainDocumentPart mainPart,
        IReadOnlyList<TraceMarkdownBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case TraceMarkdownBlockKind.Heading:
                    AddParagraph(body, block.Text, $"Heading{Math.Clamp(block.Level + 2, 3, 6)}");
                    break;
                case TraceMarkdownBlockKind.Paragraph:
                    AddParagraph(body, block.Text);
                    break;
                case TraceMarkdownBlockKind.List:
                    foreach (var item in block.Items)
                    {
                        AddParagraph(body, item, "BodyText", false, block.Ordered ? 2 : 1);
                    }

                    break;
                case TraceMarkdownBlockKind.Table:
                    AddMarkdownTable(body, block);
                    break;
                case TraceMarkdownBlockKind.Code:
                    AddParagraph(body, block.Text, "Code");
                    break;
                case TraceMarkdownBlockKind.Quote:
                    AddParagraph(body, block.Text, "Quote");
                    break;
                case TraceMarkdownBlockKind.Image when block.Image is not null:
                    AddWordImage(body, mainPart, block.Image, 5486400, 2743200);
                    break;
            }
        }
    }

    private static void AddPublicationTable(W.Body body, TracePublicationTable table)
    {
        if (table.Title is not null)
        {
            AddParagraph(body, table.Title, "Heading2");
        }

        if (table.Rows.Count == 0)
        {
            AddParagraph(body, "No entries.", "Quote");
            return;
        }

        body.Append(CreateWordTable(table.Headers, table.Rows));
        AddParagraph(body, string.Empty, "TableText");
    }

    private static void AddMarkdownTable(W.Body body, TraceMarkdownBlock block)
    {
        if (block.Rows.Count == 0)
        {
            return;
        }

        var headers = block.HasHeader ? block.Rows[0] : null;
        var rows = block.HasHeader ? block.Rows.Skip(1).ToList() : block.Rows;
        body.Append(CreateWordTable(headers, rows));
        AddParagraph(body, string.Empty, "TableText");
    }

    private static W.Table CreateWordTable(
        IReadOnlyList<string>? headers,
        IEnumerable<IReadOnlyList<string>> rows)
    {
        var table = new W.Table(new W.TableProperties(
            new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Pct },
            new W.TableLayout { Type = W.TableLayoutValues.Autofit },
            new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.BottomBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.LeftBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.RightBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" },
                new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4, Color = "D7DEE5" })));
        if (headers is not null)
        {
            table.Append(CreateWordRow(headers, true));
        }

        foreach (var row in rows)
        {
            table.Append(CreateWordRow(row, false));
        }

        return table;
    }

    private static W.TableRow CreateWordRow(IReadOnlyList<string> values, bool header)
    {
        var row = new W.TableRow(new W.TableRowProperties(new W.CantSplit()));
        if (header)
        {
            row.TableRowProperties!.Append(new W.TableHeader());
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

            var cell = new W.TableCell(properties);
            AddParagraph(cell, value, "TableText", header);
            row.Append(cell);
        }

        return row;
    }

    private static void AddParagraph(
        OpenXmlCompositeElement parent,
        string text,
        string style = "BodyText",
        bool bold = false,
        int? numberingId = null)
    {
        var properties = new W.ParagraphProperties(new W.ParagraphStyleId { Val = style });
        if (numberingId is not null)
        {
            properties.Append(new W.NumberingProperties(
                new W.NumberingLevelReference { Val = 0 },
                new W.NumberingId { Val = numberingId.Value }));
        }

        var paragraph = new W.Paragraph(properties);
        var run = new W.Run();
        if (bold)
        {
            run.Append(new W.RunProperties(new W.Bold()));
        }

        var lines = CleanText(text).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                run.Append(new W.Break());
            }

            run.Append(new W.Text(lines[index]) { Space = SpaceProcessingModeValues.Preserve });
        }

        paragraph.Append(run);
        parent.Append(paragraph);
    }

    private static void AddPageBreak(W.Body body) =>
        body.Append(new W.Paragraph(new W.Run(new W.Break { Type = W.BreakValues.Page })));

    private static void AddWordImage(
        W.Body body,
        MainDocumentPart mainPart,
        TracePublicationImage image,
        long maxWidth,
        long maxHeight)
    {
        if (!image.HasContent)
        {
            AddParagraph(body, $"{image.AltText} · {image.Reference}", "Quote");
            return;
        }

        var imagePart = mainPart.AddImagePart(image.MediaType);
        using (var stream = new MemoryStream(image.Content, writable: false))
        {
            imagePart.FeedData(stream);
        }

        var pixelWidth = image.PixelWidth > 0 ? image.PixelWidth : 480;
        var pixelHeight = image.PixelHeight > 0 ? image.PixelHeight : 320;
        long width = pixelWidth * 9525L;
        long height = pixelHeight * 9525L;
        var scale = Math.Min(1D, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        width = Math.Max(1, (long)(width * scale));
        height = Math.Max(1, (long)(height * scale));
        var relationshipId = mainPart.GetIdOfPart(imagePart);
        var drawingId = (uint)(mainPart.ImageParts.Count() + 1);
        var name = CleanText(image.AltText);
        var drawing = new W.Drawing(
            new WP.Inline(
                new WP.Extent { Cx = width, Cy = height },
                new WP.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new WP.DocProperties { Id = drawingId, Name = name },
                new WP.NonVisualGraphicFrameDrawingProperties(
                    new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = 0, Name = name },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0, Y = 0 },
                                    new A.Extents { Cx = width, Cy = height }),
                                new A.PresetGeometry(new A.AdjustValueList())
                                {
                                    Preset = A.ShapeTypeValues.Rectangle
                                })))
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture"
                    }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U
            });
        body.Append(new W.Paragraph(new W.Run(drawing)));
        AddParagraph(body, $"{image.AltText} · {image.Reference}", "Quote");
    }

    private static HeaderPart AddWordHeader(MainDocumentPart mainPart, TracePublicationDocument model)
    {
        var part = mainPart.AddNewPart<HeaderPart>();
        part.Header = new W.Header();
        AddParagraph(part.Header, $"{model.ProjectName} · Trace review", "TableText", true);
        AddParagraph(part.Header, $"{model.DocumentNumber} · {model.BaselineId}", "TableText");
        part.Header.Save();
        return part;
    }

    private static FooterPart AddWordFooter(MainDocumentPart mainPart, TracePublicationDocument model)
    {
        var part = mainPart.AddNewPart<FooterPart>();
        var paragraph = new W.Paragraph(
            new W.ParagraphProperties(new W.ParagraphStyleId { Val = "TableText" }));
        paragraph.Append(new W.Run(new W.Text($"Revision {model.SourceRevision} · Page ")
        {
            Space = SpaceProcessingModeValues.Preserve
        }));
        paragraph.Append(new W.SimpleField(new W.Run(new W.Text("1"))) { Instruction = "PAGE" });
        paragraph.Append(new W.Run(new W.Text(" / ") { Space = SpaceProcessingModeValues.Preserve }));
        paragraph.Append(new W.SimpleField(new W.Run(new W.Text("1"))) { Instruction = "NUMPAGES" });
        part.Footer = new W.Footer(paragraph);
        part.Footer.Save();
        return part;
    }

    private static void AddWordStyles(MainDocumentPart mainPart)
    {
        var part = mainPart.AddNewPart<StyleDefinitionsPart>();
        part.Styles = new W.Styles();
        part.Styles.Append(new W.Style(
            new W.StyleName { Val = "Normal" },
            new W.StyleRunProperties(
                new W.RunFonts { Ascii = "Segoe UI", HighAnsi = "Segoe UI" },
                new W.FontSize { Val = "20" }))
        {
            Type = W.StyleValues.Paragraph,
            StyleId = "Normal",
            Default = true
        });
        part.Styles.Append(ParagraphStyle("Title", "Title", 40, true, "155EEF"));
        part.Styles.Append(ParagraphStyle("Subtitle", "Subtitle", 24, false, "5E6B78"));
        for (var level = 1; level <= 6; level++)
        {
            part.Styles.Append(ParagraphStyle(
                $"Heading{level}",
                $"heading {level}",
                Math.Max(20, 32 - level * 2),
                true,
                level == 1 ? "155EEF" : "17212B"));
        }

        part.Styles.Append(ParagraphStyle("BodyText", "Body Text", 20));
        part.Styles.Append(ParagraphStyle("TableText", "Table Text", 17));
        part.Styles.Append(ParagraphStyle("Code", "Code", 18, false, "17212B", "Consolas", true));
        part.Styles.Append(ParagraphStyle("Quote", "Quote", 18, false, "5E6B78", "Segoe UI", false, true));
        part.Styles.Save();
    }

    private static W.Style ParagraphStyle(
        string id,
        string name,
        int fontSize,
        bool bold = false,
        string? color = null,
        string font = "Segoe UI",
        bool shaded = false,
        bool indented = false)
    {
        var paragraph = new W.StyleParagraphProperties(
            new W.SpacingBetweenLines { After = "120", Line = "276", LineRule = W.LineSpacingRuleValues.Auto });
        if (shaded)
        {
            paragraph.Append(new W.Shading { Fill = "F4F7FA" });
        }

        if (indented)
        {
            paragraph.Append(new W.Indentation { Left = "360", Right = "180" });
        }

        var run = new W.StyleRunProperties(
            new W.RunFonts { Ascii = font, HighAnsi = font },
            new W.FontSize { Val = fontSize.ToString() });
        if (bold)
        {
            run.Append(new W.Bold());
        }

        if (indented)
        {
            run.Append(new W.Italic());
        }

        if (color is not null)
        {
            run.Append(new W.Color { Val = color });
        }

        return new W.Style(
            new W.StyleName { Val = name },
            new W.BasedOn { Val = "Normal" },
            new W.NextParagraphStyle { Val = "BodyText" },
            new W.PrimaryStyle(),
            paragraph,
            run)
        {
            Type = W.StyleValues.Paragraph,
            StyleId = id
        };
    }

    private static void AddWordNumbering(MainDocumentPart mainPart)
    {
        var part = mainPart.AddNewPart<NumberingDefinitionsPart>();
        part.Numbering = new W.Numbering(
            CreateAbstractNumbering(1, false),
            CreateAbstractNumbering(2, true),
            new W.NumberingInstance(new W.AbstractNumId { Val = 1 }) { NumberID = 1 },
            new W.NumberingInstance(new W.AbstractNumId { Val = 2 }) { NumberID = 2 });
        part.Numbering.Save();
    }

    private static W.AbstractNum CreateAbstractNumbering(int id, bool ordered)
    {
        var level = new W.Level(
            new W.StartNumberingValue { Val = 1 },
            new W.NumberingFormat { Val = ordered ? W.NumberFormatValues.Decimal : W.NumberFormatValues.Bullet },
            new W.LevelText { Val = ordered ? "%1." : "•" },
            new W.PreviousParagraphProperties(
                new W.Indentation { Left = "360", Hanging = "240" }))
        {
            LevelIndex = 0
        };
        return new W.AbstractNum(new W.MultiLevelType { Val = W.MultiLevelValues.SingleLevel }, level)
        {
            AbstractNumberId = id
        };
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
