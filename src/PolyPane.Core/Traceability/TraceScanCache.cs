using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>The parse products of one Markdown file, keyed by its content fingerprint.</summary>
public sealed record TraceScanCacheEntry
{
    public required string ContentHash { get; init; }
    public IReadOnlyList<TraceDeclaration> Declarations { get; init; } = [];
    public IReadOnlyList<TraceInlineReference> References { get; init; } = [];
    public IReadOnlyList<TraceDiagnostic> Diagnostics { get; init; } = [];
    public IReadOnlyList<string> VersionParts { get; init; } = [];
}

/// <summary>
/// Stores per-file parse results under <c>.polypane/trace/scan-cache.json</c>. The
/// cache only avoids re-parsing unchanged files; it never feeds the baseline hash,
/// and an unreadable or corrupt cache simply means a full rescan.
/// </summary>
public sealed class TraceScanCacheStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public TraceScanCacheStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "scan-cache.json");
    }

    public string FilePath { get; }

    public async Task<IReadOnlyDictionary<string, TraceScanCacheEntry>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return new Dictionary<string, TraceScanCacheEntry>(StringComparer.Ordinal);
        }

        try
        {
            var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            var entries = JsonSerializer.Deserialize<Dictionary<string, TraceScanCacheEntry>>(json, SerializerOptions);
            return entries ?? new Dictionary<string, TraceScanCacheEntry>(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, TraceScanCacheEntry>(StringComparer.Ordinal);
        }
    }

    public async Task SaveAsync(
        IReadOnlyDictionary<string, TraceScanCacheEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".scan-cache-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(entries, SerializerOptions),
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
}
