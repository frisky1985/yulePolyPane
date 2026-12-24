using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record GitLabLabelKind
{
    public required string Label { get; init; }
    public required TraceNodeKind Kind { get; init; }
}

public sealed record GitLabLinkRule
{
    public required string Type { get; init; }
    public required TraceRelationKind Relation { get; init; }
}

/// <summary>
/// Project binding for the read-only GitLab connector. Identity comes from a label
/// (<c>poly:SYS-001</c>), the node kind from a label mapping, and nothing is guessed
/// from the issue number.
/// </summary>
public sealed record GitLabProjectConfig
{
    public const string DefaultIdLabelPrefix = "poly:";

    public string BaseUrl { get; init; } = "https://gitlab.com";
    public string Project { get; init; } = string.Empty;
    public string IdLabelPrefix { get; init; } = DefaultIdLabelPrefix;
    public IReadOnlyList<GitLabLabelKind> Kinds { get; init; } = [];
    public IReadOnlyDictionary<string, string> AttributeLabels { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyList<GitLabLinkRule> Links { get; init; } = [];
    public bool IncludeMergeRequests { get; init; } = true;
    public bool OnlyMergedMergeRequests { get; init; } = true;
    public bool IncludeCommits { get; init; }
    public string CodeUnitPrefix { get; init; } = "GL-MR-";
    public string CommitPrefix { get; init; } = "GL-C-";
    public int MaxLinkRequests { get; init; } = 1000;

    public IReadOnlySet<TraceNodeKind> BoundKinds =>
        Kinds.Select(kind => kind.Kind).ToHashSet();

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            problems.Add($"The GitLab base URL '{BaseUrl}' is not an absolute http(s) URL.");
        }

        if (string.IsNullOrWhiteSpace(Project))
        {
            problems.Add("The GitLab config has no project.");
        }
        else if (Project.Contains('?', StringComparison.Ordinal) || Project.Contains('#', StringComparison.Ordinal))
        {
            problems.Add($"The GitLab project '{Project}' must be a path or numeric id without a query string.");
        }

        if (string.IsNullOrWhiteSpace(IdLabelPrefix))
        {
            problems.Add("The GitLab config has no identity label prefix.");
        }

        if (Kinds.Count == 0)
        {
            problems.Add("The GitLab config maps no label to an item kind.");
        }

        foreach (var mapping in Kinds)
        {
            if (string.IsNullOrWhiteSpace(mapping.Label))
            {
                problems.Add("The GitLab config maps an empty label to a kind.");
            }
        }

        return problems;
    }
}

