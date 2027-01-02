using System.Collections.Concurrent;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Per-requirement confirmation records under <c>.polypane/trace/reqgen/&lt;ID&gt;.json</c>.
///
/// The file holds an ordered array: confirming again never rewrites history, it appends one more
/// record so the reviewer can see every rejected and edited version. Writes are serialised per file
/// and land through a temporary file, so two confirmations cannot truncate each other.
/// </summary>
public sealed class ReqGenStore
{
    /// <summary>Folder under <c>.polypane/trace/</c> that holds the evidence records.</summary>
    public const string FolderName = "reqgen";

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates =
        new(StringComparer.Ordinal);

    private readonly string _projectRoot;
    private readonly SemaphoreSlim _gate;

    public ReqGenStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
        FolderPath = Path.Combine(_projectRoot, ".polypane", "trace", FolderName);
        _gate = FileGates.GetOrAdd(FolderPath, _ => new SemaphoreSlim(1, 1));
    }

    public string FolderPath { get; }

    public string ProjectRoot => _projectRoot;

    public string PathOf(string requirementId)
    {
        var id = RequireId(requirementId);
        return Path.Combine(FolderPath, id + ".json");
    }

    public string RelativePathOf(string requirementId) =>
        Path.GetRelativePath(_projectRoot, PathOf(requirementId)).Replace('\\', '/');

    public async Task<IReadOnlyList<ReqGenRecord>> ReadAsync(
        string requirementId,
        CancellationToken cancellationToken = default)
    {
        var path = PathOf(requirementId);
        if (!File.Exists(path))
        {
            return [];
        }

        var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(path, text);
    }

    public async Task<ReqGenRecord?> ReadLatestAsync(
        string requirementId,
        CancellationToken cancellationToken = default)
    {
        var records = await ReadAsync(requirementId, cancellationToken).ConfigureAwait(false);
        return records.Count == 0 ? null : records[^1];
    }

    /// <summary>Every requirement that has at least one record, keyed by identifier.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<ReqGenRecord>>> ReadAllAsync(
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, IReadOnlyList<ReqGenRecord>>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(FolderPath))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(FolderPath, "*.json", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            var records = Parse(file, text);
            if (records.Count == 0)
            {
                continue;
            }

            result[TraceIdentity.Normalize(records[0].RequirementId)] = records;
        }

        return result;
    }

    public async Task AppendAsync(ReqGenRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!string.Equals(record.Schema, ReqGenSchema.Current, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Records must use schema '{ReqGenSchema.Current}'.",
                nameof(record));
        }

        // The array is read, extended and rewritten as a whole, so two processes would lose a record.
        using var projectLock = await TraceProjectLock
            .AcquireAsync(_projectRoot, Environment.UserName, $"record {record.RequirementId}", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var path = PathOf(record.RequirementId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var records = File.Exists(path)
                ? Parse(path, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)).ToList()
                : [];
            records.Add(record);
            var json = JsonSerializer.Serialize(records, ReqGenJson.Options) + "\n";
            Directory.CreateDirectory(FolderPath);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, json, ReqGenJson.Utf8, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IReadOnlyList<ReqGenRecord> Parse(string path, string text)
    {
        List<ReqGenRecord?>? records;
        try
        {
            records = JsonSerializer.Deserialize<List<ReqGenRecord?>>(text, ReqGenJson.Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} is not a valid {ReqGenSchema.Current} record: {exception.Message}",
                exception);
        }

        if (records is null)
        {
            return [];
        }

        var result = new List<ReqGenRecord>(records.Count);
        foreach (var record in records)
        {
            if (record is null)
            {
                throw new InvalidDataException($"{Path.GetFileName(path)} contains an empty record.");
            }

            if (!string.Equals(record.Schema, ReqGenSchema.Current, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(path)} declares the unsupported schema '{record.Schema}'.");
            }

            result.Add(record);
        }

        return result;
    }

    private static string RequireId(string requirementId)
    {
        var id = TraceIdentity.Normalize(requirementId);
        if (!ReqGenValidator.IsValidId(id))
        {
            throw new ArgumentException($"'{requirementId}' is not a usable requirement identifier.", nameof(requirementId));
        }

        return id;
    }
}
