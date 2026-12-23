using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PolyPane.Core.Traceability;

internal static class TraceImpactPdf
{
    public static void Write(
        string path,
        string projectName,
        TraceImpactOverlay overlay,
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
                        row.RelativeItem().Text($"{projectName} · Change impact").FontSize(11).SemiBold();
                        row.ConstantItem(320).AlignRight().Text(overlay.BaselineId).FontSize(7);
                    });
                page.Content().Column(column =>
                {
                    column.Spacing(5);
                    column.Item().PaddingTop(6)
                        .Text("Compared against a frozen baseline · the overlay records state only, nothing is scored")
                        .FontSize(8)
                        .FontColor(Colors.Grey.Darken1);
                    AddTable(
                        column,
                        "Impact metadata",
                        ["Field", "Value"],
                        TraceImpactContent.Metadata(projectName, overlay, exportedAt)
                            .Select(item => (IReadOnlyList<string>)[item.Label, item.Value])
                            .ToList(),
                        [3, 9]);
                    AddTable(
                        column,
                        "Changes since the baseline",
                        ["ID", "Kind", "Change", "Revision before", "Revision after"],
                        TraceImpactContent.ChangeRows(overlay),
                        [3, 4, 3, 5, 5]);
                    AddTable(
                        column,
                        "Affected downstream closure",
                        ["ID", "Kind", "Changed root", "Suspect path", "Path"],
                        TraceImpactContent.ImpactRows(overlay),
                        [3, 4, 3, 2, 10]);
                    AddTable(
                        column,
                        "Paths through suspect links",
                        ["Changed root", "Affected item", "Path", "Suspect links"],
                        TraceImpactContent.SuspectPathRows(overlay),
                        [3, 3, 9, 8]);
                });
                page.Footer().AlignRight().Text(text =>
                {
                    text.Span($"Revision {overlay.BaselineSourceRevision} · Page ").FontSize(7);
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
