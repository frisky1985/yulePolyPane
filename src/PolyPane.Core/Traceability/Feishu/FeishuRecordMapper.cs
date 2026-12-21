using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Reads Bitable cell values without assuming a table layout: every field is mapped
/// explicitly by configuration, and a missing business code is a diagnostic.
/// </summary>
public static class FeishuRecordMapper
{
    public static string? ReadText(JsonElement fields, string? fieldName)
    {
        if (string.IsNullOrWhiteSpace(fieldName) ||
            fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty(fieldName, out var value))
        {
            return null;
        }

        return ReadTextValue(value);
    }

    public static IReadOnlyList<string> ReadTextValues(JsonElement fields, string? fieldName)
    {
        if (string.IsNullOrWhiteSpace(fieldName) ||
            fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty(fieldName, out var value))
        {
            return [];
        }

        var values = new List<string>();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var text = ReadTextValue(item);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    values.Add(text.Trim());
                }
            }
        }
        else
        {
            var text = ReadTextValue(value);
            if (!string.IsNullOrWhiteSpace(text))
            {
                values.Add(text.Trim());
            }
        }

        return values;
    }

    public static IReadOnlyList<string> ReadRecordIds(JsonElement fields, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(fieldName) ||
            fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty(fieldName, out var value))
        {
            return [];
        }

        var ids = new List<string>();
        CollectRecordIds(value, ids);
        return ids.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Hash covers only field content: record_id churn must not change a node revision.
    /// </summary>
    public static string CreateRevision(JsonElement fields)
    {
        var raw = fields.ValueKind == JsonValueKind.Undefined ? "{}" : fields.GetRawText();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"feishu:{Convert.ToHexStringLower(hash)}";
    }

    public static IReadOnlyList<string> ReadProcesses(
        JsonElement fields,
        string? fieldName,
        out IReadOnlyList<string> unknown)
    {
        var unknownProcesses = new List<string>();
        var processes = new List<string>();
        foreach (var raw in ReadTextValues(fields, fieldName))
        {
            foreach (var part in raw.Split([',', ';', '，', '；', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!TraceProcessValues.IsKnown(part))
                {
                    unknownProcesses.Add(part);
                    continue;
                }

                var canonical = TraceProcessValues.Canonicalize(part);
                if (!processes.Contains(canonical, StringComparer.Ordinal))
                {
                    processes.Add(canonical);
                }
            }
        }

        unknown = unknownProcesses;
        return processes;
    }

    private static string? ReadTextValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.Array => string.Concat(
            element.EnumerateArray()
                .Select(ReadTextValue)
                .Where(value => !string.IsNullOrEmpty(value))),
        JsonValueKind.Object => ReadObjectText(element),
        _ => null
    };

    private static string? ReadObjectText(JsonElement element)
    {
        if (element.TryGetProperty("text", out var text))
        {
            return ReadTextValue(text);
        }

        if (element.TryGetProperty("value", out var value))
        {
            return ReadTextValue(value);
        }

        return null;
    }

    private static void CollectRecordIds(JsonElement element, List<string> ids)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var single = element.GetString();
                if (!string.IsNullOrWhiteSpace(single))
                {
                    ids.Add(single.Trim());
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectRecordIds(item, ids);
                }

                break;
            case JsonValueKind.Object:
                if (element.TryGetProperty("record_id", out var recordId) &&
                    recordId.ValueKind == JsonValueKind.String)
                {
                    var value = recordId.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        ids.Add(value.Trim());
                    }
                }

                if (element.TryGetProperty("record_ids", out var recordIds))
                {
                    CollectRecordIds(recordIds, ids);
                }

                if (element.TryGetProperty("value", out var nested))
                {
                    CollectRecordIds(nested, ids);
                }

                break;
        }
    }
}
