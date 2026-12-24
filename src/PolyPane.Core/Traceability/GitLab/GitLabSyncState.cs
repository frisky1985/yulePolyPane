using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// One issue as last seen: its content fingerprint, the raw payload needed to rebuild
/// the graph, the links read for it and the declaration mapped from it. Everything here
/// is derived and deletable.
/// </summary>
public sealed record GitLabIssueRecord
{
    public long Iid { get; init; }
    public string ItemId { get; init; } = string.Empty;
    public string Fingerprint { get; init; } = string.Empty;
    public JsonElement Issue { get; init; }
    public IReadOnlyList<JsonElement> Links { get; init; } = [];
    public TraceDeclaration? Declaration { get; init; }
    public DateTimeOffset LastSeenAt { get; init; }
}

internal sealed record GitLabSyncStateDocument
{
    public int Version { get; init; } = GitLabSyncState.CurrentVersion;
    public string Project { get; init; } = string.Empty;
    public DateTimeOffset? LastSyncAt { get; init; }
    public IReadOnlyList<GitLabIssueRecord> Issues { get; init; } = [];
    public IReadOnlyList<GitLabMergeRequestRecord> MergeRequests { get; init; } = [];
}

/// <summary>
/// Snapshot of the last GitLab sync under <c>.polypane/trace/gitlab-state.json</c>.
/// It keeps the whole issue set, not just the issues a delta returned, so an incremental
/// run still rebuilds the complete graph. Deleting the file only costs one full read.
/// </summary>
public sealed class GitLabSyncState
{
    public const int CurrentVersion = 1;
    private const string FileName = "gitlab-state.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Dictionary<long, GitLabIssueRecord> _issues = [];
    private List<GitLabMergeRequestRecord> _mergeRequests = [];

    /// <summary>A corrupted snapshot is ignored rather than fatal; the message explains why.</summary>
    public string? LoadProblem { get; private set; }

    public string Project { get; private set; } = string.Empty;

    public DateTimeOffset? LastSyncAt { get; private set; }

    public IReadOnlyList<GitLabIssueRecord> Issues => [.. _issues.Values.OrderBy(record => record.Iid)];

    public IReadOnlyList<GitLabMergeRequestRecord> MergeRequests =>
        [.. _mergeRequests.OrderBy(record => record.Iid)];

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        FileName);

    /// <summary>
    /// Fingerprint of an issue: the raw payload plus the binding that decides how it is
    /// mapped, so a config change invalidates the snapshot without touching the data.
    /// </summary>
    public static string ComputeFingerprint(GitLabProjectConfig config, JsonElement issue)
    {
        ArgumentNullException.ThrowIfNull(config);
        var raw = issue.ValueKind == JsonValueKind.Undefined ? "{}" : issue.GetRawText();
        var payload = Signature(config) + "\n" + raw;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    public static async Task<GitLabSyncState> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var state = new GitLabSyncState();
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

            var document = JsonSerializer.Deserialize<GitLabSyncStateDocument>(json, SerializerOptions);
            if (document is null)
            {
                return state;
            }

            state.Project = document.Project;
            state.LastSyncAt = document.LastSyncAt;
            foreach (var record in document.Issues)
            {
                if (record is not null && record.Iid > 0)
                {
                    state._issues[record.Iid] = record;
                }
            }

            state._mergeRequests = [.. document.MergeRequests.Where(record => record is not null && record.Iid > 0)];
        }
        catch (JsonException exception)
        {
            state._issues.Clear();
            state._mergeRequests = [];
            state.LoadProblem = $"The GitLab sync snapshot was ignored because it is not readable: {exception.Message}";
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
            var document = new GitLabSyncStateDocument
            {
                Version = CurrentVersion,
                Project = Project,
                LastSyncAt = LastSyncAt,
                Issues = Issues,
                MergeRequests = MergeRequests
            };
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

    public GitLabIssueRecord? Find(long iid) => _issues.TryGetValue(iid, out var record) ? record : null;

    /// <summary>Starts a new snapshot for a different project.</summary>
    public void Rebind(string project)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        if (string.Equals(Project, project, StringComparison.Ordinal))
        {
            Project = project;
            return;
        }

        Project = project;
        _issues.Clear();
        _mergeRequests = [];
        LastSyncAt = null;
    }

    public void Upsert(GitLabIssueRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _issues[record.Iid] = record;
    }

    public void ReplaceMergeRequests(IReadOnlyList<GitLabMergeRequestRecord> mergeRequests)
    {
        ArgumentNullException.ThrowIfNull(mergeRequests);
        _mergeRequests = [.. mergeRequests];
    }

    public void Touch(DateTimeOffset at) => LastSyncAt = at;

    public void Clear()
    {
        _issues.Clear();
        _mergeRequests = [];
        LastSyncAt = null;
        LoadProblem = null;
    }

    public TraceDeclaration? TryReuse(long iid, string fingerprint)
    {
        if (_issues.TryGetValue(iid, out var existing) &&
            existing.Declaration is not null &&
            string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return existing.Declaration;
        }

        return null;
    }

    public void StoreDeclaration(long iid, TraceDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        if (_issues.TryGetValue(iid, out var existing))
        {
            _issues[iid] = existing with { Declaration = declaration };
        }
    }

    private static string Signature(GitLabProjectConfig config) => string.Join(
        '|',
        config.Project,
        config.IdLabelPrefix,
        string.Join(',', config.Kinds.Select(kind => $"{kind.Label}={kind.Kind}")),
        string.Join(
            ',',
            config.AttributeLabels
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}:{pair.Value}")),
        string.Join(',', config.Links.Select(link => $"{link.Type}={link.Relation}")));
}
