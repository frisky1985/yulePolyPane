using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PolyPane.Core.Traceability;

internal static class TraceReviewPdf
{
    public static void Write(string path, TraceReviewPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var model = TracePublicationModel.Build(package);
        QuestPDF.Settings.License = LicenseType.Community;
        Document.Create(document =>
        {
            document.Page(page =>
            {
                ConfigurePage(page, model, false);
                page.Content().PaddingVertical(28).Column(column =>
                {
                    column.Spacing(10);
                    if (model.Logo is { HasContent: true })
                    {
                        column.Item().MaxHeight(80).Image(model.Logo.Content).FitArea();
                    }

                    column.Item().PaddingTop(18).Text(model.CoverTitle).FontSize(26).SemiBold().FontColor(Colors.Blue.Darken2);
                    column.Item().Text(model.ProjectName).FontSize(15).FontColor(Colors.Grey.Darken2);
                    AddTable(column, new TracePublicationTable(
                        ["Field", "Value"],
                        [
                            (IReadOnlyList<string>)["Document number", model.DocumentNumber],
                            (IReadOnlyList<string>)["Version", model.Version],
                            (IReadOnlyList<string>)["Publication date", model.PublicationDate],
                            (IReadOnlyList<string>)["Approval", model.ApprovalSummary],
                            (IReadOnlyList<string>)["Baseline", model.BaselineId],
                            (IReadOnlyList<string>)["Source revision", model.SourceRevision]
                        ],
                        [1, 4]));
                    column.Item().PaddingTop(12).BorderLeft(2).BorderColor(Colors.Blue.Darken2).PaddingLeft(10)
                        .Text("Generated from a frozen baseline. Markdown remains the only source of truth.")
                        .FontSize(9)
                        .FontColor(Colors.Grey.Darken1);
                });
            });

            foreach (var section in model.Sections)
            {
                document.Page(page =>
                {
                    ConfigurePage(page, model, section.Landscape);
                    page.Content().Column(column =>
                    {
                        column.Spacing(5);
                        column.Item().Text(section.Title).FontSize(18).SemiBold().FontColor(Colors.Blue.Darken2);
                        if (section.Note.Length > 0)
                        {
                            column.Item().PaddingBottom(5).Text(section.Note).FontSize(8).FontColor(Colors.Grey.Darken1);
                        }

                        foreach (var element in section.Elements)
                        {
                            AddElement(column, element);
                        }
                    });
                });
            }
        }).GeneratePdf(path);
    }

    private static void ConfigurePage(PageDescriptor page, TracePublicationDocument model, bool landscape)
    {
        page.Size(landscape ? PageSizes.A4.Landscape() : PageSizes.A4.Portrait());
        page.Margin(30);
        page.DefaultTextStyle(style => style
            .FontSize(8)
            .FontColor(Colors.Grey.Darken3)
            .DisableFontFeature(FontFeatures.StandardLigatures));
        page.Header()
            .BorderBottom(1)
            .BorderColor(Colors.Grey.Lighten2)
            .PaddingBottom(5)
            .Row(row =>
            {
                row.RelativeItem().Text($"{model.ProjectName} · Trace review").FontSize(10).SemiBold();
                row.ConstantItem(270).AlignRight().Text($"{model.DocumentNumber} · {model.BaselineId}").FontSize(7);
            });
        page.Footer().AlignRight().Text(text =>
        {
            text.Span($"Revision {model.SourceRevision} · Page ").FontSize(7);
            text.CurrentPageNumber().FontSize(7);
            text.Span(" / ").FontSize(7);
            text.TotalPages().FontSize(7);
        });
    }

    private static void AddElement(ColumnDescriptor column, TracePublicationElement element)
    {
        switch (element)
        {
            case TracePublicationHeading heading:
                column.Item().PaddingTop(10).Text(heading.Text).FontSize(heading.Level == 3 ? 13 : 11).SemiBold();
                break;
            case TracePublicationParagraph paragraph:
                column.Item().PaddingTop(4).Text(paragraph.Text).FontSize(9).LineHeight(1.3f);
                break;
            case TracePublicationTable table:
                AddTable(column, table);
                break;
            case TracePublicationMarkdown markdown:
                AddMarkdown(column, markdown.Blocks);
                break;
        }
    }

