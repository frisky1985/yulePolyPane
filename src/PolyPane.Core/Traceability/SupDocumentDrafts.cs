using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Builds a new Draft from a frozen document record. The new block gets a new id,
/// a bumped version and <c>supersedes</c>; approval fields are cleared and the
/// frozen baseline is never written to.
/// </summary>
public static class SupDocumentDrafts
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string NextVersion(string? version)
    {
        var text = version?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "0.1";
        }

        var parts = text.Split('.');
        if (parts.Length > 0 && int.TryParse(parts[^1], out var last))
        {
            parts[^1] = (last + 1).ToString();
            return string.Join('.', parts);
        }

        return $"{text}.1";
    }

    public static string UniqueId(string baseId, IEnumerable<string> existingIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseId);
        var taken = new HashSet<string>(
            (existingIds ?? []).Select(TraceIdentity.CreateKey),
            StringComparer.Ordinal);
        if (!taken.Contains(TraceIdentity.CreateKey(baseId)))
        {
            return TraceIdentity.Normalize(baseId);
        }

        for (var suffix = 2; suffix < 10_000; suffix++)
        {
            var candidate = $"{baseId}-{suffix}";
            if (!taken.Contains(TraceIdentity.CreateKey(candidate)))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No free id could be derived from '{baseId}'.");
    }

    public static string CreateJson(SupDocument source, string newId, string version)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(newId);
        var processes = new JsonArray();
        foreach (var process in source.Processes)
        {
            processes.Add(process);
        }

        var links = new JsonArray();
        foreach (var link in source.Links)
        {
            links.Add(link);
        }

        var root = new JsonObject
        {
            ["id"] = TraceIdentity.Normalize(newId),
            ["title"] = source.DisplayTitle,
            ["version"] = string.IsNullOrWhiteSpace(version) ? NextVersion(source.Version) : version.Trim(),
            ["status"] = "Draft",
            ["owner"] = source.Owner,
            ["processes"] = processes,
            ["links"] = links,
            ["supersedes"] = source.Id
        };
        if (source.EvidenceType.Length > 0)
        {
            root["evidenceType"] = source.EvidenceType;
        }

        if (source.ExternalRef.Length > 0)
        {
            root["externalRef"] = source.ExternalRef;
        }

        return root.ToJsonString(SerializerOptions);
    }

    public static string CreateMarkdown(SupDocument source, string newId, string version)
    {
        var json = CreateJson(source, newId, version);
        return SupDocumentEditor.AppendDocument($"# {source.DisplayTitle}\n", json);
    }
}
