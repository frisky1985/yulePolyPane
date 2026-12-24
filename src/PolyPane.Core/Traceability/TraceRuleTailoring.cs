using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>A rule code, its display name and the severity the built-in rule emits.</summary>
public sealed record TraceRuleDefinition(
    TraceDiagnosticCode Code,
    string Label,
    string Description,
    TraceDiagnosticSeverity DefaultSeverity);

/// <summary>The project-level rules that can be disabled or re-graded.</summary>
public static class TraceRuleCatalog
{
    public static IReadOnlyList<TraceRuleDefinition> All { get; } =
    [
        new(
            TraceDiagnosticCode.DanglingTarget,
            "Dangling target",
            "A declared relation points at an item that does not exist.",
            TraceDiagnosticSeverity.Error),
        new(
            TraceDiagnosticCode.IsolatedNode,
            "Isolated item",
            "An item has no trace links in either direction.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingAllocation,
            "Missing allocation",
            "A requirement has no allocation to an architecture work product.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingImplementation,
            "Missing implementation",
            "A requirement or architecture item is not implemented further downstream.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingVerification,
            "Missing verification",
            "A work product has no verification link to a test item.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingRefinement,
            "Missing refinement",
            "A stakeholder requirement is not refined into a system requirement.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingImpact,
            "Missing impact",
            "A problem or change request does not name the item it affects.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingUpstreamTrace,
            "Missing upstream trace",
            "A work product has no upstream trace from its expected source.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.UnexpectedProcessAssignment,
            "Unexpected process",
            "An item declares a process whose rule does not cover its kind.",
            TraceDiagnosticSeverity.Info),
        new(
            TraceDiagnosticCode.SuspectRelation,
            "Suspect relation",
            "An upstream item changed after the relation was observed.",
            TraceDiagnosticSeverity.Warning),
        new(
            TraceDiagnosticCode.MissingTestResult,
            "Missing test result",
            "A test item does not record the result of its last run.",
            TraceDiagnosticSeverity.Warning)
    ];

    private static readonly Dictionary<TraceDiagnosticCode, int> Order =
        All.Select((definition, index) => (definition.Code, index))
            .ToDictionary(item => item.Code, item => item.index);

    public static bool IsRule(TraceDiagnosticCode code) => TraceRules.IsRuleCode(code);

    public static TraceRuleDefinition? Find(TraceDiagnosticCode code) =>
        All.FirstOrDefault(definition => definition.Code == code);

    internal static int OrderOf(TraceDiagnosticCode code) =>
        Order.TryGetValue(code, out var index) ? index : int.MaxValue;
}

/// <summary>One rule override. A missing severity means "keep the built-in severity".</summary>
public sealed record TraceRuleSetting
{
    public bool Enabled { get; init; } = true;
    public TraceDiagnosticSeverity? Severity { get; init; }

    public bool IsDefault => Enabled && Severity is null;
}

