using System.Text.Json;

namespace PolyPane.Core.Traceability;

public enum TraceEvidencePolicyMode
{
    /// <summary>Evidence gaps are reported but never block freezing. Default.</summary>
    Warn,

    /// <summary>Required gaps block freezing when the organization opts in.</summary>
    Block
}

public sealed record TraceEvidencePolicyLoadResult(
    TraceEvidencePolicy Policy,
    string RawJson,
    IReadOnlyList<TraceDiagnostic> Diagnostics,
    bool IsValid);

/// <summary>
/// Project policy under <c>.polypane/trace/evidence-policy.json</c>. The file may
/// relax individual slots, but it can never invent slots or change the catalog.
/// </summary>
public sealed record TraceEvidencePolicy
{
    public const string RelativePath = ".polypane/trace/evidence-policy.json";

    public static TraceEvidencePolicy Default { get; } = new();

    public TraceEvidencePolicyMode Mode { get; init; } = TraceEvidencePolicyMode.Warn;

    public string CatalogVersion { get; init; } = Aspice31EvidenceCatalog.CatalogVersion;

    public IReadOnlyDictionary<string, bool> RequiredOverrides { get; init; } =
        new Dictionary<string, bool>(StringComparer.Ordinal);

    public bool IsRequired(AspiceEvidenceSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return RequiredOverrides.TryGetValue(slot.SlotId, out var required) ? required : slot.Required;
    }

    /// <summary>The raw text captured by a baseline; <c>null</c> means "no policy file".</summary>
    public static TraceEvidencePolicyLoadResult Load(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var path = Path.Combine(Path.GetFullPath(projectRoot), RelativePath);
        if (!File.Exists(path))
        {
            return new TraceEvidencePolicyLoadResult(
                Default,
                string.Empty,
                [],
                IsValid: true);
        }

        string raw;
        try
        {
            raw = File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Invalid(
                raw: string.Empty,
                $"Evidence policy '{RelativePath}' could not be read: {exception.Message}");
        }

        return Parse(raw);
    }

    public static TraceEvidencePolicyLoadResult Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new TraceEvidencePolicyLoadResult(Default, string.Empty, [], IsValid: true);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(raw);
        }
        catch (JsonException exception)
        {
            return Invalid(raw, $"Evidence policy is not valid JSON: {exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Invalid(raw, "Evidence policy must be a JSON object.");
            }

            var mode = TraceEvidencePolicyMode.Warn;
            var modeText = ReadString(root, "mode");
            if (!string.IsNullOrWhiteSpace(modeText) &&
                !Enum.TryParse(modeText.Trim(), ignoreCase: true, out mode))
            {
                return Invalid(raw, $"Evidence policy mode '{modeText}' must be 'warn' or 'block'.");
            }

            if (root.TryGetProperty("mode", out var modeElement) &&
                modeElement.ValueKind != JsonValueKind.String)
            {
                return Invalid(raw, "Evidence policy 'mode' must be a string.");
            }

            var catalogVersion = ReadString(root, "catalogVersion")?.Trim();
            var diagnostics = new List<TraceDiagnostic>();
            var effectiveVersion = Aspice31EvidenceCatalog.CatalogVersion;
            if (!string.IsNullOrEmpty(catalogVersion) &&
                !string.Equals(catalogVersion, Aspice31EvidenceCatalog.CatalogVersion, StringComparison.Ordinal))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidEvidencePolicy,
                    Severity = TraceDiagnosticSeverity.Warning,
                    Message = $"Evidence policy targets catalog '{catalogVersion}' but this build ships '{Aspice31EvidenceCatalog.CatalogVersion}'; the policy is kept as written."
                });
            }

            var overrides = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (root.TryGetProperty("slots", out var slots))
            {
                if (slots.ValueKind != JsonValueKind.Object)
                {
                    return Invalid(raw, "Evidence policy 'slots' must be an object.");
                }

                foreach (var slot in slots.EnumerateObject())
                {
                    if (Aspice31EvidenceCatalog.FindSlot(slot.Name) is null)
                    {
                        return Invalid(raw, $"Evidence policy names the unknown slot '{slot.Name}'.");
                    }

                    if (slot.Value.ValueKind != JsonValueKind.Object ||
                        !slot.Value.TryGetProperty("required", out var requiredElement) ||
                        requiredElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        return Invalid(raw, $"Evidence policy slot '{slot.Name}' must be an object with a boolean 'required'.");
                    }

                    overrides[slot.Name] = requiredElement.ValueKind == JsonValueKind.True;
                }
            }

            var policy = new TraceEvidencePolicy
            {
                Mode = mode,
                CatalogVersion = effectiveVersion,
                RequiredOverrides = overrides
            };
            return new TraceEvidencePolicyLoadResult(policy, raw, diagnostics, IsValid: true);
        }
    }

    private static TraceEvidencePolicyLoadResult Invalid(string raw, string message) =>
        new(
            Default,
            raw,
            [
                new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidEvidencePolicy,
                    Severity = TraceDiagnosticSeverity.Error,
                    Message = message
                }
            ],
            IsValid: false);

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
