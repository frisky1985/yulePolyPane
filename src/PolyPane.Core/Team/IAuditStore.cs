namespace PolyPane.Core.Team;

/// <summary>
/// Cross-project audit storage. Append is idempotent per (project, time, action, target), so a
/// desktop can re-upload its newest lines without creating duplicates.
/// </summary>
public interface IAuditStore
{
    /// <summary>Returns how many lines were new.</summary>
    Task<int> AppendAsync(
        string projectId,
        IReadOnlyList<TeamAuditRecord> records,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamAuditRecord>> QueryAsync(
        string? projectId = null,
        string? action = null,
        DateTimeOffset? since = null,
        int max = 500,
        CancellationToken cancellationToken = default);
}

/// <summary>Used by tests and by <c>POLYPANE_TEAM_STORE=memory</c>, where no database exists.</summary>
public sealed class InMemoryAuditStore : IAuditStore
{
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly List<TeamAuditRecord> _records = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<int> AppendAsync(
        string projectId,
        IReadOnlyList<TeamAuditRecord> records,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(records);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var added = 0;
            foreach (var record in records)
            {
                var stored = record with { ProjectId = projectId };
                if (_keys.Add(Key(stored)))
                {
                    _records.Add(stored);
                    added++;
                }
            }

            return added;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TeamAuditRecord>> QueryAsync(
        string? projectId = null,
        string? action = null,
        DateTimeOffset? since = null,
        int max = 500,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _records
                .Where(record => string.IsNullOrEmpty(projectId) ||
                                 string.Equals(record.ProjectId, projectId, StringComparison.Ordinal))
                .Where(record => string.IsNullOrEmpty(action) ||
                                 string.Equals(record.Action, action, StringComparison.Ordinal))
                .Where(record => since is null || record.At >= since)
                .OrderByDescending(record => record.At)
                .ThenBy(record => record.ProjectId, StringComparer.Ordinal)
                .ThenBy(record => record.Action, StringComparer.Ordinal)
                .Take(max)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Key(TeamAuditRecord record) =>
        string.Join('|', record.ProjectId, record.At.UtcTicks.ToString(), record.Action, record.Target);
}
