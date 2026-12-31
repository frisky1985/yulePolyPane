using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// A keychain operation that could not be completed. Derives from
/// <see cref="InvalidOperationException"/> so the existing save path reports it as a failed
/// write instead of crashing, and never silently pretends the key was stored.
/// </summary>
public sealed class KeychainException : InvalidOperationException
{
    public KeychainException(string message, int status) : base(message) => Status = status;

    /// <summary>Raw <c>OSStatus</c>, e.g. -25308 for a locked keychain.</summary>
    public int Status { get; }
}

/// <summary>
/// The three operations the platform secret store has to offer. Kept narrow so the migration and
/// locked-keychain behaviour can be tested on any platform with a fake backend.
/// </summary>
public interface IAiSecretBackend
{
    /// <summary>Returns null when the entry does not exist.</summary>
    string? Read(string service, string account);

    void Write(string service, string account, string secret);

    void Delete(string service, string account);
}

/// <summary>
/// macOS key store: a generic-password item in the login keychain, one per project root.
/// The 0600 file from earlier releases is read once, migrated and then deleted, so upgrading
/// removes the plaintext copy instead of leaving it behind.
/// </summary>
public sealed class KeychainAiKeyStore : IAiKeyScopeStore
{
    public const string Service = "PolyPane";

    private readonly IAiSecretBackend _backend;
    private readonly IReadOnlyList<IAiKeyStore> _legacyStores;
    private readonly string _account;

