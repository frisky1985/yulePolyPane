using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record TraceLinkEditSnapshot
{
    public string Id { get; init; } = string.Empty;
    public DateTimeOffset At { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string NodeId { get; init; } = string.Empty;
    public string Relation { get; init; } = string.Empty;
    public string Target { get; init; } = string.Empty;
    public bool Remove { get; init; }
    public string BeforeText { get; init; } = string.Empty;
    public string AfterText { get; init; } = string.Empty;

    public static TraceLinkEditSnapshot From(TraceLinkEditResult result, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new TraceLinkEditSnapshot
        {
            Id = Guid.NewGuid().ToString("N"),
            At = at,
            FilePath = result.FilePath,
            NodeId = result.NodeId,
            Relation = result.Relation.ToDeclarationName(),
            Target = result.Target,
            Remove = result.Removed,
            BeforeText = result.BeforeText ?? string.Empty,
            AfterText = result.AfterText ?? string.Empty
        };
    }
}

public sealed record TraceLinkUndoResult(bool Restored, string Message, TraceLinkEditSnapshot? Entry);

/// <summary>
/// Keeps the text before and after each link edit under
/// <c>.polypane/trace/link-edits.json</c>, so one click can restore the previous file
/// content. Only the newest entry is undoable, and only while the file still matches the
/// text the edit produced; hand edits are never overwritten silently.
/// </summary>
public static class TraceLinkEditHistory
{
    public const int MaxEntries = 20;
    private const string FileName = "link-edits.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        FileName);

    public static async Task<IReadOnlyList<TraceLinkEditSnapshot>> LoadAsync(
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
                : JsonSerializer.Deserialize<List<TraceLinkEditSnapshot>>(json, SerializerOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static async Task<TraceLinkEditSnapshot> AppendAsync(
        string path,
        TraceLinkEditSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var entries = new List<TraceLinkEditSnapshot>(await LoadAsync(path, cancellationToken).ConfigureAwait(false));
        entries.Add(snapshot);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(0, entries.Count - MaxEntries);
        }

        await SaveAsync(path, entries, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    /// <summary>Restores the file to the newest snapshot, then drops that snapshot.</summary>
    public static async Task<TraceLinkUndoResult> UndoLastAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var entries = await LoadAsync(GetPath(projectRoot), cancellationToken).ConfigureAwait(false);
        return entries.Count == 0
            ? new TraceLinkUndoResult(false, "There is no link edit to undo.", null)
            : await UndoAsync(projectRoot, entries[^1].Id, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<bool> CanUndoAsync(string projectRoot, CancellationToken cancellationToken = default)
    {
        var entries = await LoadAsync(GetPath(projectRoot), cancellationToken).ConfigureAwait(false);
        return entries.Count > 0;
    }

    /// <summary>
    /// Restores several snapshots in the given order (newest first). Each one follows the
    /// same rules as <see cref="UndoAsync"/>, so a stale snapshot is skipped and reported
    /// instead of overwriting text.
    /// </summary>
    public static async Task<TraceLinkUndoResult> UndoManyAsync(
        string projectRoot,
        IReadOnlyList<string> entryIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        if (entryIds.Count == 0)
        {
            return new TraceLinkUndoResult(false, "No snapshots were selected.", null);
        }

        var restored = 0;
        var problems = new List<string>();
        foreach (var id in entryIds)
        {
            var result = await UndoAsync(projectRoot, id, cancellationToken).ConfigureAwait(false);
            if (result.Restored)
            {
                restored++;
            }
            else if (problems.Count < 3)
            {
                problems.Add(result.Message);
            }
        }

        var message = restored == 0
            ? string.Join(" ", problems)
            : $"Rolled back {restored} edit(s)." + (problems.Count == 0 ? string.Empty : " " + string.Join(" ", problems));
        return new TraceLinkUndoResult(restored > 0, message, null);
    }

    /// <summary>Snapshots newest first, which is the order the history list shows.</summary>
    public static async Task<IReadOnlyList<TraceLinkEditSnapshot>> ListAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var entries = await LoadAsync(GetPath(projectRoot), cancellationToken).ConfigureAwait(false);
        return [.. Enumerable.Reverse(entries)];
    }

    /// <summary>
    /// Restores one named snapshot. Only the newest snapshot of a file can be rolled back:
    /// an older one no longer matches the file that later edits produced.
    /// </summary>
    public static async Task<TraceLinkUndoResult> UndoAsync(
        string projectRoot,
        string entryId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        var path = GetPath(projectRoot);
        var entries = new List<TraceLinkEditSnapshot>(await LoadAsync(path, cancellationToken).ConfigureAwait(false));
        var index = entries.FindIndex(entry => string.Equals(entry.Id, entryId, StringComparison.Ordinal));
        if (index < 0)
        {
            return new TraceLinkUndoResult(false, "That link edit is no longer in the history.", null);
        }

        var entry = entries[index];
        if (entries.Skip(index + 1).Any(later =>
                string.Equals(later.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase)))
        {
            return new TraceLinkUndoResult(
                false,
                $"A newer edit to {Path.GetFileName(entry.FilePath)} exists; roll that one back first.",
                entry);
        }

        if (!File.Exists(entry.FilePath))
        {
            entries.RemoveAt(index);
            await SaveAsync(path, entries, cancellationToken).ConfigureAwait(false);
            return new TraceLinkUndoResult(
                false,
                $"{Path.GetFileName(entry.FilePath)} no longer exists; the snapshot was dropped.",
                entry);
        }

        var current = await File.ReadAllTextAsync(entry.FilePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(current, entry.AfterText, StringComparison.Ordinal))
        {
            return new TraceLinkUndoResult(
                false,
                $"{Path.GetFileName(entry.FilePath)} changed after that edit, so it was not rolled back.",
                entry);
        }

        await WriteAsync(entry.FilePath, entry.BeforeText, cancellationToken).ConfigureAwait(false);
        entries.RemoveAt(index);
        await SaveAsync(path, entries, cancellationToken).ConfigureAwait(false);
        return new TraceLinkUndoResult(
            true,
            $"Rolled back {entry.Relation} from '{entry.NodeId}' to '{entry.Target}' in {Path.GetFileName(entry.FilePath)}.",
            entry);
    }

    private static async Task SaveAsync(
        string path,
        IReadOnlyList<TraceLinkEditSnapshot> entries,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(entries, SerializerOptions);
        await WriteAsync(path, json, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken)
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
