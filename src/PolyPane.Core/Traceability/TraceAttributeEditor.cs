using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Writes node attributes back into the declared <c>attributes</c> object of a
/// polypane block. Only the target block is re-serialized; the prose around it is
/// left byte-for-byte intact.
/// </summary>
public static class TraceAttributeEditor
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
    /// Applies <paramref name="values"/> to the block whose <c>id</c> matches.
    /// A blank value removes the attribute; an empty attributes object disappears.
    /// </summary>
    public static string SetValues(string markdown, string id, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(values);
        if (!TraceIdentity.IsValid(id))
        {
            throw new ArgumentException("An attribute edit needs a node id.", nameof(id));
        }

        var newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = markdown
            .Split('\n')
            .Select(line => line.EndsWith('\r') ? line[..^1] : line)
            .ToList();
        var block = FindBlock(lines, id) ??
                    throw new InvalidOperationException($"No polypane block with id '{id}' was found.");

        var root = block.Root;
        var attributes = root["attributes"] as JsonObject;
        if (attributes is null && root.ContainsKey("attributes"))
        {
            root.Remove("attributes");
        }

        var changed = false;
        foreach (var (rawName, rawValue) in values)
        {
            var name = TraceAttributeNames.Normalize(rawName);
            if (name.Length == 0)
            {
                continue;
            }

            var text = rawValue?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                var existingKey = FindKey(attributes, name);
                if (existingKey is not null && attributes!.Remove(existingKey))
                {
                    changed = true;
                }

                continue;
            }

            attributes ??= new JsonObject();
            var key = FindKey(attributes, name);
            if (key is null)
            {
                attributes[name] = text;
                changed = true;
                continue;
            }

            var current = attributes[key];
            if (current is JsonValue currentValue &&
                currentValue.TryGetValue<string>(out var currentText) &&
                string.Equals(currentText, text, StringComparison.Ordinal))
            {
                continue;
            }

            attributes[key] = text;
            changed = true;
        }

        if (attributes is not null)
        {
            if (attributes.Count == 0)
            {
                changed |= root.Remove("attributes");
            }
            else if (root["attributes"] is null)
            {
                root["attributes"] = attributes;
                changed = true;
            }
        }

        if (!changed)
        {
            return markdown;
        }

        var json = root.ToJsonString(new JsonSerializerOptions(SerializerOptions)
        {
            WriteIndented = block.Content.Contains('\n')
        });
        lines.RemoveRange(block.Opening + 1, block.Closing - block.Opening - 1);
        lines.InsertRange(block.Opening + 1, json.Split('\n'));
        return string.Join(newline, lines);
    }

    private static string? FindKey(JsonObject? attributes, string name)
    {
        if (attributes is null)
        {
            return null;
        }

        foreach (var property in attributes)
        {
            if (string.Equals(TraceAttributeNames.Normalize(property.Key), name, StringComparison.Ordinal))
            {
                return property.Key;
            }
        }

        return null;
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
