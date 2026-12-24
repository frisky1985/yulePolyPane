using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>A named filter over the trace table: search text, kind, process and sort.</summary>
public sealed record TraceSavedView
{
    public required string Name { get; init; }
    public string Search { get; init; } = string.Empty;
    public TraceNodeKind? Kind { get; init; }
    public string? Process { get; init; }
    public TraceTableColumn Column { get; init; } = TraceTableColumn.Id;
    public bool Descending { get; init; }

    public override string ToString() => Name;
}

/// <summary>
/// Reads and writes <c>.polypane/trace/views.json</c>. Invalid files are reported
/// instead of being silently replaced; saving is atomic.
/// </summary>
public sealed class TraceSavedViewStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public TraceSavedViewStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "views.json");
    }

    public string FilePath { get; }

    public async Task<IReadOnlyList<TraceSavedView>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return [];
        }

        var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The saved views file is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The saved views file must contain an array.");
            }

            var views = new List<TraceSavedView>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("Each saved view must be an object.");
                }

                string? name = null;
                var search = string.Empty;
                TraceNodeKind? kind = null;
                string? process = null;
                var column = TraceTableColumn.Id;
                var descending = false;
                foreach (var property in element.EnumerateObject())
                {
                    switch (property.Name.ToLowerInvariant())
                    {
                        case "name":
                            name = property.Value.GetString();
                            break;
                        case "search":
                            search = property.Value.GetString() ?? string.Empty;
                            break;
                        case "kind":
                            kind = property.Value.ValueKind == JsonValueKind.Null
                                ? null
                                : ParseEnum<TraceNodeKind>(property.Value, "kind");
                            break;
                        case "process":
                            process = property.Value.GetString();
                            break;
                        case "column":
                            column = ParseEnum<TraceTableColumn>(property.Value, "column");
                            break;
                        case "descending":
                            if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            {
                                throw new InvalidDataException("Saved view 'descending' must be true or false.");
                            }

                            descending = property.Value.GetBoolean();
                            break;
                        default:
                            throw new InvalidDataException($"Unknown saved view property '{property.Name}'.");
                    }
                }

                if (name is null)
                {
                    throw new InvalidDataException("A saved view is missing its name.");
                }

                if (process is not null && !TraceProcessValues.All.Contains(process, StringComparer.Ordinal))
                {
                    throw new InvalidDataException($"Saved view '{name}' names an unknown process '{process}'.");
                }

                views.Add(new TraceSavedView
                {
                    Name = name,
                    Search = search,
                    Kind = kind,
                    Process = process,
                    Column = column,
                    Descending = descending
                });
            }

            return Validate(views);
        }
    }

    public async Task SaveAsync(
        IReadOnlyList<TraceSavedView> views,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(views);
        var validated = Validate(views);
        if (validated.Count == 0)
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }

            return;
        }

        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".views-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(validated, SerializerOptions),
                    Utf8,
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static IReadOnlyList<TraceSavedView> Validate(IReadOnlyList<TraceSavedView> views)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<TraceSavedView>(views.Count);
        foreach (var view in views)
        {
            var name = view.Name?.Trim() ?? string.Empty;
            if (name.Length == 0 || name.Length > 80)
            {
                throw new InvalidDataException("Saved view names must be between 1 and 80 characters.");
            }

            if (!seen.Add(name))
            {
                throw new InvalidDataException($"Duplicate saved view name '{name}'.");
            }

            if (view.Process is not null && !TraceProcessValues.All.Contains(view.Process, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Saved view '{name}' names an unknown process '{view.Process}'.");
            }

            normalized.Add(view with { Name = name });
        }

        return [.. normalized.OrderBy(view => view.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static TEnum ParseEnum<TEnum>(JsonElement value, string field)
        where TEnum : struct, Enum
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (!Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
        {
            throw new InvalidDataException($"Saved view '{field}' value '{text}' is not valid.");
        }

        return parsed;
    }
}
