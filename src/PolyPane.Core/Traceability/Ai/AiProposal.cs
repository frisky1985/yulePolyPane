using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

public sealed record AiContextDocument
{
    public required string Id { get; init; }
    public required string RelativePath { get; init; }
    public required string Markdown { get; init; }
    public string Status { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
}

public sealed record AiContextItem
{
    public required string Id { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Process { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public IReadOnlyList<string> Relations { get; init; } = [];
}

/// <summary>
/// Exactly the content that is handed to the model, so the UI can show it and the audit
/// log can record a hash instead of the text.
/// </summary>
public sealed record AiContextSnapshot
{
    public IReadOnlyList<string> Labels { get; init; } = [];
    public IReadOnlyList<AiContextDocument> Documents { get; init; } = [];
    public IReadOnlyList<AiContextItem> Items { get; init; } = [];
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    public string ComputeHash() => MarkdownTraceScanner.HashText(JsonSerializer.Serialize(this));
}

public sealed record AiChatRequest
{
    public required AiContextSnapshot Context { get; init; }
    public required string Question { get; init; }
    public IReadOnlyList<AiChatMessage> History { get; init; } = [];
}

public sealed record AiChatResult
{
    public required string Model { get; init; }
    public required string Markdown { get; init; }
    public required string ContentHash { get; init; }
}

public sealed record AiProposalRequest
{
    public required AiContextSnapshot Context { get; init; }
    public required string Instruction { get; init; }
    public required string DocumentId { get; init; }
    public required string RelativePath { get; init; }
    public required string Markdown { get; init; }
    public required string ProseHash { get; init; }
}

public sealed record AiProposalEdit
{
    public required string Find { get; init; }
    public required string Replace { get; init; }
}

public sealed record AiProposal
{
    public required string Summary { get; init; }
    public required string DocumentId { get; init; }
    public IReadOnlyList<AiProposalEdit> Edits { get; init; } = [];
}

public sealed record AiProposalResult
{
    public required string Model { get; init; }
    public required AiProposal Proposal { get; init; }
    public required string ContentHash { get; init; }
}

/// <summary>Model output must be exactly the documented JSON shape; nothing is repaired.</summary>
public static partial class AiProposalParser
{
    public static AiProposal Parse(string json, string expectedDocumentId)
    {
        ArgumentNullException.ThrowIfNull(json);
        var content = AiContent.UnwrapFence(json);
        if (content.Length == 0)
        {
            throw new InvalidOperationException("The AI proposal is empty.");
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("The AI proposal must be a JSON object.");
            }

            var documentId = ReadRequired(root, "documentId");
            if (!TraceIdentity.IsSameId(documentId, expectedDocumentId))
            {
                throw new InvalidOperationException(
                    $"The AI proposal targets '{documentId}' but this request is for '{expectedDocumentId}'.");
            }

            if (!root.TryGetProperty("edits", out var edits) || edits.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("The AI proposal must contain an edits array.");
            }

            var results = new List<AiProposalEdit>();
            foreach (var edit in edits.EnumerateArray())
            {
                if (edit.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("Every AI edit must be an object.");
                }

                results.Add(new AiProposalEdit
                {
                    Find = ReadRequired(edit, "find"),
                    Replace = ReadOptional(edit, "replace")
                });
            }

            if (results.Count == 0)
            {
                throw new InvalidOperationException("The AI proposal contains no edits.");
            }

            return new AiProposal
            {
                Summary = ReadOptional(root, "summary"),
                DocumentId = documentId,
                Edits = results
            };
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("The AI proposal returned invalid JSON.", exception);
        }
    }

    private static string ReadRequired(JsonElement element, string name)
    {
        var value = ReadOptional(element, name);
        if (value.Length == 0)
        {
            throw new InvalidOperationException($"Every AI edit needs a non-empty {name}.");
        }

        return value;
    }

    private static string ReadOptional(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;
}

/// <summary>
/// Fenced blocks are treated as immutable. Prose outside them is the only text an AI
/// proposal may replace, and every replacement is checked before anything is written.
/// </summary>
public static partial class AiProposalText
{
    public static string ExtractProse(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var builder = new StringBuilder();
        foreach (var segment in Segment(markdown))
        {
            if (segment.IsFence)
            {
                continue;
            }

            builder.Append(segment.Text).Append('\n');
        }

        return builder.ToString();
    }

    public static string HashProse(string markdown) => MarkdownTraceScanner.HashText(ExtractProse(markdown));

    public static string Apply(string markdown, AiProposal proposal, string expectedProseHash)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedProseHash);

        var normalized = Normalize(markdown);
        if (!string.Equals(HashProse(normalized), expectedProseHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The document changed on disk after the proposal was created; generate the proposal again.");
        }

        var segments = Segment(normalized);
        var fenced = new StringBuilder();
        foreach (var segment in segments.Where(segment => segment.IsFence))
        {
            fenced.Append(segment.Text).Append('\n');
        }

        for (var index = 0; index < proposal.Edits.Count; index++)
        {
            var edit = proposal.Edits[index];
            var label = $"edit #{index + 1}";
            if (edit.Find.Length == 0)
            {
                throw new InvalidOperationException($"{label} has an empty find text.");
            }

            if (FenceDelimiterRegex().IsMatch(edit.Replace))
            {
                throw new InvalidOperationException(
                    $"{label} would introduce a fenced block; declarations and code blocks stay unchanged.");
            }

            var matches = segments
                .Select((segment, position) => (segment, position))
                .Where(item => !item.segment.IsFence)
                .Select(item => (item.position, item.segment, count: CountOccurrences(item.segment.Text, edit.Find)))
                .Where(item => item.count > 0)
                .ToArray();

            var total = matches.Sum(item => item.count);
            if (total == 0)
            {
                throw fenced.ToString().Contains(edit.Find, StringComparison.Ordinal)
                    ? new InvalidOperationException(
                        $"{label} targets text inside a fenced block; only prose outside fences can change.")
                    : new InvalidOperationException($"{label} does not match any text in this document.");
            }

            if (total > 1)
            {
                throw new InvalidOperationException(
                    $"{label} matches more than once; make the find text unique before applying.");
            }

            var (position, segment, _) = matches[0];
            var replaced = segment.Text.Replace(edit.Find, edit.Replace, StringComparison.Ordinal);
            segments[position] = segment with { Text = replaced };
        }

        return string.Join('\n', segments.Select(segment => segment.Text));
    }

    private static string Normalize(string markdown) =>
        markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static int CountOccurrences(string text, string find)
    {
        var count = 0;
        var index = text.IndexOf(find, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(find, index + find.Length, StringComparison.Ordinal);
        }

        return count;
    }

    private static List<TextSegment> Segment(string markdown)
    {
        var lines = Normalize(markdown).Split('\n');
        var segments = new List<TextSegment>();
        var index = 0;
        while (index < lines.Length)
        {
            var isFence = FenceDelimiterRegex().IsMatch(lines[index]);
            var start = index;
            if (isFence)
            {
                index++;
                while (index < lines.Length && !FenceDelimiterRegex().IsMatch(lines[index]))
                {
                    index++;
                }

                if (index < lines.Length)
                {
                    index++;
                }
            }
            else
            {
                while (index < lines.Length && !FenceDelimiterRegex().IsMatch(lines[index]))
                {
                    index++;
                }
            }

            segments.Add(new TextSegment(isFence, string.Join('\n', lines[start..index])));
        }

        return segments;
    }

    private sealed record TextSegment(bool IsFence, string Text);

    [GeneratedRegex(@"^\s*```", RegexOptions.CultureInvariant)]
    private static partial Regex FenceDelimiterRegex();
}

/// <summary>Shared handling for model output that may arrive wrapped in a code fence.</summary>
public static class AiContent
{
    public static string UnwrapFence(string content)
    {
        var trimmed = content.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var lines = trimmed.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length < 3 ||
            !Regex.IsMatch(lines[0], @"^```[\w-]*\s*$", RegexOptions.CultureInvariant) ||
            !string.Equals(lines[^1].Trim(), "```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        return string.Join('\n', lines[1..^1]).Trim();
    }
}
