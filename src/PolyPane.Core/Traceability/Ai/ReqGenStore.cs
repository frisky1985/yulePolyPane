using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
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
        Path.GetRelativePath(_projectRoot, DirectoryOf(requirementId)).Replace('\\', '/');

    /// <summary>Folder that holds one file per decision for this requirement.</summary>
    public string DirectoryOf(string requirementId) =>
        Path.Combine(FolderPath, RequireId(requirementId));

    /// <summary>
    /// Every record for one requirement, oldest first. Files under the requirement folder come after
    /// the legacy array file, which is why an upgraded project keeps its history in order.
    /// </summary>
    public async Task<IReadOnlyList<ReqGenRecord>> ReadAsync(
        string requirementId,
        CancellationToken cancellationToken = default)
    {
        var id = RequireId(requirementId);
        var records = new List<ReqGenRecord>();
        var legacy = PathOf(id);
        if (File.Exists(legacy))
        {
            records.AddRange(Parse(legacy, await File.ReadAllTextAsync(legacy, cancellationToken).ConfigureAwait(false)));
        }

        var directory = DirectoryOf(id);
        if (!Directory.Exists(directory))
        {
            return records;
        }

        foreach (var file in Directory
                     .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(item => Path.GetFileName(item), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text;
            try
            {
                text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw new InvalidDataException($"{Path.GetFileName(file)} cannot be read: {exception.Message}", exception);
            }

            ReqGenRecord? record;
            try
            {
                record = JsonSerializer.Deserialize<ReqGenRecord>(text, ReqGenJson.Options);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(file)} is not a valid {ReqGenSchema.Current} record: {exception.Message}",
                    exception);
            }

            switch (record)
            {
                case null:
                    throw new InvalidDataException($"{Path.GetFileName(file)} contains an empty record.");
                case { } value when !string.Equals(value.Schema, ReqGenSchema.Current, StringComparison.Ordinal):
                    throw new InvalidDataException(
                        $"{Path.GetFileName(file)} declares the unsupported schema '{value.Schema}'.");
                case { } value:
                    records.Add(value);
                    break;
            }
        }

        return records;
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

        // One folder per requirement, one file per decision. The sessions folder lives here too and is
        // not evidence, so it is skipped instead of being parsed as records.
        foreach (var directory in Directory.EnumerateDirectories(FolderPath, "*", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetFileName(directory), ReqGenSessionStore.FolderName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var records = await ReadAsync(Path.GetFileName(directory), cancellationToken).ConfigureAwait(false);
            if (records.Count == 0)
            {
                continue;
            }

            var id = TraceIdentity.Normalize(records[^1].RequirementId);
            result[id] = result.TryGetValue(id, out var legacy) ? [.. legacy, .. records] : records;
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

        // One file per decision. Nothing is rewritten, so a second writer — another process, another
        // machine, or a Git merge — can only add files, never truncate someone else's decision.
        var directory = DirectoryOf(record.RequirementId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(directory);
            var position = (await ReadAsync(record.RequirementId, cancellationToken).ConfigureAwait(false)).Count + 1;
            var path = Path.Combine(directory, FileNameOf(record, position));
            var temporary = path + ".tmp";
            await File
                .WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(record, ReqGenJson.Options) + "\n",
                    ReqGenJson.Utf8,
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A position prefix keeps the directory listing in decision order; the timestamp, decision and
    /// fingerprint after it keep two different decisions taken in the same instant in separate files
    /// instead of letting one overwrite the other.
    /// </summary>
    private static string FileNameOf(ReqGenRecord record, int position)
    {
        var last = record.Decisions.Count > 0 ? record.Decisions[^1] : null;
        var at = last?.At ?? record.ConfirmedAt;
        var stamp = DateTimeOffset.TryParse(
            at,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture)
            : "00000000T0000000000000Z";
        var decision = string.IsNullOrWhiteSpace(last?.Decision) ? "unknown" : last.Decision;
        var fingerprint = TraceBaselineHasher.ComputeSha256(
            Encoding.UTF8.GetBytes(
                $"{decision}|{last?.By}|{at}|{record.ContentHash}|{record.DocumentHash}"));
        return $"{position:D4}-{stamp}-{decision}-{fingerprint[..8]}.json";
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
