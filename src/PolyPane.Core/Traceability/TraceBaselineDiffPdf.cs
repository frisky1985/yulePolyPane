using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PolyPane.Core.Traceability;

internal static class TraceBaselineDiffPdf
{
    public static void Write(
        string path,
        string projectName,
        TraceBaselineDiff diff,
        DateTimeOffset exportedAt)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(30);
                page.DefaultTextStyle(style => style.FontSize(8));
                page.Header()
                    .BorderBottom(1)
                    .BorderColor(Colors.Grey.Lighten2)
                    .PaddingBottom(5)
                    .Row(row =>
                    {
                        row.RelativeItem().Text($"{projectName} · Baseline diff").FontSize(11).SemiBold();
                        row.ConstantItem(420).AlignRight()
                            .Text($"{diff.LeftId} → {diff.RightId}").FontSize(7);
                    });
                page.Content().Column(column =>
                {
                    column.Spacing(5);
                    column.Item().PaddingTop(6)
                        .Text("Two frozen baselines compared by stable identity · state only, nothing is scored")
                        .FontSize(8)
                        .FontColor(Colors.Grey.Darken1);
                    AddTable(
                        column,
                        "Diff metadata",
                        ["Field", "Value"],
                        TraceBaselineDiffContent.Metadata(projectName, diff, exportedAt)
                            .Select(item => (IReadOnlyList<string>)[item.Label, item.Value])
                            .ToList(),
                        [3, 9]);
                    AddTable(
                        column,
                        "Items",
                        ["ID", "Kind", "Change", "Revision in from", "Revision in to"],
                        TraceBaselineDiffContent.ItemRows(diff),
                        [3, 4, 3, 5, 5]);
                    AddTable(
                        column,
                        "Links",
                        ["From", "Type", "To", "Change"],
                        TraceBaselineDiffContent.LinkRows(diff),
                        [4, 4, 4, 3]);
                    AddTable(
                        column,
                        "Source documents",
                        ["Path", "Title", "Change", "SHA-256 in from", "SHA-256 in to"],
                        TraceBaselineDiffContent.DocumentRows(diff),
                        [4, 4, 3, 5, 5]);
                });
                page.Footer().AlignRight().Text(text =>
                {
                    text.Span($"{diff.LeftRevision} → {diff.RightRevision} · Page ").FontSize(7);
                    text.CurrentPageNumber().FontSize(7);
                    text.Span(" / ").FontSize(7);
                    text.TotalPages().FontSize(7);
                });
            });
        }).GeneratePdf(path);
    }

    private static void AddTable(
        ColumnDescriptor column,
        string title,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<float> weights)
    {
        column.Item().PaddingTop(12).Text(title).FontSize(12).SemiBold().FontColor(Colors.Blue.Darken2);
        if (rows.Count == 0)
        {
            column.Item().Text("No entries.").FontColor(Colors.Grey.Darken1);
            return;
        }

        column.Item().Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                foreach (var weight in weights)
                {
                    columns.RelativeColumn(weight);
                }
            });
            table.Header(header =>
            {
                foreach (var value in headers)
                {
                    header.Cell().Background(Colors.Blue.Lighten4).Padding(4).Text(value).FontSize(7).SemiBold();
                }
            });
            foreach (var row in rows)
            {
                foreach (var value in row)
                {
                    table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(4).Text(value).FontSize(7);
                }
            }
        });
    }
}
