using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record FeishuReconciliationEntry(string ItemId, string TableId, string Difference, string Detail);

/// <summary>
/// Facts, not verdicts: which remote records are absent from the merged graph, which
/// local items of a bound kind are absent remotely, and which records changed since the
/// last sync. Gaps stay the job of the existing trace rules.
/// </summary>
public sealed record FeishuReconciliation(
    IReadOnlyList<FeishuReconciliationEntry> MissingLocally,
    IReadOnlyList<FeishuReconciliationEntry> MissingRemotely,
    IReadOnlyList<FeishuReconciliationEntry> Drifted)
{
    public bool IsEmpty => MissingLocally.Count == 0 && MissingRemotely.Count == 0 && Drifted.Count == 0;
}

public sealed record FeishuReconciliationReport(
    DateTimeOffset GeneratedAt,
    FeishuReconciliation Reconciliation);

public static class FeishuReconciler
{
    public static FeishuReconciliation Reconcile(
        TraceGraph local,
        FeishuSyncState state,
        FeishuFetchResult fetch)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(fetch);

        var localKeys = new HashSet<string>(
            local.Nodes.Select(node => TraceIdentity.CreateKey(node.Id)),
            StringComparer.Ordinal);
        var missingLocally = new List<FeishuReconciliationEntry>();
        var missingRemotely = new List<FeishuReconciliationEntry>();
        var drifted = new List<FeishuReconciliationEntry>();

        foreach (var table in fetch.Tables.Where(table => table.Failure is null))
        {
            var binding = table.Binding;
            var remoteKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in table.Records)
            {
                var rawId = FeishuRecordMapper.ReadText(record.Fields, binding.BusinessIdField);
                if (string.IsNullOrWhiteSpace(rawId))
                {
                    continue;
                }

                var id = TraceIdentity.Normalize(rawId);
                var key = TraceIdentity.CreateKey(id);
                remoteKeys.Add(key);
                if (!localKeys.Contains(key))
                {
                    missingLocally.Add(new FeishuReconciliationEntry(
                        id,
                        binding.TableId,
                        "only-remote",
                        $"Record '{record.RecordId}' is in table '{binding.TableId}' but no item '{id}' is in the merged graph."));
                }

                var previous = state.Find(binding.AppToken, binding.TableId, record.RecordId);
                if (previous is null)
                {
                    continue;
                }

                var fingerprint = FeishuSyncState.ComputeFingerprint(binding, record.Fields);
                if (string.Equals(previous.FieldsSha256, fingerprint, StringComparison.Ordinal))
                {
                    continue;
                }

                drifted.Add(new FeishuReconciliationEntry(
                    id,
                    binding.TableId,
                    "drifted",
                    DescribeDrift(previous, record.Fields)));
            }

            foreach (var node in local.Nodes)
            {
                if (node.Kind != binding.Kind || remoteKeys.Contains(TraceIdentity.CreateKey(node.Id)))
                {
                    continue;
                }

                missingRemotely.Add(new FeishuReconciliationEntry(
                    node.Id,
                    binding.TableId,
                    "only-local",
                    $"Present locally at {node.Source.DisplayName}; table '{binding.TableId}' has no record for it."));
            }
        }

        return new FeishuReconciliation(
            Sort(missingLocally),
            Sort(missingRemotely),
            Sort(drifted));
    }

    private static IReadOnlyList<FeishuReconciliationEntry> Sort(List<FeishuReconciliationEntry> entries) =>
        [.. entries
            .OrderBy(entry => entry.TableId, StringComparer.Ordinal)
            .ThenBy(entry => entry.ItemId, StringComparer.Ordinal)];

    private static string DescribeDrift(FeishuSyncRecord previous, JsonElement fields)
    {
        if (previous.FieldHashes.Count == 0)
        {
            return "The record content changed since the last sync.";
        }

        var current = FeishuSyncState.ComputeFieldHashes(fields);
        var changed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var pair in current)
        {
            if (!previous.FieldHashes.TryGetValue(pair.Key, out var hash) ||
                !string.Equals(hash, pair.Value, StringComparison.Ordinal))
            {
                changed.Add(pair.Key);
            }
        }

        foreach (var name in previous.FieldHashes.Keys)
        {
            if (!current.ContainsKey(name))
            {
                changed.Add(name);
            }
        }

        return changed.Count == 0
            ? "The table binding changed, so the record was mapped again."
            : $"Changed fields: {string.Join(", ", changed)}.";
    }
}

public static class FeishuReconciliationStore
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
        "feishu-recon.json");

    public static async Task SaveAsync(
        string path,
        FeishuReconciliationReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"feishu-recon.json.{Guid.NewGuid():N}.tmp");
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

    public static async Task<FeishuReconciliationReport?> LoadAsync(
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
            : JsonSerializer.Deserialize<FeishuReconciliationReport>(json, SerializerOptions);
    }
}
