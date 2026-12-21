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
}

public sealed record FeishuProjectConfig
{
    public string AppId { get; init; } = string.Empty;
    public IReadOnlyList<FeishuTableBinding> Tables { get; init; } = [];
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

public sealed class UnsupportedFeishuSecretStore : IFeishuSecretStore
{
    private static PlatformNotSupportedException Create() => new(
        "Feishu app secrets require Windows DPAPI. Configure the secret on Windows before syncing.");

    public Task<string?> GetSecretAsync(string appId, CancellationToken cancellationToken = default) =>
        throw Create();

    public Task SetSecretAsync(string appId, string secret, CancellationToken cancellationToken = default) =>
        throw Create();

    public Task RemoveSecretAsync(string appId, CancellationToken cancellationToken = default) =>
        throw Create();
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
