using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// One record as last seen by a sync: the fingerprint of its mapped fields, when it
/// was last present and the declaration parsed from it. The declaration is a cache:
/// a fingerprint hit reuses it instead of mapping the record again.
/// </summary>
public sealed record FeishuSyncRecord
{
    public required string AppToken { get; init; }
    public required string TableId { get; init; }
    public required string RecordId { get; init; }
    public required string FieldsSha256 { get; init; }
    public IReadOnlyDictionary<string, string> FieldHashes { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public DateTimeOffset LastSeenAt { get; init; }
    public DateTimeOffset? MissingSince { get; init; }
    public TraceDeclaration? Declaration { get; init; }
}

internal sealed record FeishuSyncStateDocument
{
    public int Version { get; init; } = FeishuSyncState.CurrentVersion;
    public IReadOnlyList<FeishuSyncRecord> Records { get; init; } = [];
}

/// <summary>
/// Derived snapshot of the last Feishu sync under <c>.polypane/trace/feishu-state.json</c>.
/// Deleting the file only costs work, never correctness: every record is fetched again
/// and mapped from scratch. Nothing here is part of the baseline hash or the evidence.
/// </summary>
public sealed class FeishuSyncState : IFeishuDeclarationCache
{
    public const int CurrentVersion = 1;
    private const string FileName = "feishu-state.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Dictionary<string, FeishuSyncRecord> _records = new(StringComparer.Ordinal);

    /// <summary>A corrupted snapshot is ignored rather than fatal; the message explains why.</summary>
    public string? LoadProblem { get; private set; }

    public IReadOnlyList<FeishuSyncRecord> Records => [.. _records.Values
        .OrderBy(record => record.AppToken, StringComparer.Ordinal)
        .ThenBy(record => record.TableId, StringComparer.Ordinal)
        .ThenBy(record => record.RecordId, StringComparer.Ordinal)];

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        FileName);

    public static string CreateKey(string appToken, string tableId, string recordId) =>
        $"{appToken}\u001f{tableId}\u001f{recordId}";

    /// <summary>
    /// Fingerprint of a record: its raw field content plus the binding that decides how
    /// it is mapped. A config change invalidates the snapshot without touching the data.
    /// </summary>
    public static string ComputeFingerprint(FeishuTableBinding binding, JsonElement fields)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var raw = fields.ValueKind == JsonValueKind.Undefined ? "{}" : fields.GetRawText();
        var payload = BindingSignature(binding) + "\n" + raw;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>Per-field hashes so reconciliation can name the fields that changed.</summary>
    public static IReadOnlyDictionary<string, string> ComputeFieldHashes(JsonElement fields)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (fields.ValueKind != JsonValueKind.Object)
        {
            return hashes;
        }

