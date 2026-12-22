using System.Text;
using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public sealed class FileComparisonService : IFileComparisonService
{
    private const int MaxTextBytes = 2 * 1024 * 1024;
    private const int MaxTextLines = 4000;
    private const int BinaryProbeLength = 4096;

    public async Task<FileComparisonResult> CompareAsync(
        string leftPath,
        string rightPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightPath);
        var leftInfo = new FileInfo(leftPath);
        var rightInfo = new FileInfo(rightPath);
        if (!leftInfo.Exists)
        {
            throw new FileNotFoundException("The left file does not exist.", leftInfo.FullName);
        }

        if (!rightInfo.Exists)
        {
            throw new FileNotFoundException("The right file does not exist.", rightInfo.FullName);
        }

        if (await AreEqualAsync(leftInfo, rightInfo, cancellationToken).ConfigureAwait(false))
        {
            return new FileComparisonResult(
                leftInfo.FullName,
                rightInfo.FullName,
                FileComparisonStatus.Identical,
                leftInfo.Length,
                rightInfo.Length,
                []);
        }

        if (leftInfo.Length > MaxTextBytes || rightInfo.Length > MaxTextBytes)
        {
            return CreateTooLargeResult(leftInfo, rightInfo, "Text comparison is limited to 2 MB per file.");
        }

        var leftBytes = await File.ReadAllBytesAsync(leftInfo.FullName, cancellationToken).ConfigureAwait(false);
        var rightBytes = await File.ReadAllBytesAsync(rightInfo.FullName, cancellationToken).ConfigureAwait(false);
        if (IsBinary(leftBytes) || IsBinary(rightBytes))
        {
            return new FileComparisonResult(
                leftInfo.FullName,
                rightInfo.FullName,
                FileComparisonStatus.BinaryDifferences,
                leftInfo.Length,
                rightInfo.Length,
                [],
                "Binary files differ; text differences are not available.");
        }

        var leftLines = SplitLines(DecodeText(leftBytes));
        var rightLines = SplitLines(DecodeText(rightBytes));
        if (leftLines.Length > MaxTextLines || rightLines.Length > MaxTextLines)
        {
            return CreateTooLargeResult(leftInfo, rightInfo, "Text comparison is limited to 4000 lines per file.");
        }

        return new FileComparisonResult(
            leftInfo.FullName,
            rightInfo.FullName,
            FileComparisonStatus.TextDifferences,
            leftInfo.Length,
            rightInfo.Length,
            BuildRows(leftLines, rightLines));
    }

    private static FileComparisonResult CreateTooLargeResult(FileInfo left, FileInfo right, string detail) =>
        new(left.FullName, right.FullName, FileComparisonStatus.TooLarge, left.Length, right.Length, [], detail);

    private static async Task<bool> AreEqualAsync(
        FileInfo left,
        FileInfo right,
        CancellationToken cancellationToken)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        if (string.Equals(left.FullName, right.FullName, PathComparison))
        {
            return true;
        }

        await using var leftStream = new FileStream(
            left.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var rightStream = new FileStream(
            right.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var leftBuffer = new byte[81920];
        var rightBuffer = new byte[81920];
        while (true)
        {
            var leftRead = await leftStream.ReadAsync(leftBuffer, cancellationToken).ConfigureAwait(false);
            var rightRead = await rightStream.ReadAsync(rightBuffer, cancellationToken).ConfigureAwait(false);
            if (leftRead != rightRead || !leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, rightRead)))
            {
                return false;
            }

            if (leftRead == 0)
            {
                return true;
            }
        }
    }

    private static bool IsBinary(ReadOnlySpan<byte> bytes)
    {
        if (HasTextByteOrderMark(bytes))
        {
            return false;
        }

        return bytes[..Math.Min(bytes.Length, BinaryProbeLength)].Contains((byte)0);
    }

    private static bool HasTextByteOrderMark(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ||
        bytes.StartsWith(new byte[] { 0xFF, 0xFE }) ||
        bytes.StartsWith(new byte[] { 0xFE, 0xFF }) ||
        bytes.StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF });

    private static string DecodeText(byte[] bytes)
    {
        using var reader = new StreamReader(
            new MemoryStream(bytes, writable: false),
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private static IReadOnlyList<FileComparisonRow> BuildRows(string[] leftLines, string[] rightLines)
    {
        var lengths = new int[leftLines.Length + 1, rightLines.Length + 1];
        for (var leftIndex = leftLines.Length - 1; leftIndex >= 0; leftIndex--)
        {
            for (var rightIndex = rightLines.Length - 1; rightIndex >= 0; rightIndex--)
            {
                lengths[leftIndex, rightIndex] = string.Equals(leftLines[leftIndex], rightLines[rightIndex], StringComparison.Ordinal)
                    ? lengths[leftIndex + 1, rightIndex + 1] + 1
                    : Math.Max(lengths[leftIndex + 1, rightIndex], lengths[leftIndex, rightIndex + 1]);
            }
        }

        var rows = new List<FileComparisonRow>();
        var left = 0;
        var right = 0;
        while (left < leftLines.Length || right < rightLines.Length)
        {
            if (left < leftLines.Length && right < rightLines.Length &&
                string.Equals(leftLines[left], rightLines[right], StringComparison.Ordinal))
            {
                rows.Add(new FileComparisonRow(left + 1, leftLines[left], right + 1, rightLines[right], FileComparisonChange.Unchanged));
                left++;
                right++;
                continue;
            }

            var removed = new List<FileComparisonRow>();
            var added = new List<FileComparisonRow>();
            while ((left < leftLines.Length || right < rightLines.Length) &&
                   (left >= leftLines.Length || right >= rightLines.Length ||
                    !string.Equals(leftLines[left], rightLines[right], StringComparison.Ordinal)))
            {
                if (right < rightLines.Length &&
                    (left >= leftLines.Length || lengths[left, right + 1] >= lengths[left + 1, right]))
                {
                    added.Add(new FileComparisonRow(null, string.Empty, right + 1, rightLines[right], FileComparisonChange.Added));
                    right++;
                }
                else
                {
                    removed.Add(new FileComparisonRow(left + 1, leftLines[left], null, string.Empty, FileComparisonChange.Removed));
                    left++;
                }
            }

            AddChangedBlock(rows, removed, added);
        }

        return rows;
    }

    private static void AddChangedBlock(
        List<FileComparisonRow> rows,
        List<FileComparisonRow> removed,
        List<FileComparisonRow> added)
    {
        var paired = Math.Min(removed.Count, added.Count);
        for (var index = 0; index < paired; index++)
        {
            rows.Add(new FileComparisonRow(
                removed[index].LeftLine,
                removed[index].LeftText,
                added[index].RightLine,
                added[index].RightText,
                FileComparisonChange.Modified));
        }

        rows.AddRange(removed.Skip(paired));
        rows.AddRange(added.Skip(paired));
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
}
