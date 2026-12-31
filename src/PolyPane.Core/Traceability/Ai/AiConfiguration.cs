using System.Runtime.Versioning;
using System.Security.Cryptography;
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
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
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

    /// <summary>
    /// Writes the endpoint and model. The API key is never part of this file; it lives in
    /// an <see cref="EncryptedAiKeyStore"/>.
    /// </summary>
    public static async Task SaveAsync(
        string projectRoot,
        AiProjectConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(config);
        var problems = config.Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        var path = GetConfigPath(projectRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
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

    /// <summary>True for an endpoint on this machine, where an API key is optional.</summary>
    public static bool IsLoopback(AiProjectConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Uri.TryCreate(config.BaseUrl.Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback;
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
/// New keys go to <see cref="EncryptedAiKeyStore"/>; this store only keeps projects that
/// were configured before the settings dialog existed readable.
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

/// <summary>
/// Stores AI keys outside the project directory, one entry per project root. On Windows the
/// payload is encrypted with DPAPI (current user); elsewhere it is an owner-only 0600 file in
/// the user profile. Keys therefore never enter the repository, <c>ai.json</c>, logs or exports.
/// </summary>
public sealed class EncryptedAiKeyStore : IAiKeyScopeStore
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _projectKey;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EncryptedAiKeyStore(string projectRoot)
        : this(projectRoot, GetDefaultPath())
    {
    }

    public EncryptedAiKeyStore(string projectRoot, string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _projectKey = Path.GetFullPath(projectRoot);
        FilePath = Path.GetFullPath(filePath);
    }

    public string FilePath { get; }

    /// <summary>How the key is protected, for status text. Never contains the key itself.</summary>
    public static string ProtectionDescription => OperatingSystem.IsWindows()
        ? "Windows DPAPI for the current user"
        : "an owner-only 0600 file in your user profile";

    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PolyPane",
        "secrets",
        OperatingSystem.IsWindows() ? "ai-key.dpapi" : "ai-key");

    public async Task<string?> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var keys = await ReadAsync(cancellationToken).ConfigureAwait(false);
            if (TryRead(keys, _projectKey, out var key))
            {
                return key;
            }

            // An explicit cross-project key answers only when this project has none of its own,
            // so a project-specific key always wins.
            return TryRead(keys, AiKeySlots.Shared, out var shared) ? shared : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AiKeyScope?> GetScopeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var keys = await ReadAsync(cancellationToken).ConfigureAwait(false);
            if (TryRead(keys, _projectKey, out _))
            {
                return AiKeyScope.Project;
            }

            return TryRead(keys, AiKeySlots.Shared, out _) ? AiKeyScope.Shared : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetKeyAsync(string key, AiKeyScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (scope == AiKeyScope.Session)
        {
            throw new InvalidOperationException(
                "Session keys are never persisted; write them to the in-memory store instead.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var keys = await ReadAsync(cancellationToken).ConfigureAwait(false);
            keys[scope == AiKeyScope.Shared ? AiKeySlots.Shared : _projectKey] = key.Trim();
            await WriteAsync(keys, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool TryRead(Dictionary<string, string> keys, string slot, out string key)
    {
        if (keys.TryGetValue(slot, out var stored) && stored.Trim().Length > 0)
        {
            key = stored.Trim();
            return true;
        }

        key = string.Empty;
        return false;
    }

    public async Task SetKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var keys = await ReadAsync(cancellationToken).ConfigureAwait(false);
            keys[_projectKey] = key.Trim();
            await WriteAsync(keys, cancellationToken).ConfigureAwait(false);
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
            var keys = await ReadAsync(cancellationToken).ConfigureAwait(false);
            if (!keys.Remove(_projectKey))
            {
                return;
            }

            if (keys.Count == 0)
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }
            }
            else
            {
                await WriteAsync(keys, cancellationToken).ConfigureAwait(false);
            }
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

        var bytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                bytes = Unprotect(bytes);
            }
            catch (CryptographicException exception)
            {
                throw new InvalidOperationException(
                    $"The stored AI key in '{FilePath}' cannot be decrypted for this user and machine. Enter the key again.",
                    exception);
            }
        }

        var json = Encoding.UTF8.GetString(bytes);
        if (json.Trim().Length == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
               ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private async Task WriteAsync(Dictionary<string, string> keys, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(keys));
        if (OperatingSystem.IsWindows())
        {
            bytes = Protect(bytes);
        }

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
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, FilePath, overwrite: true);
            if (OperatingSystem.IsWindows())
            {
                RestrictToCurrentUser(FilePath);
            }
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    /// <summary>
    /// The payload is already DPAPI ciphertext; narrowing the ACL is depth in defence so other
    /// accounts on the machine cannot even copy the blob. Failure here must not lose the key.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void RestrictToCurrentUser(string path)
    {
        try
        {
            var owner = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            if (owner is null)
            {
                return;
            }

            var security = new System.Security.AccessControl.FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                owner,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
                                              or InvalidOperationException
                                              or PlatformNotSupportedException
                                              or System.Security.Principal.IdentityNotMappedException)
        {
            // The key is already encrypted; keeping it usable matters more than a stricter ACL.
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(byte[] plain) =>
        ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] Unprotect(byte[] encrypted) =>
        ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);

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
public sealed class LayeredAiKeyStore : IAiKeyScopeStore
{
    private readonly IReadOnlyList<IAiKeyStore> _stores;
    private readonly IAiKeyStore _writer;

    public LayeredAiKeyStore(params IAiKeyStore[] stores)
        : this(RequireStores(stores)[^1], stores)
    {
    }

    /// <summary>Reads every store in order and writes only to <paramref name="writer"/>.</summary>
    public LayeredAiKeyStore(IAiKeyStore writer, IReadOnlyList<IAiKeyStore> stores)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _stores = RequireStores(stores);
        _writer = writer;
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
        _writer.SetKeyAsync(key, cancellationToken);

    public Task RemoveKeyAsync(CancellationToken cancellationToken = default) =>
        _writer.RemoveKeyAsync(cancellationToken);

    /// <summary>Scoped writes go straight to the writer, which decides where each slot lives.</summary>
    public Task SetKeyAsync(string key, AiKeyScope scope, CancellationToken cancellationToken = default) =>
        _writer is IAiKeyScopeStore scoped
            ? scoped.SetKeyAsync(key, scope, cancellationToken)
            : throw new InvalidOperationException("The underlying key store does not support key scopes.");

    public Task<AiKeyScope?> GetScopeAsync(CancellationToken cancellationToken = default) =>
        _writer is IAiKeyScopeStore scoped
            ? scoped.GetScopeAsync(cancellationToken)
            : Task.FromResult<AiKeyScope?>(null);

    /// <summary>The store that owns the writes, so callers can inspect its state.</summary>
    internal IAiKeyStore Writer => _writer;

    private static IReadOnlyList<IAiKeyStore> RequireStores(IReadOnlyList<IAiKeyStore>? stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        if (stores.Count == 0)
        {
            throw new ArgumentException("At least one key store is required.", nameof(stores));
        }

        if (stores.Any(store => store is null))
        {
            throw new ArgumentException("Key stores cannot be null.", nameof(stores));
        }

        return stores;
    }
}

public static class AiKeyStores
{
    /// <summary>
    /// Reads <c>POLYPANE_AI_KEY</c>, then a session key, then the per-user key (project slot,
    /// then the shared slot), then the legacy plain-text <c>ai-key</c> file. New keys go to the
    /// macOS login keychain there, and to the encrypted file everywhere else. On macOS the old
    /// 0600 file is only a migration source.
    /// </summary>
    public static IAiKeyStore CreateForProject(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var encrypted = new EncryptedAiKeyStore(projectRoot);
        var session = new SessionAiKeyStore(projectRoot);
        var persisted = OperatingSystem.IsMacOS()
            ? (IAiKeyStore)new KeychainAiKeyStore(new MacSecurityBackend(), projectRoot, encrypted, new FileAiKeyStore(projectRoot))
            : encrypted;
        return new LayeredAiKeyStore(
            persisted,
            new IAiKeyStore[] { new EnvironmentAiKeyStore(), session, persisted, new FileAiKeyStore(projectRoot) });
    }

    /// <summary>The slot that currently answers for this project, or null when unconfigured.</summary>
    public static async Task<AiKeyScope?> GetKeyScopeAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        if (await new SessionAiKeyStore(projectRoot).GetKeyAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            return AiKeyScope.Session;
        }

        return CreateForProject(projectRoot) is IAiKeyScopeStore scoped
            ? await scoped.GetScopeAsync(cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Where the key lives on this platform, for status text. Never contains the key.</summary>
    public static string DescribeProtection() => OperatingSystem.IsMacOS()
        ? "the macOS login keychain"
        : EncryptedAiKeyStore.ProtectionDescription;

    /// <summary>
    /// A warning the store wants the user to see — currently "the keychain is unavailable, so the
    /// old file is still in use". Set by the last read, so call it after reading the key.
    /// </summary>
    public static string? GetStorageWarning(IAiKeyStore? store) => store switch
    {
        KeychainAiKeyStore keychain => keychain.MigrationWarning,
        LayeredAiKeyStore layered => GetStorageWarning(layered.Writer),
        _ => null
    };
}
