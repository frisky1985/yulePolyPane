using System.Collections.Concurrent;

namespace PolyPane.Core.Traceability;

/// <summary>Which slot a key belongs to.</summary>
public enum AiKeyScope
{
    /// <summary>Only this project; the default.</summary>
    Project,

    /// <summary>One key for every project on this machine, chosen explicitly by the user.</summary>
    Shared,

    /// <summary>Never written anywhere; lost when the process exits.</summary>
    Session
}

public static class AiKeySlots
{
    /// <summary>Reserved slot for the cross-project key.</summary>
    public const string Shared = "*";
}

/// <summary>A store that can also say where its key lives and write to a chosen slot.</summary>
public interface IAiKeyScopeStore : IAiKeyStore
{
    Task SetKeyAsync(string key, AiKeyScope scope, CancellationToken cancellationToken = default);

    /// <summary>Null when nothing is stored; otherwise the slot that answered.</summary>
    Task<AiKeyScope?> GetScopeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Holds a key for the lifetime of the process only. The backing dictionary is static because
/// the store is created per call, while "this session" means the whole process: choosing this
/// scope is the answer to "do not write my key to disk".
/// </summary>
public sealed class SessionAiKeyStore : IAiKeyScopeStore
{
    private static readonly ConcurrentDictionary<string, string> Keys = new(StringComparer.Ordinal);

    private readonly string _projectKey;

    public SessionAiKeyStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectKey = Path.GetFullPath(projectRoot);
    }

    public static void Clear() => Keys.Clear();

    public Task<string?> GetKeyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Keys.TryGetValue(_projectKey, out var key) && key.Length > 0 ? key : null);

    public Task SetKeyAsync(string key, CancellationToken cancellationToken = default) =>
        SetKeyAsync(key, AiKeyScope.Session, cancellationToken);

    public Task SetKeyAsync(string key, AiKeyScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (scope != AiKeyScope.Session)
        {
            throw new InvalidOperationException(
                "The in-memory key store only accepts session-scoped keys; use the persisted store for other scopes.");
        }

        Keys[_projectKey] = key.Trim();
        return Task.CompletedTask;
    }

    public Task RemoveKeyAsync(CancellationToken cancellationToken = default)
    {
        Keys.TryRemove(_projectKey, out _);
        return Task.CompletedTask;
    }

    public Task<AiKeyScope?> GetScopeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<AiKeyScope?>(
            Keys.TryGetValue(_projectKey, out var key) && key.Length > 0 ? AiKeyScope.Session : null);
}