        foreach (var property in fields.EnumerateObject())
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(property.Value.GetRawText()));
            hashes[property.Name] = Convert.ToHexStringLower(hash)[..16];
        }

        return hashes;
    }

    public static async Task<FeishuSyncState> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var state = new FeishuSyncState();
        if (!File.Exists(path))
        {
            return state;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return state;
            }

            var document = JsonSerializer.Deserialize<FeishuSyncStateDocument>(json, SerializerOptions);
            if (document?.Records is null)
            {
                return state;
            }

            foreach (var record in document.Records)
            {
                if (record is not null)
                {
                    state._records[CreateKey(record.AppToken, record.TableId, record.RecordId)] = record;
                }
            }
        }
        catch (JsonException exception)
        {
            state._records.Clear();
            state.LoadProblem = $"The Feishu sync snapshot was ignored because it is not readable: {exception.Message}";
        }

        return state;
    }

    public async Task SaveAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var document = new FeishuSyncStateDocument { Version = CurrentVersion, Records = Records };
            var json = JsonSerializer.Serialize(document, SerializerOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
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

    public FeishuSyncRecord? Find(string appToken, string tableId, string recordId) =>
        _records.TryGetValue(CreateKey(appToken, tableId, recordId), out var record) ? record : null;

    public bool TryGet(string appToken, string tableId, string recordId, out string sha256)
    {
        if (_records.TryGetValue(CreateKey(appToken, tableId, recordId), out var record))
        {
            sha256 = record.FieldsSha256;
            return true;
        }

        sha256 = string.Empty;
        return false;
    }

    public void Remember(
        string appToken,
        string tableId,
        string recordId,
        string sha256,
        DateTimeOffset seenAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        ArgumentNullException.ThrowIfNull(recordId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);

        var key = CreateKey(appToken, tableId, recordId);
        _records[key] = _records.TryGetValue(key, out var existing)
            ? existing with { FieldsSha256 = sha256, LastSeenAt = seenAt, MissingSince = null }
            : new FeishuSyncRecord
            {
                AppToken = appToken,
                TableId = tableId,
                RecordId = recordId,
                FieldsSha256 = sha256,
                LastSeenAt = seenAt
            };    }

    public void MarkSeen(string appToken, string tableId, string recordId, DateTimeOffset seenAt)
    {
        var key = CreateKey(appToken, tableId, recordId);
        if (_records.TryGetValue(key, out var existing))
        {
            _records[key] = existing with { LastSeenAt = seenAt, MissingSince = null };
        }
    }

    /// <summary>Marks a record that exists in the snapshot but was absent from the last read.</summary>
    public void MarkMissing(string appToken, string tableId, string recordId, DateTimeOffset missingSince)
    {
        var key = CreateKey(appToken, tableId, recordId);
        if (_records.TryGetValue(key, out var existing) && existing.MissingSince is null)
        {
            _records[key] = existing with { MissingSince = missingSince };
        }
    }

    public void Clear()
    {
        _records.Clear();
        LoadProblem = null;
    }

    public bool TryReuse(FeishuTableBinding binding, FeishuRecord record, out TraceDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(record);
        if (_records.TryGetValue(CreateKey(binding.AppToken, binding.TableId, record.RecordId), out var existing) &&
            existing.Declaration is not null &&
            string.Equals(
                existing.FieldsSha256,
                ComputeFingerprint(binding, record.Fields),
                StringComparison.Ordinal))
        {
            declaration = existing.Declaration;
            return true;
        }

        declaration = null!;
        return false;
    }

    public void Store(FeishuTableBinding binding, FeishuRecord record, TraceDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(declaration);

        _records[CreateKey(binding.AppToken, binding.TableId, record.RecordId)] = new FeishuSyncRecord
        {
            AppToken = binding.AppToken,
            TableId = binding.TableId,
            RecordId = record.RecordId,
            FieldsSha256 = ComputeFingerprint(binding, record.Fields),
            FieldHashes = ComputeFieldHashes(record.Fields),
            LastSeenAt = DateTimeOffset.UtcNow,
            Declaration = declaration
        };
    }

    /// <summary>
    /// Declarations of a table that could not be read this time, so a transient failure
    /// does not remove already imported items from the graph.
    /// </summary>
    public IReadOnlyList<TraceDeclaration> GetCached(FeishuTableBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return [.. _records.Values
            .Where(record => record.Declaration is not null &&
                             record.MissingSince is null &&
                             string.Equals(record.AppToken, binding.AppToken, StringComparison.Ordinal) &&
                             string.Equals(record.TableId, binding.TableId, StringComparison.Ordinal))
            .OrderBy(record => record.RecordId, StringComparer.Ordinal)
            .Select(record => record.Declaration!)];
    }

    private static string BindingSignature(FeishuTableBinding binding) => string.Join(
        '|',
        binding.Kind.ToString(),
        binding.BusinessIdField,
        binding.TitleField ?? string.Empty,
        binding.ProcessesField ?? string.Empty,
        string.Join(',', binding.LinkFields.Select(link => $"{link.Relation}:{link.Field}")),
        string.Join(
            ',',
            binding.AttributeFields
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}")));
}