    private static void AddMarkdown(ColumnDescriptor column, IReadOnlyList<TraceMarkdownBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case TraceMarkdownBlockKind.Heading:
                    column.Item().PaddingTop(8).Text(block.Text)
                        .FontSize(Math.Max(11, 17 - block.Level))
                        .SemiBold()
                        .FontColor(Colors.Blue.Darken3);
                    break;
                case TraceMarkdownBlockKind.Paragraph:
                    column.Item().PaddingTop(4).Text(block.Text).FontSize(9).LineHeight(1.35f);
                    break;
                case TraceMarkdownBlockKind.List:
                    AddList(column, block);
                    break;
                case TraceMarkdownBlockKind.Table:
                    AddMarkdownTable(column, block);
                    break;
                case TraceMarkdownBlockKind.Code:
                    column.Item().PaddingTop(5).Background(Colors.Grey.Lighten4).Padding(8)
                        .Text(block.Text)
                        .FontFamily("Consolas")
                        .FontSize(8)
                        .LineHeight(1.25f);
                    break;
                case TraceMarkdownBlockKind.Quote:
                    column.Item().PaddingTop(5).BorderLeft(2).BorderColor(Colors.Blue.Darken2).PaddingLeft(9)
                        .Text(block.Text)
                        .FontSize(9)
                        .Italic()
                        .FontColor(Colors.Grey.Darken1);
                    break;
                case TraceMarkdownBlockKind.Image when block.Image is not null:
                    AddImage(column, block.Image);
                    break;
            }
        }
    }

    private static void AddList(ColumnDescriptor column, TraceMarkdownBlock block)
    {
        column.Item().PaddingTop(4).Column(list =>
        {
            list.Spacing(3);
            for (var index = 0; index < block.Items.Count; index++)
            {
                var marker = block.Ordered ? $"{index + 1}." : "•";
                var item = block.Items[index];
                list.Item().Row(row =>
                {
                    row.ConstantItem(22).AlignRight().PaddingRight(5).Text(marker).FontSize(9);
                    row.RelativeItem().Text(item).FontSize(9).LineHeight(1.25f);
                });
            }
        });
    }

    private static void AddImage(ColumnDescriptor column, TracePublicationImage image)
    {
        if (image.HasContent)
        {
            column.Item().PaddingTop(6).MaxHeight(260).Image(image.Content).FitArea();
        }
        else
        {
            column.Item().PaddingTop(6).Border(1).BorderColor(Colors.Grey.Lighten2).Padding(8)
                .Text($"{image.AltText} · {image.Reference}")
                .FontSize(8)
                .FontColor(Colors.Grey.Darken1);
        }

        column.Item().Text($"{image.AltText} · {image.Reference}").FontSize(7).FontColor(Colors.Grey.Darken1);
    }

    private static void AddMarkdownTable(ColumnDescriptor column, TraceMarkdownBlock block)
    {
        if (block.Rows.Count == 0)
        {
            return;
        }

        var columnCount = block.Rows.Max(row => row.Count);
        column.Item().PaddingTop(6).Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                for (var index = 0; index < columnCount; index++)
                {
                    columns.RelativeColumn();
                }
            });

            for (var rowIndex = 0; rowIndex < block.Rows.Count; rowIndex++)
            {
                var header = rowIndex == 0 && block.HasHeader;
                foreach (var value in block.Rows[rowIndex])
                {
                    var cell = table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(4);
                    if (header)
                    {
                        cell = cell.Background(Colors.Blue.Lighten4);
                    }

                    var text = cell.Text(value).FontSize(8);
                    if (header)
                    {
                        text.SemiBold();
                    }
                }
            }
        });
    }

    private static void AddTable(ColumnDescriptor column, TracePublicationTable publicationTable)
    {
        if (publicationTable.Title is not null)
        {
            column.Item().PaddingTop(10).Text(publicationTable.Title).FontSize(12).SemiBold();
        }

        if (publicationTable.Rows.Count == 0)
        {
            column.Item().Text("No entries.").FontColor(Colors.Grey.Darken1);
            return;
        }

        var fontSize = publicationTable.Matrix ? 6 : 7;
        column.Item().PaddingTop(6).Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                foreach (var weight in publicationTable.Weights)
                {
                    columns.RelativeColumn(weight);
                }
            });
            table.Header(header =>
            {
                foreach (var value in publicationTable.Headers)
                {
                    header.Cell().Background(Colors.Blue.Lighten4).Padding(publicationTable.Matrix ? 2 : 4)
                        .Text(value)
                        .FontSize(fontSize)
                        .SemiBold();
                }
            });
            foreach (var row in publicationTable.Rows)
            {
                foreach (var value in row)
                {
                    table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3)
                        .Padding(publicationTable.Matrix ? 2 : 4)
                        .Text(value)
                        .FontSize(fontSize);
                }
            }
        });
    }
}
