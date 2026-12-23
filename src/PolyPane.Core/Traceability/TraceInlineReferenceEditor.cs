using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Inserts and removes <c>[[ID]]</c> body references. New references are written as
/// a <c>Related:</c> line right after the owning polypane block so the scanner keeps
/// attributing them to that node.
/// </summary>
public static class TraceInlineReferenceEditor
{
    public const string RelatedPrefix = "Related:";

    /// <summary>
    /// Adds <paramref name="targetId"/> to the document, attributed to the block that
    /// starts at <paramref name="ownerBlockLine"/> (1-based). Pass 0 for a document-level
    /// reference, which is appended at the end of the file.
    /// </summary>
    public static string Add(string markdown, int ownerBlockLine, string targetId)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var target = TraceIdentity.Normalize(targetId);
        if (!TraceIdentity.IsValid(target))
        {
            throw new ArgumentException("A reference needs a target id.", nameof(targetId));
        }

        var token = $"[[{target}]]";
        var newline = DetectNewline(markdown);
        var lines = SplitLines(markdown);
        var insertAt = FindInsertIndex(lines, ownerBlockLine);

        if (insertAt < lines.Count && IsRelatedLine(lines[insertAt]))
        {
            if (lines[insertAt].Contains(token, StringComparison.Ordinal))
            {
                return markdown;
            }

            lines[insertAt] = $"{lines[insertAt].TrimEnd()}, {token}";
            return Join(lines, newline);
        }

        var related = $"{RelatedPrefix} {token}";
        if (ownerBlockLine <= 0)
        {
            while (lines.Count > 0 && lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            lines.Add(string.Empty);
            lines.Add(related);
            lines.Add(string.Empty);
            return Join(lines, newline);
        }

        lines.InsertRange(insertAt, [related, string.Empty]);
        return Join(lines, newline);
    }

    /// <summary>
    /// Removes the reference from its source line. A <c>Related:</c> line that is left
    /// with no references disappears entirely, together with its trailing blank line.
    /// </summary>
    public static string Remove(string markdown, TraceInlineReference reference)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(reference);
        var index = reference.Source.Line - 1;
        var newline = DetectNewline(markdown);
        var lines = SplitLines(markdown);
        if (index < 0 || index >= lines.Count)
        {
            return markdown;
        }

        var raw = reference.RawText.Length > 0 ? reference.RawText : $"[[{reference.TargetId}]]";
        var at = lines[index].IndexOf(raw, StringComparison.Ordinal);
        if (at < 0)
        {
            return markdown;
        }

        var updated = lines[index].Remove(at, raw.Length);
        updated = IsRelatedLine(updated) ? NormalizeRelatedLine(updated) : CollapseSpaces(updated);
        if (updated.Trim().Length == 0 || IsBareRelatedLine(updated))
        {
            lines.RemoveAt(index);
            if (index < lines.Count && lines[index].Trim().Length == 0)
            {
                lines.RemoveAt(index);
            }

            return Join(lines, newline);
        }

        lines[index] = updated;
        return Join(lines, newline);
    }

    private static int FindInsertIndex(List<string> lines, int ownerBlockLine)
    {
        if (ownerBlockLine <= 0 || ownerBlockLine > lines.Count)
        {
            return lines.Count;
        }

        var closing = FindClosingFence(lines, ownerBlockLine);
        var index = closing >= 0 ? closing + 1 : ownerBlockLine;
        while (index < lines.Count && lines[index].Trim().Length == 0)
        {
            index++;
        }

        return index;
    }

    private static int FindClosingFence(List<string> lines, int openingLine)
    {
        var opening = lines[openingLine - 1].Trim();
        if (opening.Length < 3 || opening[0] != '`' && opening[0] != '~')
        {
            return -1;
        }

        var fence = opening[0];
        var length = opening.TakeWhile(character => character == fence).Count();
        for (var index = openingLine; index < lines.Count; index++)
        {
            var candidate = lines[index].Trim();
            if (candidate.Length >= length && candidate.All(character => character == fence))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsRelatedLine(string line) =>
        line.TrimStart().StartsWith(RelatedPrefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsBareRelatedLine(string line) =>
        string.Equals(line.Trim(), RelatedPrefix, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelatedLine(string line)
    {
        var trimmed = line.TrimStart();
        var prefix = trimmed[..RelatedPrefix.Length];
        var rest = trimmed[RelatedPrefix.Length..].Trim().Trim(',');
        var tokens = rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Length == 0
            ? prefix
            : $"{prefix} {string.Join(", ", tokens)}";
    }

    private static string CollapseSpaces(string line)
    {
        var builder = new StringBuilder(line.Length);
        for (var index = 0; index < line.Length; index++)
        {
            if (line[index] == ' ' && index > 0 && line[index - 1] == ' ')
            {
                continue;
            }

            builder.Append(line[index]);
        }

        return builder.ToString().TrimEnd();
    }

    private static string DetectNewline(string markdown) =>
        markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static List<string> SplitLines(string markdown) =>
        [.. markdown.Split('\n').Select(line => line.EndsWith('\r') ? line[..^1] : line)];

    private static string Join(List<string> lines, string newline) => string.Join(newline, lines);
}
