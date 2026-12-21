using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Immutable evidence snapshot: later scans must never mutate an existing one.
/// </summary>
public sealed record TraceSnapshot
{
    public required string Revision { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required IReadOnlyList<TraceNode> Nodes { get; init; }
    public required IReadOnlyList<TraceRelation> Relations { get; init; }
    public required IReadOnlyList<TraceDiagnostic> Diagnostics { get; init; }

    public static TraceSnapshot Capture(TraceGraph graph, string revision, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return new TraceSnapshot
        {
            Revision = revision,
            CreatedAt = createdAt,
            Nodes = [.. graph.Nodes],
            Relations = [.. graph.Relations],
            Diagnostics = [.. graph.Diagnostics]
        };
    }

    public TraceGraph ToGraph() => new(
        Nodes,
        Relations,
        Diagnostics.Where(diagnostic => !TraceRules.IsRuleCode(diagnostic.Code)));
}

public sealed class TraceSnapshotStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public TraceSnapshotStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        DirectoryPath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace");
    }

    public string DirectoryPath { get; }

    public static string Serialize(TraceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, SerializerOptions);
    }

    public static TraceSnapshot Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<TraceSnapshot>(json, SerializerOptions)
               ?? throw new JsonException("The snapshot contains null instead of a snapshot object.");
    }

    public async Task<string> SaveAsync(TraceSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var timestamp = snapshot.CreatedAt.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'");
        var path = Path.Combine(DirectoryPath, $"snapshot-{timestamp}.json");
        var temporaryPath = Path.Combine(DirectoryPath, $"snapshot-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            for (var index = 1; File.Exists(path); index++)
            {
                path = Path.Combine(DirectoryPath, $"snapshot-{timestamp}-{index}.json");
            }

            var json = Serialize(snapshot);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path);
            return path;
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

            _gate.Release();
        }
    }

    public async Task<TraceSnapshot?> LoadLatestAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return null;
            }

            foreach (var path in Directory.GetFiles(DirectoryPath, "snapshot-*.json")
                         .OrderByDescending(value => value, StringComparer.Ordinal))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
                    return Deserialize(json);
                }
                catch (Exception exception) when (exception is JsonException or IOException or NotSupportedException)
                {
                }
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }
}
