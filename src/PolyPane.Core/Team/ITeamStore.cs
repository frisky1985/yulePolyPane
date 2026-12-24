namespace PolyPane.Core.Team;

/// <summary>
/// Read-only team storage: the desktop pushes a snapshot, the server keeps the newest one per
/// project. Implementations are expected to be safe for concurrent requests.
/// </summary>
public interface ITeamStore
{
    Task<TeamProjectSummary> UpsertAsync(TeamSnapshot snapshot, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamProjectSummary>> ListAsync(CancellationToken cancellationToken = default);

    Task<TeamSnapshot?> GetAsync(string projectId, CancellationToken cancellationToken = default);
}

/// <summary>Used by tests and by <c>POLYPANE_TEAM_STORE=memory</c>, where no database exists.</summary>
public sealed class InMemoryTeamStore : ITeamStore
{
    private readonly Dictionary<string, TeamSnapshot> _snapshots = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<TeamProjectSummary> UpsertAsync(
        TeamSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _snapshots[snapshot.ProjectId] = snapshot;
            return TeamProjectSummary.From(snapshot);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TeamProjectSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _snapshots.Values
                .OrderByDescending(snapshot => snapshot.PushedAt)
                .ThenBy(snapshot => snapshot.ProjectId, StringComparer.Ordinal)
                .Select(TeamProjectSummary.From)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TeamSnapshot?> GetAsync(string projectId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _snapshots.TryGetValue(projectId, out var snapshot) ? snapshot : null;
        }
        finally
        {
            _gate.Release();
        }
    }
}
