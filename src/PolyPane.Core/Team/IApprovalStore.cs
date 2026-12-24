namespace PolyPane.Core.Team;

/// <summary>
/// Storage for approval requests. Updates are compare-and-swap on the current state so two
/// reviewers cannot both decide the same request.
/// </summary>
public interface IApprovalStore
{
    Task<ApprovalRequest> AddAsync(ApprovalRequest request, CancellationToken cancellationToken = default);

    Task<ApprovalRequest?> GetAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the stored request only when it is still in <paramref name="expectedState"/>;
    /// returns false when another caller moved it first.
    /// </summary>
    Task<bool> TryUpdateAsync(
        ApprovalRequest request,
        ApprovalState expectedState,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ApprovalRequest>> ListAsync(
        string? projectId = null,
        ApprovalState? state = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Used by tests and by <c>POLYPANE_TEAM_STORE=memory</c>, where no database exists.</summary>
public sealed class InMemoryApprovalStore : IApprovalStore
{
    private readonly Dictionary<string, ApprovalRequest> _requests = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ApprovalRequest> AddAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _requests[request.Id] = request;
            return request;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalRequest?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _requests.TryGetValue(id, out var request) ? request : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> TryUpdateAsync(
        ApprovalRequest request,
        ApprovalState expectedState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_requests.TryGetValue(request.Id, out var stored) || stored.State != expectedState)
            {
                return false;
            }

            _requests[request.Id] = request;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ApprovalRequest>> ListAsync(
        string? projectId = null,
        ApprovalState? state = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _requests.Values
                .Where(request => string.IsNullOrEmpty(projectId) ||
                                  string.Equals(request.ProjectId, projectId, StringComparison.Ordinal))
                .Where(request => state is null || request.State == state)
                .OrderByDescending(request => request.SubmittedAt)
                .ThenBy(request => request.Id, StringComparer.Ordinal)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }
}
