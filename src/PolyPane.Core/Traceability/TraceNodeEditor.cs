using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Writes declared scalar fields back into the <c>polypane</c> block with a
/// matching id, so the module view can rename an object without touching the
/// prose, the links or the attributes around it.
/// </summary>
public static class TraceNodeEditor
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>
    /// Sets the declared title. A blank title is rejected and an unchanged title
    /// returns the input untouched, so a no-op never rewrites the file.
    /// </summary>
    public static string SetTitle(string markdown, string id, string? title)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        if (!TraceIdentity.IsValid(id))
        {
            throw new ArgumentException("A title edit needs a node id.", nameof(id));
        }

        var text = title?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new InvalidOperationException("An item title cannot be empty.");
        }

        var newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = markdown
            .Split('\n')
            .Select(line => line.EndsWith('\r') ? line[..^1] : line)
            .ToList();
        var block = FindBlock(lines, id) ??
                    throw new InvalidOperationException($"No polypane block with id '{id}' was found.");

        if (block.Root["title"] is JsonValue value &&
            value.TryGetValue<string>(out var current) &&
            string.Equals(current, text, StringComparison.Ordinal))
        {
            return markdown;
        }

        block.Root["title"] = text;
        var json = block.Root.ToJsonString(new JsonSerializerOptions(SerializerOptions)
        {
            WriteIndented = block.Content.Contains('\n')
        });
        lines.RemoveRange(block.Opening + 1, block.Closing - block.Opening - 1);
        lines.InsertRange(block.Opening + 1, json.Split('\n'));
        return string.Join(newline, lines);
    }

    /// <summary>
    /// Removes the whole <c>polypane</c> block with a matching id, plus one adjacent
    /// blank line so the surrounding prose keeps its spacing. Prose, links and the
    /// other blocks of the file are left untouched.
    /// </summary>
    public static string Remove(string markdown, string id)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        if (!TraceIdentity.IsValid(id))
        {
            throw new ArgumentException("A delete needs a node id.", nameof(id));
        }

        var newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = markdown
            .Split('\n')
            .Select(line => line.EndsWith('\r') ? line[..^1] : line)
            .ToList();
        var block = FindBlock(lines, id) ??
                    throw new InvalidOperationException($"No polypane block with id '{id}' was found.");

        var start = block.Opening;
        var count = block.Closing - block.Opening + 1;
        if (block.Closing + 1 < lines.Count && string.IsNullOrWhiteSpace(lines[block.Closing + 1]))
        {
            count++;
        }
        else if (start > 0 && string.IsNullOrWhiteSpace(lines[start - 1]))
        {
            start--;
            count++;
        }

        lines.RemoveRange(start, count);
        return string.Join(newline, lines);
    }

    private static Block? FindBlock(List<string> lines, string id)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            if (!TryReadFence(lines[index], out var marker, out var info) ||
                !string.Equals(info, "polypane", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var closing = FindClosingFence(lines, index + 1, marker);
            if (closing < 0)
            {
                return null;
            }

            var content = string.Join('\n', lines.GetRange(index + 1, closing - index - 1));
            var root = TryParse(content);
            if (root is not null && IsTarget(root, id))
            {
                return new Block(index, closing, content, root);
            }

            index = closing;
        }

        return null;
    }

    private static JsonObject? TryParse(string content)
    {
        try
        {
            return JsonNode.Parse(content, documentOptions: DocumentOptions) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsTarget(JsonObject root, string id) =>
        root["id"] is JsonValue value &&
        value.TryGetValue<string>(out var declared) &&
        TraceIdentity.IsSameId(declared, id);

    private static int FindClosingFence(List<string> lines, int start, char marker)
    {
        for (var index = start; index < lines.Count; index++)
        {
            var candidate = lines[index].Trim();
            if (candidate.Length >= 3 && candidate.All(character => character == marker))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool TryReadFence(string line, out char marker, out string info)
    {
        marker = default;
        info = string.Empty;
        var trimmed = line.TrimStart();
        if (trimmed.Length < 3 || trimmed[0] is not ('`' or '~'))
        {
            return false;
        }

        var character = trimmed[0];
        var length = trimmed.TakeWhile(candidate => candidate == character).Count();
        if (length < 3)
        {
            return false;
        }

        marker = character;
        info = trimmed[length..].Trim();
        return true;
    }

    private sealed record Block(int Opening, int Closing, string Content, JsonObject Root);
}