/// <summary>
/// Project rule tailoring: disabling a rule removes its findings and overriding the
/// severity changes how the finding counts in assessments and exports. Rules that
/// describe broken data (dangling targets) remain listed so the override is visible.
/// </summary>
public sealed class TraceRuleConfiguration
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Dictionary<TraceDiagnosticCode, TraceRuleSetting> _settings;

    private TraceRuleConfiguration(IReadOnlyDictionary<TraceDiagnosticCode, TraceRuleSetting> settings)
    {
        _settings = new Dictionary<TraceDiagnosticCode, TraceRuleSetting>(settings);
    }

    public static TraceRuleConfiguration Default { get; } = new(
        new Dictionary<TraceDiagnosticCode, TraceRuleSetting>());

    public IReadOnlyDictionary<TraceDiagnosticCode, TraceRuleSetting> Settings => _settings;

    public bool HasOverrides => _settings.Count > 0;

    public int EnabledCount => TraceRuleCatalog.All.Count(definition => IsEnabled(definition.Code));

    public int DisabledCount => TraceRuleCatalog.All.Count - EnabledCount;

    public bool IsEnabled(TraceDiagnosticCode code) =>
        !_settings.TryGetValue(code, out var setting) || setting.Enabled;

    public TraceDiagnosticSeverity? SeverityFor(TraceDiagnosticCode code) =>
        _settings.TryGetValue(code, out var setting) ? setting.Severity : null;

    public TraceDiagnosticSeverity EffectiveSeverity(TraceDiagnosticCode code)
    {
        if (SeverityFor(code) is { } severity)
        {
            return severity;
        }

        return TraceRuleCatalog.Find(code)?.DefaultSeverity ?? TraceDiagnosticSeverity.Warning;
    }

    public static TraceRuleConfiguration FromSettings(
        IReadOnlyDictionary<TraceDiagnosticCode, TraceRuleSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var effective = new Dictionary<TraceDiagnosticCode, TraceRuleSetting>();
        foreach (var (code, setting) in settings)
        {
            if (!TraceRuleCatalog.IsRule(code))
            {
                throw new ArgumentException($"'{code}' is not a tailorable rule code.", nameof(settings));
            }

            if (!setting.IsDefault)
            {
                effective[code] = setting;
            }
        }

        return effective.Count == 0 ? Default : new TraceRuleConfiguration(effective);
    }

    public TraceRuleConfiguration With(
        TraceDiagnosticCode code,
        bool enabled,
        TraceDiagnosticSeverity? severity)
    {
        if (!TraceRuleCatalog.IsRule(code))
        {
            throw new ArgumentException($"'{code}' is not a tailorable rule code.", nameof(code));
        }

        var settings = new Dictionary<TraceDiagnosticCode, TraceRuleSetting>(_settings)
        {
            [code] = new TraceRuleSetting { Enabled = enabled, Severity = severity }
        };
        return FromSettings(settings);
    }

    /// <summary>The filtered findings; disabled rules disappear and overrides win.</summary>
    public IReadOnlyList<TraceDiagnostic> Apply(IReadOnlyList<TraceDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (!HasOverrides)
        {
            return diagnostics;
        }

        var results = new List<TraceDiagnostic>(diagnostics.Count);
        foreach (var diagnostic in diagnostics)
        {
            var tailored = Apply(diagnostic);
            if (tailored is not null)
            {
                results.Add(tailored);
            }
        }

        return results;
    }

    internal TraceDiagnostic? Apply(TraceDiagnostic diagnostic)
    {
        if (!TraceRuleCatalog.IsRule(diagnostic.Code) ||
            !_settings.TryGetValue(diagnostic.Code, out var setting))
        {
            return diagnostic;
        }

        if (!setting.Enabled)
        {
            return null;
        }

        return setting.Severity is { } severity ? diagnostic with { Severity = severity } : diagnostic;
    }

    public string Serialize()
    {
        var rules = new Dictionary<string, TraceRuleSettingFile>(StringComparer.Ordinal);
        foreach (var definition in TraceRuleCatalog.All)
        {
            if (!_settings.TryGetValue(definition.Code, out var setting))
            {
                continue;
            }

            rules[definition.Code.ToString()] = new TraceRuleSettingFile
            {
                Enabled = setting.Enabled,
                Severity = setting.Severity
            };
        }

        return JsonSerializer.Serialize(new TraceRuleConfigurationFile { Rules = rules }, SerializerOptions);
    }

    public static TraceRuleConfiguration Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The rule configuration is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The rule configuration must be a JSON object.");
            }

            var settings = new Dictionary<TraceDiagnosticCode, TraceRuleSetting>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "rules", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"Unknown rule configuration property '{property.Name}'.");
                }

                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("'rules' must be an object keyed by rule code.");
                }

                foreach (var rule in property.Value.EnumerateObject())
                {
                    settings[ParseCode(rule.Name)] = ParseSetting(rule);
                }
            }

            return FromSettings(settings);
        }
    }

    private static TraceDiagnosticCode ParseCode(string name)
    {
        if (Enum.TryParse<TraceDiagnosticCode>(name, ignoreCase: true, out var code) &&
            TraceRuleCatalog.IsRule(code))
        {
            return code;
        }

        throw new InvalidDataException($"'{name}' is not a rule code that can be tailored.");
    }

    private static TraceRuleSetting ParseSetting(JsonProperty rule)
    {
        if (rule.Value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Rule '{rule.Name}' must be an object.");
        }

        var enabled = true;
        TraceDiagnosticSeverity? severity = null;
        foreach (var setting in rule.Value.EnumerateObject())
        {
            switch (setting.Name.ToLowerInvariant())
            {
                case "enabled":
                    if (setting.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        throw new InvalidDataException($"Rule '{rule.Name}': 'enabled' must be true or false.");
                    }

                    enabled = setting.Value.GetBoolean();
                    break;

                case "severity":
                    if (setting.Value.ValueKind == JsonValueKind.Null)
                    {
                        severity = null;
                        break;
                    }

                    var text = setting.Value.ValueKind == JsonValueKind.String
                        ? setting.Value.GetString()
                        : null;
                    if (!Enum.TryParse<TraceDiagnosticSeverity>(text, ignoreCase: true, out var parsed) ||
                        !Enum.IsDefined(parsed))
                    {
                        throw new InvalidDataException(
                            $"Rule '{rule.Name}': 'severity' must be Info, Warning or Error.");
                    }

                    severity = parsed;
                    break;

                default:
                    throw new InvalidDataException(
                        $"Rule '{rule.Name}': unknown setting '{setting.Name}'.");
            }
        }

        return new TraceRuleSetting { Enabled = enabled, Severity = severity };
    }

    private sealed record TraceRuleConfigurationFile
    {
        public IReadOnlyDictionary<string, TraceRuleSettingFile> Rules { get; init; } =
            new Dictionary<string, TraceRuleSettingFile>();
    }

    private sealed record TraceRuleSettingFile
    {
        public bool Enabled { get; init; } = true;
        public TraceDiagnosticSeverity? Severity { get; init; }
    }
}

/// <summary>
/// Reads and writes <c>.polypane/trace/config.json</c>. A missing file means the
/// built-in rule set; an unreadable or invalid file is reported instead of silently
/// changing which findings the project shows.
/// </summary>
public sealed class TraceRuleConfigurationStore
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public TraceRuleConfigurationStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "config.json");
    }

    public string FilePath { get; }

    public async Task<TraceRuleConfiguration> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return TraceRuleConfiguration.Default;
        }

        var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
        return TraceRuleConfiguration.Deserialize(json);
    }

    public async Task SaveAsync(
        TraceRuleConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.HasOverrides)
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }

            return;
        }

        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".config-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(
                    temporaryPath,
                    configuration.Serialize(),
                    Utf8,
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, FilePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

public static class TraceRuleTailoring
{
    /// <summary>
    /// Rebuilds the graph with the project configuration applied. Rule findings are
    /// recomputed from the same nodes and relations, so the result stays derived.
    /// </summary>
    public static TraceGraph Apply(TraceGraph graph, TraceRuleConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (configuration is null || !configuration.HasOverrides)
        {
            return graph;
        }

        return new TraceGraph(
            graph.Nodes,
            graph.Relations,
            graph.StructuralDiagnostics,
            graph.InlineReferences,
            configuration);
    }
}
