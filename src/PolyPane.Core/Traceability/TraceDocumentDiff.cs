namespace PolyPane.Core.Traceability;

public enum TraceDocumentDiffKind
{
    Added,
    Removed
}

public sealed record TraceDocumentDiffLine(
    TraceDocumentDiffKind Kind,
    int? BaselineLine,
    int? CurrentLine,
    string Text);

public sealed record TraceDocumentDiffResult(
    string RelativePath,
    int Added,
    int Removed,
    IReadOnlyList<TraceDocumentDiffLine> Lines,
    bool Truncated)
{
    public bool HasChanges => Added > 0 || Removed > 0;

    public string Summary => HasChanges
        ? $"{Added} added · {Removed} removed"
        : "No line changes against the frozen baseline.";
}

/// <summary>
/// Line diff between the current Markdown and the copy captured by a baseline. It
/// reports exact line numbers so an author can open the file, and it never rewrites
/// the frozen history.
/// </summary>
public static class TraceDocumentDiff
{
    public const int MaxReportedLines = 200;

    /// <summary>Above this product the exact table would be too large; report the block instead.</summary>
    private const int ExactCellLimit = 4_000_000;

    public static TraceDocumentDiffResult? CompareToBaseline(
        TraceBaseline baseline,
        string relativePath,
        string? currentMarkdown)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var source = baseline.SourceDocuments.FirstOrDefault(document =>
            string.Equals(
                document.RelativePath.Replace('\\', '/'),
                relativePath.Replace('\\', '/'),
                StringComparison.OrdinalIgnoreCase));
        return source is null
            ? null
            : Compare(source.RelativePath, source.Markdown, currentMarkdown);
    }

    public static TraceDocumentDiffResult Compare(
        string relativePath,
        string? baselineMarkdown,
        string? currentMarkdown)
    {
        var oldLines = Lines(baselineMarkdown);
        var newLines = Lines(currentMarkdown);
        var changes = new List<TraceDocumentDiffLine>();
        var truncated = false;

        if ((long)oldLines.Count * newLines.Count > ExactCellLimit)
        {
            Add(changes, oldLines.Select((line, index) =>
                new TraceDocumentDiffLine(TraceDocumentDiffKind.Removed, index + 1, null, line)), ref truncated);
            Add(changes, newLines.Select((line, index) =>
                new TraceDocumentDiffLine(TraceDocumentDiffKind.Added, null, index + 1, line)), ref truncated);
            return new TraceDocumentDiffResult(
                relativePath,
                newLines.Count,
                oldLines.Count,
                changes,
                truncated);
        }

        var table = new int[oldLines.Count + 1, newLines.Count + 1];
        for (var i = 1; i <= oldLines.Count; i++)
        {
            for (var j = 1; j <= newLines.Count; j++)
            {
                table[i, j] = string.Equals(oldLines[i - 1], newLines[j - 1], StringComparison.Ordinal)
                    ? table[i - 1, j - 1] + 1
                    : Math.Max(table[i - 1, j], table[i, j - 1]);
            }
        }

        var reversed = new List<TraceDocumentDiffLine>();
        var added = 0;
        var removed = 0;
        var oldIndex = oldLines.Count;
        var newIndex = newLines.Count;
        for (; oldIndex > 0 || newIndex > 0;)
        {
            if (oldIndex > 0 && newIndex > 0 &&
                string.Equals(oldLines[oldIndex - 1], newLines[newIndex - 1], StringComparison.Ordinal))
            {
                oldIndex--;
                newIndex--;
            }
            else if (newIndex > 0 && (oldIndex == 0 || table[oldIndex, newIndex - 1] >= table[oldIndex - 1, newIndex]))
            {
                reversed.Add(new TraceDocumentDiffLine(
                    TraceDocumentDiffKind.Added, null, newIndex, newLines[newIndex - 1]));
                added++;
                newIndex--;
            }
            else
            {
                reversed.Add(new TraceDocumentDiffLine(
                    TraceDocumentDiffKind.Removed, oldIndex, null, oldLines[oldIndex - 1]));
                removed++;
                oldIndex--;
            }
        }

        reversed.Reverse();
        Add(changes, reversed, ref truncated);
        return new TraceDocumentDiffResult(relativePath, added, removed, changes, truncated);
    }

    private static void Add(
        List<TraceDocumentDiffLine> destination,
        IEnumerable<TraceDocumentDiffLine> lines,
        ref bool truncated)
    {
        foreach (var line in lines)
        {
            if (destination.Count >= MaxReportedLines)
            {
                truncated = true;
                return;
            }

            destination.Add(line);
        }
    }

    private static IReadOnlyList<string> Lines(string? markdown) =>
        string.IsNullOrEmpty(markdown)
            ? []
            : markdown
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');
}
