using Avalonia.Media;
using PolyPane.App.Models;
using PolyPane.Core.Models;

namespace PolyPane.App.ViewModels;

public sealed class ComparisonDialogViewModel
{
    private readonly FileComparisonResult _result;

    public ComparisonDialogViewModel(FileComparisonResult result)
    {
        _result = result;
        Rows = [.. result.Rows.Select(row => new ComparisonRowViewModel(row))];
        Summary = result.Status switch
        {
            FileComparisonStatus.Identical => "Files are identical.",
            FileComparisonStatus.TextDifferences when result.ModifiedCount + result.AddedCount + result.RemovedCount == 0 =>
                "Files differ only in encoding or line endings.",
            FileComparisonStatus.TextDifferences =>
                $"{result.ModifiedCount} modified · {result.AddedCount} added · {result.RemovedCount} removed",
            FileComparisonStatus.BinaryDifferences => "Binary files differ.",
            _ => "Files differ; detailed text comparison is unavailable."
        };
    }

    public string LeftPath => _result.LeftPath;
    public string RightPath => _result.RightPath;
    public string Summary { get; }
    public string EmptyMessage => _result.Detail ?? Summary;
    public string SizeSummary => $"Left: {DisplayText.Bytes(_result.LeftLength)} · Right: {DisplayText.Bytes(_result.RightLength)}";
    public IReadOnlyList<ComparisonRowViewModel> Rows { get; }
    public bool HasRows => Rows.Count > 0;
}

public sealed class ComparisonRowViewModel
{
    private static readonly IBrush AddedBackground = new SolidColorBrush(Color.Parse("#334CAF50"));
    private static readonly IBrush RemovedBackground = new SolidColorBrush(Color.Parse("#33E06666"));
    private static readonly IBrush ModifiedBackground = new SolidColorBrush(Color.Parse("#33D9A441"));

    public ComparisonRowViewModel(FileComparisonRow row)
    {
        LeftLine = row.LeftLine?.ToString() ?? string.Empty;
        LeftText = row.LeftText;
        RightLine = row.RightLine?.ToString() ?? string.Empty;
        RightText = row.RightText;
        Background = row.Change switch
        {
            FileComparisonChange.Added => AddedBackground,
            FileComparisonChange.Removed => RemovedBackground,
            FileComparisonChange.Modified => ModifiedBackground,
            _ => Brushes.Transparent
        };
    }

    public string LeftLine { get; }
    public string LeftText { get; }
    public string RightLine { get; }
    public string RightText { get; }
    public IBrush Background { get; }
}
