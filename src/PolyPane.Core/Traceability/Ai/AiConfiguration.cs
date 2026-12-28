using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>OpenAI-compatible endpoint configured by one project.</summary>
public sealed record AiProjectConfig
{
    public string Provider { get; init; } = string.Empty;
    public string BaseUrl { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            uri.Query.Length > 0 ||
            uri.Fragment.Length > 0)
        {
            problems.Add($"The AI base URL '{BaseUrl}' must be an absolute http(s) URL without a query or fragment.");
        }

        if (string.IsNullOrWhiteSpace(Model))
        {
            problems.Add("The AI config has no model.");
        }

        return problems;
    }
}

public static class AiProjectConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string GetConfigPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "ai.json");

    /// <summary>Returns null when AI is not configured for this project.</summary>
    public static async Task<AiProjectConfig?> LoadAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var path = GetConfigPath(projectRoot);
        if (!File.Exists(path))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<AiProjectConfig>(json, SerializerOptions)
               ?? throw new JsonException("The AI config contains null instead of an object.");
    }
}

public static class AiEndpoints
{
    public static Uri ResolveChatCompletions(AiProjectConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var endpoint = config.BaseUrl.Trim().TrimEnd('/') + "/chat/completions";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"The AI base URL '{config.BaseUrl}' is not an absolute http(s) URL.");
        }

        return uri;
    }
}

public interface IAiKeyStore
{
    Task<string?> GetKeyAsync(CancellationToken cancellationToken = default);
    Task SetKeyAsync(string key, CancellationToken cancellationToken = default);
    Task RemoveKeyAsync(CancellationToken cancellationToken = default);
}

/// <summary>Reads the API key from <c>POLYPANE_AI_KEY</c>; writes are rejected.</summary>
public sealed class EnvironmentAiKeyStore : IAiKeyStore
{
    public const string VariableName = "POLYPANE_AI_KEY";

    public Task<string?> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        var key = Environment.GetEnvironmentVariable(VariableName)?.Trim();
        return Task.FromResult(string.IsNullOrWhiteSpace(key) ? null : key);
    }

    public Task SetKeyAsync(string key, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            $"{VariableName} is read-only for PolyPane. Set it in the environment before starting the app.");

    public Task RemoveKeyAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{VariableName} is read-only for PolyPane.");
}

/// <summary>
/// Plain-text key file under <c>.polypane/trace/ai-key</c>, created with mode 0600.
/// The environment variable is preferable because any process of the same user can read this file.
/// </summary>
public sealed class FileAiKeyStore : IAiKeyStore
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileAiKeyStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = GetPath(projectRoot);
    }

    public string FilePath { get; }

    public string? PermissionWarning { get; private set; }

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "ai-key");

    public async Task<string?> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            InspectPermissions();
            var key = (await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false)).Trim();
            return key.Length == 0 ? null : key;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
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
                    await stream.WriteAsync(
                        new UTF8Encoding(false).GetBytes(key.Trim()),
                        cancellationToken).ConfigureAwait(false);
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

    public async Task RemoveKeyAsync(CancellationToken cancellationToken = default)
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
                    $"The AI key file '{FilePath}' is readable by other users. Restrict it with: chmod 600 \"{FilePath}\".";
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

/// <summary>Reads the environment first and writes only to the file store.</summary>
public sealed class LayeredAiKeyStore : IAiKeyStore
{
    private readonly IReadOnlyList<IAiKeyStore> _stores;

    public LayeredAiKeyStore(params IAiKeyStore[] stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        if (stores.Length == 0)
        {
            throw new ArgumentException("At least one key store is required.", nameof(stores));
        }

        if (stores.Any(store => store is null))
        {
            throw new ArgumentException("Key stores cannot be null.", nameof(stores));
        }

        _stores = stores;
    }

    public async Task<string?> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        foreach (var store in _stores)
        {
            var key = await store.GetKeyAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(key))
            {
                return key;
            }
        }

        return null;
    }

    public Task SetKeyAsync(string key, CancellationToken cancellationToken = default) =>
        _stores[^1].SetKeyAsync(key, cancellationToken);

    public Task RemoveKeyAsync(CancellationToken cancellationToken = default) =>
        _stores[^1].RemoveKeyAsync(cancellationToken);
}

public static class AiKeyStores
{
    public static IAiKeyStore CreateForProject(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        return new LayeredAiKeyStore(
            new EnvironmentAiKeyStore(),
            new FileAiKeyStore(projectRoot));
    }
}