    public KeychainAiKeyStore(
        IAiSecretBackend backend,
        string projectRoot,
        params IAiKeyStore[] legacyStores)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _backend = backend;
        _legacyStores = legacyStores ?? [];
        _account = Path.GetFullPath(projectRoot);
    }

    /// <summary>
    /// Set when a key only exists in a legacy store because the keychain is unavailable, so the
    /// caller can tell the user the upgrade has not happened yet.
    /// </summary>
    public string? MigrationWarning { get; private set; }

    public async Task<string?> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        MigrationWarning = null;
        try
        {
            if (_backend.Read(Service, _account) is { Length: > 0 } stored)
            {
                return stored.Trim();
            }
        }
        catch (KeychainException exception)
        {
            MigrationWarning = $"The macOS keychain is unavailable ({exception.Message}), so the stored key file is still in use.";
        }

        try
        {
            // A shared key answers only when this project has none of its own.
            if (_backend.Read(Service, AiKeySlots.Shared) is { Length: > 0 } shared)
            {
                return shared.Trim();
            }
        }
        catch (KeychainException exception)
        {
            MigrationWarning ??= $"The macOS keychain is unavailable ({exception.Message}), so the stored key file is still in use.";
        }

        foreach (var legacy in _legacyStores)
        {
            var key = await legacy.GetKeyAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            try
            {
                _backend.Write(Service, _account, key.Trim());
                foreach (var store in _legacyStores)
                {
                    await store.RemoveKeyAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (KeychainException exception)
            {
                MigrationWarning = $"The macOS keychain is unavailable ({exception.Message}), so the stored key file is still in use.";
            }

            return key.Trim();
        }

        return null;
    }

    public Task<AiKeyScope?> GetScopeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_backend.Read(Service, _account) is { Length: > 0 })
            {
                return Task.FromResult<AiKeyScope?>(AiKeyScope.Project);
            }

            return Task.FromResult<AiKeyScope?>(
                _backend.Read(Service, AiKeySlots.Shared) is { Length: > 0 } ? AiKeyScope.Shared : null);
        }
        catch (KeychainException)
        {
            return Task.FromResult<AiKeyScope?>(null);
        }
    }

    public async Task SetKeyAsync(string key, CancellationToken cancellationToken = default) =>
        await SetKeyAsync(key, AiKeyScope.Project, cancellationToken).ConfigureAwait(false);

    public async Task SetKeyAsync(string key, AiKeyScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (scope == AiKeyScope.Session)
        {
            throw new InvalidOperationException(
                "Session keys are never persisted; write them to the in-memory store instead.");
        }

        _backend.Write(Service, scope == AiKeyScope.Shared ? AiKeySlots.Shared : _account, key.Trim());
        if (scope != AiKeyScope.Project)
        {
            // The shared slot belongs to no project, so this project's leftover files stay valid.
            return;
        }

        foreach (var legacy in _legacyStores)
        {
            await legacy.RemoveKeyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RemoveKeyAsync(CancellationToken cancellationToken = default)
    {
        _backend.Delete(Service, _account);
        foreach (var legacy in _legacyStores)
        {
            await legacy.RemoveKeyAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Security.framework via P/Invoke rather than the <c>security</c> CLI: the CLI takes the secret
/// as a command-line argument, which exposes it in the process table of the same machine.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacSecurityBackend : IAiSecretBackend
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>kCFStringEncodingUTF8.</summary>
    private const uint Utf8Encoding = 0x08000100;
    private const int ErrSecSuccess = 0;
    private const int ErrSecItemNotFound = -25300;
    private const int ErrSecDuplicateItem = -25299;

    private static readonly Lazy<IntPtr> SecurityHandle = new(() => NativeLibrary.Load(SecurityFramework));
    private static readonly Lazy<IntPtr> CoreFoundationHandle = new(() => NativeLibrary.Load(CoreFoundation));

    public string? Read(string service, string account)
    {
        var created = new List<IntPtr>();
        var query = NewDictionary(created);
        try
        {
            AddLookup(query, created, service, account);
            AddConstant(query, "kSecReturnData", "kCFBooleanTrue", CoreFoundationHandle);
            AddConstant(query, "kSecMatchLimit", "kSecMatchLimitOne", SecurityHandle);

            var status = SecItemCopyMatching(query, out var result);
            if (status == ErrSecItemNotFound)
            {
                return null;
            }

            if (status != ErrSecSuccess)
            {
                throw Failure("read", status);
            }

            try
            {
                var length = (int)CFDataGetLength(result);
                if (length <= 0)
                {
                    return null;
                }

                var buffer = new byte[length];
                Marshal.Copy(CFDataGetBytePtr(result), buffer, 0, length);
                return Encoding.UTF8.GetString(buffer);
            }
            finally
            {
                CFRelease(result);
            }
        }
        finally
        {
            ReleaseAll(created);
        }
    }

    public void Write(string service, string account, string secret)
    {
        var created = new List<IntPtr>();
        var attributes = NewDictionary(created);
        try
        {
            AddLookup(attributes, created, service, account);
            var payload = Encoding.UTF8.GetBytes(secret);
            var data = CFDataCreate(IntPtr.Zero, payload, payload.Length);
            if (data == IntPtr.Zero)
            {
                throw new KeychainException("The macOS keychain rejected the key: out of memory.", -108);
            }

            created.Add(data);
            CFDictionaryAddValue(attributes, Constant("kSecValueData", SecurityHandle), data);

            var status = SecItemAdd(attributes, out var result);
            if (result != IntPtr.Zero)
            {
                CFRelease(result);
            }

            if (status == ErrSecSuccess)
            {
                return;
            }

            if (status != ErrSecDuplicateItem)
            {
                throw Failure("write", status);
            }
        }
        finally
        {
            ReleaseAll(created);
        }

        Update(service, account, secret);
    }

    public void Delete(string service, string account)
    {
        var created = new List<IntPtr>();
        var query = NewDictionary(created);
        try
        {
            AddLookup(query, created, service, account);
            var status = SecItemDelete(query);
            if (status is ErrSecSuccess or ErrSecItemNotFound)
            {
                return;
            }

            throw Failure("delete", status);
        }
        finally
        {
            ReleaseAll(created);
        }
    }

    private static void Update(string service, string account, string secret)
    {
        var created = new List<IntPtr>();
        var query = NewDictionary(created);
        try
        {
            AddLookup(query, created, service, account);

            var attributes = NewDictionary(created);
            var payload = Encoding.UTF8.GetBytes(secret);
            var data = CFDataCreate(IntPtr.Zero, payload, payload.Length);
            if (data == IntPtr.Zero)
            {
                throw new KeychainException("The macOS keychain rejected the key: out of memory.", -108);
            }

            created.Add(data);
            CFDictionaryAddValue(attributes, Constant("kSecValueData", SecurityHandle), data);

            var status = SecItemUpdate(query, attributes);
            if (status != ErrSecSuccess)
            {
                throw Failure("update", status);
            }
        }
        finally
        {
            ReleaseAll(created);
        }
    }

    /// <summary>Adds kSecClass / kSecAttrService / kSecAttrAccount, the identity of the item.</summary>
    private static void AddLookup(IntPtr dictionary, List<IntPtr> created, string service, string account)
    {
        AddConstant(dictionary, "kSecClass", "kSecClassGenericPassword", SecurityHandle);
        var serviceValue = Track(CFStringCreateWithCString(IntPtr.Zero, service, Utf8Encoding), created);
        var accountValue = Track(CFStringCreateWithCString(IntPtr.Zero, account, Utf8Encoding), created);
        CFDictionaryAddValue(dictionary, Constant("kSecAttrService", SecurityHandle), serviceValue);
        CFDictionaryAddValue(dictionary, Constant("kSecAttrAccount", SecurityHandle), accountValue);
    }

    private static void AddConstant(IntPtr dictionary, string keySymbol, string valueSymbol, Lazy<IntPtr> library) =>
        CFDictionaryAddValue(dictionary, Constant(keySymbol, library), Constant(valueSymbol, library));

    private static IntPtr NewDictionary(List<IntPtr> created)
    {
        var dictionary = CFDictionaryCreateMutable(
            IntPtr.Zero,
            0,
            Symbol(CoreFoundationHandle, "kCFTypeDictionaryKeyCallBacks"),
            Symbol(CoreFoundationHandle, "kCFTypeDictionaryValueCallBacks"));
        if (dictionary == IntPtr.Zero)
        {
            throw new KeychainException("The macOS keychain could not be reached: allocation failed.", -108);
        }

        created.Add(dictionary);
        return dictionary;
    }

    private static IntPtr Track(IntPtr handle, List<IntPtr> created)
    {
        if (handle == IntPtr.Zero)
        {
            throw new KeychainException("The macOS keychain could not be reached: allocation failed.", -108);
        }

        created.Add(handle);
        return handle;
    }

    /// <summary>Reads a <c>CFStringRef</c> constant: the exported symbol holds the reference.</summary>
    private static IntPtr Constant(string symbol, Lazy<IntPtr> library) =>
        Marshal.ReadIntPtr(Symbol(library, symbol));

    /// <summary>Address of an exported symbol, used directly for the callbacks structs.</summary>
    private static IntPtr Symbol(Lazy<IntPtr> library, string symbol) =>
        NativeLibrary.GetExport(library.Value, symbol);

    private static void ReleaseAll(List<IntPtr> handles)
    {
        foreach (var handle in handles)
        {
            CFRelease(handle);
        }
    }

    private static KeychainException Failure(string action, int status) => new(
        status switch
        {
            -25308 => $"the login keychain is locked or access was denied (keychain {action} failed, OSStatus {status})",
            -25293 => $"the keychain rejected the request, so authentication failed (keychain {action} failed, OSStatus {status})",
            -34018 => $"the app is missing the keychain entitlement (keychain {action} failed, OSStatus {status})",
            _ => $"the keychain {action} failed with OSStatus {status}"
        },
        status);

    [DllImport(CoreFoundation, CharSet = CharSet.Ansi)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string value, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr reference);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDictionaryCreateMutable(
        IntPtr allocator,
        nint capacity,
        IntPtr keyCallbacks,
        IntPtr valueCallbacks);

    [DllImport(CoreFoundation)]
    private static extern void CFDictionaryAddValue(IntPtr dictionary, IntPtr key, IntPtr value);

    [DllImport(CoreFoundation)]
    private static extern nint CFDataGetLength(IntPtr data);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDataGetBytePtr(IntPtr data);

    [DllImport(SecurityFramework)]
    private static extern int SecItemAdd(IntPtr attributes, out IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

    [DllImport(SecurityFramework)]
    private static extern int SecItemDelete(IntPtr query);
}
