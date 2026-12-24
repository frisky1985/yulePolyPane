using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed record GitLabReconciliationEntry(string ItemId, string Difference, string Detail);

/// <summary>
/// Facts, not verdicts: which mapped issues are absent from the merged graph, which local
/// items of a bound kind have no issue, and which issues changed since the last sync.
/// Gaps stay the job of the existing trace rules.
/// </summary>
public sealed record GitLabReconciliation(
    IReadOnlyList<GitLabReconciliationEntry> MissingLocally,
    IReadOnlyList<GitLabReconciliationEntry> MissingRemotely,
    IReadOnlyList<GitLabReconciliationEntry> Drifted)
{
    public bool IsEmpty => MissingLocally.Count == 0 && MissingRemotely.Count == 0 && Drifted.Count == 0;
}

public sealed record GitLabReconciliationReport(
    DateTimeOffset GeneratedAt,
    GitLabReconciliation Reconciliation);

public static class GitLabReconciler
{
    public static GitLabReconciliation Reconcile(
        TraceGraph local,
        IReadOnlyList<GitLabIssueRecord> previous,
        IReadOnlyList<GitLabIssueRecord> current,
        IReadOnlySet<TraceNodeKind> boundKinds)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(boundKinds);

        var localKeys = new HashSet<string>(
            local.Nodes.Select(node => TraceIdentity.CreateKey(node.Id)),
            StringComparer.Ordinal);
        var remoteKeys = new HashSet<string>(
            current
                .Where(record => record.ItemId.Length > 0)
                .Select(record => TraceIdentity.CreateKey(record.ItemId)),
            StringComparer.Ordinal);

        var missingLocally = new List<GitLabReconciliationEntry>();
        var missingRemotely = new List<GitLabReconciliationEntry>();
        var drifted = new List<GitLabReconciliationEntry>();

        foreach (var record in current)
        {
            if (record.ItemId.Length == 0)
            {
                continue;
            }

            if (!localKeys.Contains(TraceIdentity.CreateKey(record.ItemId)))
            {
                missingLocally.Add(new GitLabReconciliationEntry(
                    record.ItemId,
                    "only-remote",
                    $"GitLab issue #{record.Iid} has no matching item in the merged graph."));
            }
        }

        foreach (var node in local.Nodes)
        {
            if (boundKinds.Contains(node.Kind) && !remoteKeys.Contains(TraceIdentity.CreateKey(node.Id)))
            {
                missingRemotely.Add(new GitLabReconciliationEntry(
                    node.Id,
                    "only-local",
                    $"Present locally at {node.Source.DisplayName}; no mapped GitLab issue provides it."));
            }
        }

        var previousByIid = previous.ToDictionary(record => record.Iid);
        foreach (var record in current)
        {
            if (record.ItemId.Length == 0 ||
                !previousByIid.TryGetValue(record.Iid, out var before) ||
                string.Equals(before.Fingerprint, record.Fingerprint, StringComparison.Ordinal))
            {
                continue;
            }

            drifted.Add(new GitLabReconciliationEntry(
                record.ItemId,
                "drifted",
                $"GitLab issue #{record.Iid} changed since the last sync."));
        }

        return new GitLabReconciliation(Sort(missingLocally), Sort(missingRemotely), Sort(drifted));
    }

    private static IReadOnlyList<GitLabReconciliationEntry> Sort(List<GitLabReconciliationEntry> entries) =>
        [.. entries.OrderBy(entry => entry.ItemId, StringComparer.Ordinal)];
}

public static class GitLabReconciliationStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "gitlab-recon.json");

    public static async Task SaveAsync(
        string path,
        GitLabReconciliationReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"gitlab-recon.json.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(report, SerializerOptions);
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

    public static async Task<GitLabReconciliationReport?> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<GitLabReconciliationReport>(json, SerializerOptions);
    }
}
