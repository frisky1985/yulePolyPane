using PolyPane.Core.Models;
using PolyPane.Core.Services;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FileComparisonServiceTests
{
    private readonly FileComparisonService _service = new();

    [Fact]
    public async Task CompareAsync_ReturnsIdenticalForEqualTextFiles()
    {
        using var temp = new TempDirectory();
        var left = temp.WriteFile("left.txt", "alpha\nbeta\n");
        var right = temp.WriteFile("right.txt", "alpha\nbeta\n");

        var result = await _service.CompareAsync(left, right);

        Assert.Equal(FileComparisonStatus.Identical, result.Status);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public async Task CompareAsync_PairsChangedLinesAsModifications()
    {
        using var temp = new TempDirectory();
        var left = temp.WriteFile("left.txt", "alpha\nbeta\ngamma\n");
        var right = temp.WriteFile("right.txt", "alpha\nBETA\ngamma\ndelta\n");

        var result = await _service.CompareAsync(left, right);

        Assert.Equal(FileComparisonStatus.TextDifferences, result.Status);
        Assert.Equal(1, result.ModifiedCount);
        Assert.Equal(1, result.AddedCount);
        Assert.Equal(0, result.RemovedCount);
        var modified = Assert.Single(result.Rows, row => row.Change == FileComparisonChange.Modified);
        Assert.Equal(2, modified.LeftLine);
        Assert.Equal("beta", modified.LeftText);
        Assert.Equal(2, modified.RightLine);
        Assert.Equal("BETA", modified.RightText);
        var added = Assert.Single(result.Rows, row => row.Change == FileComparisonChange.Added);
        Assert.Null(added.LeftLine);
        Assert.Equal(4, added.RightLine);
        Assert.Equal("delta", added.RightText);
    }

    [Fact]
    public async Task CompareAsync_ReportsRemovedLinesWithOriginalLineNumbers()
    {
        using var temp = new TempDirectory();
        var left = temp.WriteFile("left.txt", "one\ntwo\nthree");
        var right = temp.WriteFile("right.txt", "one\nthree");

        var result = await _service.CompareAsync(left, right);

        var removed = Assert.Single(result.Rows, row => row.Change == FileComparisonChange.Removed);
        Assert.Equal(2, removed.LeftLine);
        Assert.Equal("two", removed.LeftText);
        Assert.Null(removed.RightLine);
        Assert.Equal(1, result.RemovedCount);
    }

    [Fact]
    public async Task CompareAsync_ReportsBinaryDifferencesWithoutTextRows()
    {
        using var temp = new TempDirectory();
        var left = Path.Combine(temp.Root, "left.bin");
        var right = Path.Combine(temp.Root, "right.bin");
        await File.WriteAllBytesAsync(left, [0, 1, 2]);
        await File.WriteAllBytesAsync(right, [0, 1, 3]);

        var result = await _service.CompareAsync(left, right);

        Assert.Equal(FileComparisonStatus.BinaryDifferences, result.Status);
        Assert.Empty(result.Rows);
        Assert.Equal(3, result.LeftLength);
        Assert.Equal(3, result.RightLength);
    }

    [Fact]
    public async Task CompareAsync_RejectsTextAboveTheLineLimit()
    {
        using var temp = new TempDirectory();
        var leftLines = Enumerable.Range(1, 4001).Select(value => value.ToString());
        var rightLines = leftLines.Append("extra");
        var left = temp.WriteFile("left.txt", string.Join('\n', leftLines));
        var right = temp.WriteFile("right.txt", string.Join('\n', rightLines));

        var result = await _service.CompareAsync(left, right);

        Assert.Equal(FileComparisonStatus.TooLarge, result.Status);
        Assert.Contains("4000", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompareAsync_ThrowsForAMissingFile()
    {
        using var temp = new TempDirectory();
        var left = temp.WriteFile("left.txt", "content");
        var right = Path.Combine(temp.Root, "missing.txt");

        await Assert.ThrowsAsync<FileNotFoundException>(() => _service.CompareAsync(left, right));
    }
}
