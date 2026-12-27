using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Writes declared fields back into the <c>polypane-doc</c> block with a matching id.
/// Only that block is re-serialized; the surrounding Markdown stays unchanged, and
/// no approval or review content is invented.
/// </summary>
public static partial class SupDocumentEditor
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static string SetFields(
        string markdown,
        string id,
        IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(values);
        if (!TraceIdentity.IsValid(id))
        {
            throw new ArgumentException("A document edit needs a document id.", nameof(id));
        }

        var newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = markdown
            .Split('\n')
            .Select(line => line.EndsWith('\r') ? line[..^1] : line)
            .ToList();
        var block = FindBlock(lines, id) ??
                    throw new InvalidOperationException($"No polypane-doc block with id '{id}' was found.");

        foreach (var (name, value) in values)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var text = value?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                block.Root.Remove(name);
            }
            else
            {
                block.Root[name] = text;
            }
        }

        var replacement = JsonSerializer.Serialize(block.Root, SerializerOptions)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');
        lines.RemoveRange(block.ContentStart, block.ContentCount);
        lines.InsertRange(block.ContentStart, replacement);
        return string.Join(newline, lines);
    }

    /// <summary>Appends a new document block; the caller owns the JSON payload.</summary>
    public static string AppendDocument(string markdown, string json)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(json);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("A document block needs JSON content.", nameof(json));
        }

        var newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var prefix = markdown.Length == 0
            ? string.Empty
            : markdown.EndsWith(newline, StringComparison.Ordinal) ? markdown : markdown + newline;
        var separator = prefix.Length == 0 || prefix.EndsWith($"{newline}{newline}", StringComparison.Ordinal)
            ? string.Empty
            : newline;
        return $"{prefix}{separator}```polypane-doc{newline}{json.Trim()}{newline}```{newline}";
    }

    private static DocumentBlock? FindBlock(List<string> lines, string id)
    {
        var target = TraceIdentity.Normalize(id);
        var index = 0;
        while (index < lines.Count)
        {
            var opening = FenceRegex().Match(lines[index]);
            if (!opening.Success)
            {
                index++;
                continue;
            }

            var fence = opening.Groups["fence"].Value;
            var info = opening.Groups["info"].Value.Trim();
            var closing = FindClosingFence(lines, index + 1, fence);
            if (!string.Equals(info, "polypane-doc", StringComparison.OrdinalIgnoreCase) ||
                closing >= lines.Count)
            {
                index = closing + 1;
                continue;
            }

            var content = string.Join('\n', lines[(index + 1)..closing]);
            try
            {
                var node = JsonNode.Parse(content, documentOptions: DocumentOptions);
                if (node is JsonObject root &&
                    root["id"] is JsonValue value &&
                    value.TryGetValue<string>(out var declared) &&
                    TraceIdentity.IsSameId(declared, target))
                {
                    return new DocumentBlock(root, index + 1, closing - index - 1);
                }
            }
            catch (JsonException)
            {
                // A broken block is reported by the scanner, not by this editor.
            }

            index = closing + 1;
        }

        return null;
    }

    private static int FindClosingFence(List<string> lines, int start, string openingFence)
    {
        var fenceChar = openingFence[0];
        for (var index = start; index < lines.Count; index++)
        {
            var candidate = lines[index].Trim();
            if (candidate.Length >= openingFence.Length &&
                candidate.All(character => character == fenceChar))
            {
                return index;
            }
        }

        return lines.Count;
    }

    private sealed record DocumentBlock(JsonObject Root, int ContentStart, int ContentCount);

    [GeneratedRegex("^ {0,3}(?<fence>`{3,}|~{3,})(?<info>[^`~]*)$")]
    private static partial Regex FenceRegex();
}
