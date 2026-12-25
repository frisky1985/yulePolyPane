using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PolyPane.Core.Traceability;

internal static class TraceReviewPdf
{
    public static void Write(string path, TraceReviewPackage package)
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
                        row.RelativeItem().Text($"{package.ProjectName} · Trace review").FontSize(11).SemiBold();
                        row.ConstantItem(300).AlignRight().Text(package.Baseline.BaselineId).FontSize(7);
                    });
                page.Content().Column(column =>
                {
                    column.Spacing(5);
                    column.Item().PaddingTop(6).Text("Derived review artifact · Markdown remains the only source of truth")
                        .FontSize(8)
                        .FontColor(Colors.Grey.Darken1);
                    AddTable(
                        column,
                        "Review metadata",
                        ["Field", "Value"],
                        TraceReviewContent.Metadata(package).Select(item => (IReadOnlyList<string>)[item.Label, item.Value]).ToList(),
                        [1, 5]);
                    AddTable(column, "Process assurance", ["Process", "Status", "Items", "Gaps", "Suspect", "Errors"], TraceReviewContent.ProcessRows(package), [2, 2, 1, 1, 1, 1]);
                    AddTable(column, "Coverage scope", TraceReviewEvidence.ScopeHeaders(), TraceReviewEvidence.ScopeRows(package), [2, 2, 1, 1, 1]);
                    AddTable(column, "Trace gaps", TraceReviewEvidence.GapHeaders(), TraceReviewEvidence.GapRows(package), [2, 3, 3, 2, 2, 2, 2, 5]);
                    AddTable(column, "Managed documents", ["ID", "Title", "Version", "Status", "Owner", "Approved by", "Links"], TraceReviewContent.DocumentRows(package), [2, 3, 1, 2, 2, 2, 3]);
                    AddTable(column, "Trace items", ["ID", "Kind", "Title", "Process", "Owner", "Status", "Verification", "Revision", "Outgoing links"], TraceReviewContent.ItemRows(package), [2, 3, 3, 2, 2, 2, 2, 2, 4]);
                    AddTable(column, "Trace links", ["From", "Relation", "To", "Status", "Provenance"], TraceReviewContent.LinkRows(package), [3, 2, 3, 2, 2]);
                    AddTable(column, "Link evidence", TraceReviewEvidence.EvidenceHeaders(), TraceReviewEvidence.EvidenceRows(package), [2, 2, 2, 2, 2, 3, 3, 3]);
                    AddTable(
                        column,
                        "Trace chains",
                        ["Requirement", "Design", "Code", "Verification tests", "Breaks"],
                        TraceReviewContent.ChainRows(package),
                        [3, 5, 4, 5, 5]);

                    column.Item().PageBreak();
                    column.Item().Text("Test coverage").FontSize(16).SemiBold().FontColor(Colors.Blue.Darken2);
                    column.Item().Text("Requirements counted by the result their verification tests recorded; the page lists facts only.")
                        .FontSize(8)
                        .FontColor(Colors.Grey.Darken1);
                    AddTable(
                        column,
                        TraceReviewContent.CoverageSummary(TraceReviewContent.Coverage(package)),
                        ["Field", "Value"],
                        TraceReviewContent.CoverageMetadata(package)
                            .Select(item => (IReadOnlyList<string>)[item.Label, item.Value])
                            .ToList(),
                        [1, 5]);
                    AddTable(
                        column,
                        "Requirements",
                        ["Requirement", "State", "Verification tests"],
                        TraceReviewContent.CoverageRows(package),
                        [3, 2, 6]);

                    column.Item().PageBreak();
                    column.Item().Text("Traceability matrix").FontSize(16).SemiBold().FontColor(Colors.Blue.Darken2);
                    column.Item().Text("Rows are items, columns are the eleven processes. A cell records self, coverage, source, gaps and suspect links; no score is computed.")
                        .FontSize(8)
                        .FontColor(Colors.Grey.Darken1);
                    AddMatrixTable(column, TraceReviewContent.MatrixHeaders(), TraceReviewContent.MatrixRows(package));

                    if (package.Reviews.Count > 0)
                    {
                        column.Item().PageBreak();
                        column.Item().Text("Reviews").FontSize(16).SemiBold().FontColor(Colors.Blue.Darken2);
                        column.Item().Text("Closed review sessions anchored to this baseline; conclusions are records, not signatures.")
                            .FontSize(8)
                            .FontColor(Colors.Grey.Darken1);
                        foreach (var review in package.Reviews)
                        {
                            AddTable(
                                column,
                                review.Title,
                                ["Field", "Value"],
                                TraceReviewContent.ReviewMetadata(review)
                                    .Select(item => (IReadOnlyList<string>)[item.Label, item.Value])
                                    .ToList(),
                                [1, 5]);
                            AddTable(
                                column,
                                "Comments",
                                ["Time", "Author", "Item", "Kind", "Text"],
                                TraceReviewContent.ReviewCommentRows(review),
                                [2, 2, 2, 2, 5]);
                        }
                    }

                    if (package.SourceDocuments.Count > 0)
                    {
                        column.Item().PageBreak();
                        column.Item().Text("Source documents").FontSize(16).SemiBold().FontColor(Colors.Blue.Darken2);
                        foreach (var source in package.SourceDocuments)
                        {
                            column.Item().PaddingTop(12).Text(source.Title).FontSize(12).SemiBold();
                            column.Item().Text($"{source.RelativePath} · items: {string.Join(", ", source.ItemIds)}")
                                .FontSize(7)
                                .FontColor(Colors.Grey.Darken1);
                            column.Item().Border(1)
                                .BorderColor(Colors.Grey.Lighten2)
                                .Background(Colors.Grey.Lighten4)
                                .Padding(8)
                                .Text(source.Markdown)
                                .FontSize(8)
                                .LineHeight(1.3f);
                        }
                    }
                });
                page.Footer().AlignRight().Text(text =>
                {
                    text.Span($"Revision {package.Baseline.SourceRevision} · Page ").FontSize(7);
                    text.CurrentPageNumber().FontSize(7);
                    text.Span(" / ").FontSize(7);
                    text.TotalPages().FontSize(7);
                });
            });
        }).GeneratePdf(path);
    }

    private static void AddMatrixTable(
        ColumnDescriptor column,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (rows.Count == 0)
        {
            column.Item().Text("No entries.").FontColor(Colors.Grey.Darken1);
            return;
        }

        var weights = new List<float> { 2, 2, 3 };
        for (var index = 0; index < TraceProcessValues.All.Count; index++)
        {
            weights.Add(1);
        }

        weights.Add(2);
        weights.Add(1);

        column.Item().PaddingTop(6).Table(table =>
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
                    header.Cell().Background(Colors.Blue.Lighten4).Padding(2).Text(value).FontSize(6).SemiBold();
                }
            });
            foreach (var row in rows)
            {
                foreach (var value in row)
                {
                    table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(2).Text(value).FontSize(6);
                }
            }
        });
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