public static class GitLabProjectConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetConfigPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "gitlab.json");

    public static async Task<GitLabProjectConfig> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<GitLabProjectConfig>(json, SerializerOptions)
               ?? throw new JsonException("The GitLab config contains null instead of an object.");
    }

    public static async Task SaveAsync(
        string path,
        GitLabProjectConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"gitlab.json.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(config, SerializerOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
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

public interface IGitLabTokenStore
{
    Task<string?> GetTokenAsync(CancellationToken cancellationToken = default);
    Task SetTokenAsync(string token, CancellationToken cancellationToken = default);
    Task RemoveTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>Reads the token from <c>POLYPANE_GITLAB_TOKEN</c>; writes are rejected.</summary>
public sealed class EnvironmentGitLabTokenStore : IGitLabTokenStore
{
    public const string VariableName = "POLYPANE_GITLAB_TOKEN";

    public Task<string?> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        var token = Environment.GetEnvironmentVariable(VariableName)?.Trim();
        return Task.FromResult(string.IsNullOrWhiteSpace(token) ? null : token);
    }

    public Task SetTokenAsync(string token, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            $"{VariableName} is read-only for PolyPane. Set it in the environment before starting the app.");

    public Task RemoveTokenAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{VariableName} is read-only for PolyPane.");
}

/// <summary>
/// Plain-text token file under <c>.polypane/trace/gitlab-token</c>, created with mode
/// 0600. Any process of the same user can read it, so the environment variable is
/// preferable when available.
/// </summary>
public sealed class FileGitLabTokenStore : IGitLabTokenStore
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileGitLabTokenStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "gitlab-token");
    }

    public string FilePath { get; }

    /// <summary>Explains permissions that let other users read the file; set at most once.</summary>
    public string? PermissionWarning { get; private set; }

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "gitlab-token");

    public async Task<string?> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            InspectPermissions();
            var token = (await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false)).Trim();
            return token.Length == 0 ? null : token;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(directory);
            var temporaryPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = OwnerOnly;
                }

                await using (var stream = new FileStream(temporaryPath, options))
                {
                    await stream
                        .WriteAsync(new UTF8Encoding(false).GetBytes(token.Trim()), cancellationToken)
                        .ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                File.Move(temporaryPath, FilePath, overwrite: true);
            }
            finally
            {
                TryDelete(temporaryPath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveTokenAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void InspectPermissions()
    {
        if (OperatingSystem.IsWindows() || PermissionWarning is not null)
        {
            return;
        }

        try
        {
            if ((File.GetUnixFileMode(FilePath) & GroupOrOther) != 0)
            {
                PermissionWarning =
                    $"The GitLab token file '{FilePath}' is readable by other users. Restrict it with: chmod 600 \"{FilePath}\".";
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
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

/// <summary>Reads from the first store that has a token and writes to the last one.</summary>
public sealed class LayeredGitLabTokenStore : IGitLabTokenStore
{
    private readonly IReadOnlyList<IGitLabTokenStore> _stores;

    public LayeredGitLabTokenStore(params IGitLabTokenStore[] stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        if (stores.Length == 0)
        {
            throw new ArgumentException("At least one token store is required.", nameof(stores));
        }

        if (stores.Any(store => store is null))
        {
            throw new ArgumentException("Token stores cannot be null.", nameof(stores));
        }

        _stores = stores;
    }

    public async Task<string?> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        foreach (var store in _stores)
        {
            var token = await store.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(token))
            {
                return token;
            }
        }

        return null;
    }

    public Task SetTokenAsync(string token, CancellationToken cancellationToken = default) =>
        _stores[^1].SetTokenAsync(token, cancellationToken);

    public Task RemoveTokenAsync(CancellationToken cancellationToken = default) =>
        _stores[^1].RemoveTokenAsync(cancellationToken);
}

/// <summary>
/// Chooses where the GitLab token lives: the environment variable first, the 0600 token
/// file second. There is no OS keychain path because the token is a single shared value,
/// not a per-tenant secret.
/// </summary>
public static class GitLabTokenStores
{
    public static IGitLabTokenStore CreateForProject(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        return new LayeredGitLabTokenStore(
            new EnvironmentGitLabTokenStore(),
            new FileGitLabTokenStore(projectRoot));
    }
}

public sealed class InMemoryGitLabTokenStore : IGitLabTokenStore
{
    private string? _token;

    public InMemoryGitLabTokenStore(string? token = null) => _token = token;

    public Task<string?> GetTokenAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_token);

    public Task SetTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        _token = token;
        return Task.CompletedTask;
    }

    public Task RemoveTokenAsync(CancellationToken cancellationToken = default)
    {
        _token = null;
        return Task.CompletedTask;
    }
}

/// <summary>Normalizes the configured instance URL into the API root.</summary>
public static class GitLabEndpoints
{
    public static Uri ResolveRoot(GitLabProjectConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!Uri.TryCreate(config.BaseUrl.TrimEnd('/') + "/api/v4/", UriKind.Absolute, out var root) ||
            (root.Scheme != Uri.UriSchemeHttps && root.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"The GitLab base URL '{config.BaseUrl}' is not an absolute http(s) URL.");
        }

        return root;
    }

    /// <summary>Escapes a project path or id for use as a single URL segment.</summary>
    public static string ProjectSegment(string project) => Uri.EscapeDataString(project);
}
