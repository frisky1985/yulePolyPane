using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record FeishuLinkField
{
    public required TraceRelationKind Relation { get; init; }
    public required string Field { get; init; }
}

public sealed record FeishuTableBinding
{
    public required string AppToken { get; init; }
    public required string TableId { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public required string BusinessIdField { get; init; }
    public string? TitleField { get; init; }
    public string? ProcessesField { get; init; }
    public IReadOnlyList<FeishuLinkField> LinkFields { get; init; } = [];

    /// <summary>
    /// Item attribute name (for example <c>owner</c>) to Bitable field name. Only the
    /// declared attributes are read, so a table layout change cannot silently add data.
    /// </summary>
    public IReadOnlyDictionary<string, string> AttributeFields { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

public sealed record FeishuDocumentBinding
{
    public required string Token { get; init; }
    public string? Title { get; init; }
}

public sealed record FeishuProjectConfig
{
    public string AppId { get; init; } = string.Empty;
    public IReadOnlyList<FeishuTableBinding> Tables { get; init; } = [];
    public IReadOnlyList<FeishuDocumentBinding> Documents { get; init; } = [];
}

public static class FeishuProjectConfigStore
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
        "feishu.json");

    public static async Task<FeishuProjectConfig> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<FeishuProjectConfig>(json, SerializerOptions)
               ?? throw new JsonException("The Feishu config contains null instead of an object.");
    }

    public static async Task SaveAsync(
        string path,
        FeishuProjectConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"feishu.json.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(config, SerializerOptions);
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
}

public interface IFeishuSecretStore
{
    Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default);
    Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default);
    Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stores app secrets outside the project directory: a DPAPI-protected file in the
/// user profile. Secrets never enter the repository, logs or exported evidence.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiFeishuSecretStore : IFeishuSecretStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DpapiFeishuSecretStore()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PolyPane",
            "secrets");
        _path = Path.Combine(directory, "feishu.bin");
    }

    public async Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = await ReadAsync(cancellationToken).ConfigureAwait(false);
            return secrets.TryGetValue(appId, out var secret) ? secret : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = await ReadAsync(cancellationToken).ConfigureAwait(false);
            secrets[appId] = secret;
            await WriteAsync(secrets, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = await ReadAsync(cancellationToken).ConfigureAwait(false);
            if (secrets.Remove(appId))
            {
                await WriteAsync(secrets, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var protectedBytes = await File.ReadAllBytesAsync(_path, cancellationToken).ConfigureAwait(false);
        var plainBytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
        var json = Encoding.UTF8.GetString(plainBytes);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
               ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private async Task WriteAsync(Dictionary<string, string> secrets, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(secrets);
        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(json),
            null,
            DataProtectionScope.CurrentUser);
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, protectedBytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, _path, overwrite: true);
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

    private static void EnsureSupported()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Feishu app secrets are only stored through Windows DPAPI. Configure the secret on Windows.");
        }
    }
}

/// <summary>
/// Reads the app secret from <c>POLYPANE_FEISHU_SECRET</c>. Meant for CI and containers;
/// writes are rejected because a process cannot change the environment of the next run.
/// </summary>
public sealed class EnvironmentFeishuSecretStore : IFeishuSecretStore
{
    public const string VariableName = "POLYPANE_FEISHU_SECRET";

    public Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        var secret = Environment.GetEnvironmentVariable(VariableName);
        return Task.FromResult(string.IsNullOrWhiteSpace(secret) ? null : secret);
    }

    public Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            $"{VariableName} is read-only for PolyPane. Set it in the environment before starting the app.");

    public Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{VariableName} is read-only for PolyPane.");
}

/// <summary>
/// Plain-text secret file under <c>.polypane/trace/feishu-secret</c>, created with mode
/// 0600. It keeps non-Windows projects usable, but any process of the same user can read
/// it, so DPAPI or the environment variable is preferable when available.
/// </summary>
public sealed class FileFeishuSecretStore : IFeishuSecretStore
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileFeishuSecretStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = GetPath(projectRoot);
    }

    public string FilePath { get; }

    /// <summary>Explains permissions that let other users read the file; set at most once.</summary>
    public string? PermissionWarning { get; private set; }

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "feishu-secret");

    public async Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = await ReadAsync(cancellationToken).ConfigureAwait(false);
            return secrets.TryGetValue(appId, out var secret) ? secret : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = await ReadAsync(cancellationToken).ConfigureAwait(false);
            secrets[appId] = secret;
            await WriteAsync(secrets, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = await ReadAsync(cancellationToken).ConfigureAwait(false);
            if (!secrets.Remove(appId))
            {
                return;
            }

            if (secrets.Count == 0 && File.Exists(FilePath))
            {
                File.Delete(FilePath);
                return;
            }

            await WriteAsync(secrets, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        InspectPermissions();
        var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<Dictionary<string, string>>(json)
              ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private async Task WriteAsync(Dictionary<string, string> secrets, CancellationToken cancellationToken)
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

            var json = JsonSerializer.Serialize(secrets);
            await using (var stream = new FileStream(temporaryPath, options))
            {
                await stream
                    .WriteAsync(new UTF8Encoding(false).GetBytes(json), cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, FilePath, overwrite: true);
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
                    $"The Feishu secret file '{FilePath}' is readable by other users. Restrict it with: chmod 600 \"{FilePath}\".";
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

/// <summary>Reads from the first store that has a secret and writes only to the last one.</summary>
public sealed class LayeredFeishuSecretStore : IFeishuSecretStore
{
    private readonly IReadOnlyList<IFeishuSecretStore> _stores;

    public LayeredFeishuSecretStore(params IFeishuSecretStore[] stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        if (stores.Length == 0)
        {
            throw new ArgumentException("At least one secret store is required.", nameof(stores));
        }

        if (stores.Any(store => store is null))
        {
            throw new ArgumentException("Secret stores cannot be null.", nameof(stores));
        }

        _stores = stores;
    }

    public async Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        foreach (var store in _stores)
        {
            var secret = await store.GetSecretAsync(appId, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(secret))
            {
                return secret;
            }
        }

        return null;
    }

    public Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default) =>
        _stores[^1].SetSecretAsync(appId, secret, cancellationToken);

    public Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default) =>
        _stores[^1].RemoveSecretAsync(appId, cancellationToken);
}

/// <summary>
/// Chooses where Feishu app secrets live: DPAPI on Windows, otherwise the environment
/// variable first and the 0600 secret file second.
/// </summary>
public static class FeishuSecretStores
{
    public static IFeishuSecretStore CreateForProject(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        return OperatingSystem.IsWindows()
            ? new DpapiFeishuSecretStore()
            : new LayeredFeishuSecretStore(
                new EnvironmentFeishuSecretStore(),
                new FileFeishuSecretStore(projectRoot));
    }
}

public sealed class InMemoryFeishuSecretStore : IFeishuSecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_secrets.TryGetValue(appId, out var secret) ? secret : null);

    public Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default)
    {
        _secrets[appId] = secret;
        return Task.CompletedTask;
    }

    public Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default)
    {
        _secrets.Remove(appId);
        return Task.CompletedTask;
    }
}
