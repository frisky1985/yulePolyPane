namespace PolyPane.Core.Models;

public enum FileComparisonStatus
{
    Identical,
    TextDifferences,
    BinaryDifferences,
    TooLarge
}

public enum FileComparisonChange
{
    Unchanged,
    Added,
    Removed,
    Modified
}

public sealed record FileComparisonRow(
    int? LeftLine,
    string LeftText,
    int? RightLine,
    string RightText,
    FileComparisonChange Change);

public sealed record FileComparisonResult(
    string LeftPath,
    string RightPath,
    FileComparisonStatus Status,
    long LeftLength,
    long RightLength,
    IReadOnlyList<FileComparisonRow> Rows,
    string? Detail = null)
{
    public int AddedCount => Rows.Count(row => row.Change == FileComparisonChange.Added);
    public int RemovedCount => Rows.Count(row => row.Change == FileComparisonChange.Removed);
    public int ModifiedCount => Rows.Count(row => row.Change == FileComparisonChange.Modified);
}
