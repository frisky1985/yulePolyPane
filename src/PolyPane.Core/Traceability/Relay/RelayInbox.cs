using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability.Relay;

public enum RelaySource
{
    Feishu,
    GitLab
}

/// <summary>One webhook delivery kept for the desktop app to consume on its next sync.</summary>
public sealed record RelayEvent
{
    public string Id { get; init; } = string.Empty;
    public RelaySource Source { get; init; }
    public string Kind { get; init; } = string.Empty;
    public DateTimeOffset ReceivedAt { get; init; }
    public string Summary { get; init; } = string.Empty;
}

/// <summary>
/// Stores relay deliveries under <c>.polypane/trace/relay-events.json</c>. The relay writes,
/// the desktop app reads and clears; the file is derived data and may be deleted.
/// </summary>
public static class RelayInbox
{
    public const int MaxEvents = 200;
    private const string FileName = "relay-events.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        FileName);

    public static async Task<IReadOnlyList<RelayEvent>> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(json)
                ? []
                : JsonSerializer.Deserialize<List<RelayEvent>>(json, SerializerOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Appends unless the delivery id was already stored. Returns false for duplicates.</summary>
    public static async Task<bool> AppendAsync(
        string path,
        RelayEvent relayEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relayEvent);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var events = new List<RelayEvent>(await LoadAsync(path, cancellationToken).ConfigureAwait(false));
            if (events.Any(existing => string.Equals(existing.Id, relayEvent.Id, StringComparison.Ordinal)))
            {
                return false;
            }

            events.Add(relayEvent);
            if (events.Count > MaxEvents)
            {
                events.RemoveRange(0, events.Count - MaxEvents);
            }

            await WriteAsync(path, events, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Drops stored events, optionally only for one source. Returns how many were removed.</summary>
    public static async Task<int> ClearAsync(
        string projectRoot,
        RelaySource? source = null,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(projectRoot);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var events = new List<RelayEvent>(await LoadAsync(path, cancellationToken).ConfigureAwait(false));
            var remaining = source is null
                ? []
                : events.Where(item => item.Source != source).ToList();
            var removed = events.Count - remaining.Count;
            if (removed > 0)
            {
                await WriteAsync(path, remaining, cancellationToken).ConfigureAwait(false);
            }

            return removed;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<int> CountAsync(string projectRoot, CancellationToken cancellationToken = default)
    {
        var events = await LoadAsync(GetPath(projectRoot), cancellationToken).ConfigureAwait(false);
        return events.Count;
    }

    /// <summary>Counts pending events for one source, so each connector card can show its own backlog.</summary>
    public static async Task<int> CountAsync(
        string projectRoot,
        RelaySource source,
        CancellationToken cancellationToken = default)
    {
        var events = await LoadAsync(GetPath(projectRoot), cancellationToken).ConfigureAwait(false);
        return events.Count(item => item.Source == source);
    }

    private static async Task WriteAsync(
        string path,
        IReadOnlyList<RelayEvent> events,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(events, SerializerOptions);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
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
}
