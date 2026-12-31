using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// The macOS keychain store is exercised through a fake backend, so the migration and
/// locked-keychain behaviour is pinned on every platform. The P/Invoke layer itself needs a Mac.
/// </summary>
public sealed class MacKeychainKeyStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"polypane-kc-{Guid.NewGuid():N}");

    public MacKeychainKeyStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static FakeBackend Fake() => new();

    [Fact]
    public async Task A_new_key_is_stored_in_the_keychain_and_read_back()
    {
        var backend = Fake();
        var store = new KeychainAiKeyStore(backend, _root);

        await store.SetKeyAsync("  sk-keychain-test  ");

        Assert.Equal(["SecItemAdd"], backend.Calls);
        Assert.Equal("sk-keychain-test", backend.Items[Path.GetFullPath(_root)]);
        Assert.Equal("sk-keychain-test", await store.GetKeyAsync());
    }

    [Fact]
    public async Task Writing_twice_updates_the_same_item()
    {
        var backend = Fake();
        var store = new KeychainAiKeyStore(backend, _root);

        await store.SetKeyAsync("sk-first");
        await store.SetKeyAsync("sk-second");

        Assert.Equal(["SecItemAdd", "SecItemUpdate"], backend.Calls);
        Assert.Single(backend.Items);
        Assert.Equal("sk-second", await store.GetKeyAsync());
    }

    [Fact]
    public async Task Deleting_removes_the_item()
    {
        var backend = Fake();
        var store = new KeychainAiKeyStore(backend, _root);
        await store.SetKeyAsync("sk-temporary");

        await store.RemoveKeyAsync();

        Assert.Null(await store.GetKeyAsync());
        Assert.Empty(backend.Items);
    }

    [Fact]
    public async Task A_key_from_the_previous_release_is_migrated_and_the_file_is_deleted()
    {
        var legacyPath = Path.Combine(_root, "secrets", "ai-key");
        var legacy = new EncryptedAiKeyStore(_root, legacyPath);
        await legacy.SetKeyAsync("sk-from-2.35.1");
        var backend = Fake();
        var store = new KeychainAiKeyStore(backend, _root, legacy);

        Assert.Equal("sk-from-2.35.1", await store.GetKeyAsync());

        Assert.False(File.Exists(legacyPath));
        Assert.Equal("sk-from-2.35.1", backend.Items[Path.GetFullPath(_root)]);
        Assert.Null(store.MigrationWarning);
    }

    [Fact]
    public async Task Migration_also_clears_the_plain_text_legacy_file()
    {
        var legacyPath = Path.Combine(_root, "secrets", "ai-key");
        var legacy = new EncryptedAiKeyStore(_root, legacyPath);
        await legacy.SetKeyAsync("sk-encrypted-copy");
        var plain = new FileAiKeyStore(_root);
        await plain.SetKeyAsync("sk-plain-copy");

        var backend = Fake();
        var store = new KeychainAiKeyStore(backend, _root, legacy, plain);

        Assert.Equal("sk-encrypted-copy", await store.GetKeyAsync());

        Assert.False(File.Exists(legacyPath));
        Assert.Null(await plain.GetKeyAsync());
    }

    [Fact]
    public async Task A_locked_keychain_falls_back_to_the_file_and_keeps_it()
    {
        var legacyPath = Path.Combine(_root, "secrets", "ai-key");
        var legacy = new EncryptedAiKeyStore(_root, legacyPath);
        await legacy.SetKeyAsync("sk-still-on-disk");
        var backend = Fake();
        backend.Locked = true;
        var store = new KeychainAiKeyStore(backend, _root, legacy);

        Assert.Equal("sk-still-on-disk", await store.GetKeyAsync());

        Assert.True(File.Exists(legacyPath));
        Assert.Empty(backend.Items);
        Assert.Contains("still in use", store.MigrationWarning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_locked_keychain_fails_the_write_instead_of_pretending_success()
    {
        var legacyPath = Path.Combine(_root, "secrets", "ai-key");
        var legacy = new EncryptedAiKeyStore(_root, legacyPath);
        await legacy.SetKeyAsync("sk-old");
        var backend = Fake();
        backend.Locked = true;
        var store = new KeychainAiKeyStore(backend, _root, legacy);

        var exception = await Assert.ThrowsAsync<KeychainException>(() => store.SetKeyAsync("sk-new"));

        Assert.Equal(-25308, exception.Status);
        Assert.True(exception is InvalidOperationException);
        Assert.Equal("sk-old", await legacy.GetKeyAsync());
    }

    [Fact]
    public async Task Saving_a_key_leaves_nothing_behind_in_the_legacy_file()
    {
        var legacyPath = Path.Combine(_root, "secrets", "ai-key");
        var legacy = new EncryptedAiKeyStore(_root, legacyPath);
        await legacy.SetKeyAsync("sk-legacy");
        var store = new KeychainAiKeyStore(Fake(), _root, legacy);

        await store.SetKeyAsync("sk-keychain");

        Assert.False(File.Exists(legacyPath));
        Assert.Equal("sk-keychain", await store.GetKeyAsync());
    }

    [Fact]
    public async Task Each_project_gets_its_own_keychain_entry()
    {
        var other = Path.Combine(_root, "other-project");
        Directory.CreateDirectory(other);
        var backend = Fake();
        var first = new KeychainAiKeyStore(backend, _root);
        var second = new KeychainAiKeyStore(backend, other);

        await first.SetKeyAsync("sk-first-project");
        await second.SetKeyAsync("sk-second-project");

        Assert.Equal(2, backend.Items.Count);
        Assert.Equal("sk-first-project", await first.GetKeyAsync());
        Assert.Equal("sk-second-project", await second.GetKeyAsync());
    }

    [Fact]
    public void The_status_text_names_the_platform_mechanism()
    {
        var description = AiKeyStores.DescribeProtection();
        var expected = OperatingSystem.IsMacOS()
            ? "keychain"
            : OperatingSystem.IsWindows() ? "DPAPI" : "0600";

        Assert.Contains(expected, description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Stands in for Security.framework and records which SecItem call was used.</summary>
    private sealed class FakeBackend : IAiSecretBackend
    {
        private readonly Dictionary<string, string> _items = new(StringComparer.Ordinal);

        public List<string> Calls { get; } = [];

        public bool Locked { get; set; }

        public IReadOnlyDictionary<string, string> Items => _items;

        public string? Read(string service, string account)
        {
            Calls.Add("SecItemCopyMatching");
            RequireUnlocked("read");
            return _items.TryGetValue(account, out var secret) ? secret : null;
        }

        public void Write(string service, string account, string secret)
        {
            RequireUnlocked("write");
            Calls.Add(_items.ContainsKey(account) ? "SecItemUpdate" : "SecItemAdd");
            _items[account] = secret;
        }

        public void Delete(string service, string account)
        {
            RequireUnlocked("delete");
            Calls.Add("SecItemDelete");
            _items.Remove(account);
        }

        private void RequireUnlocked(string action)
        {
            if (Locked)
            {
                throw new KeychainException($"the login keychain is locked (keychain {action} failed)", -25308);
            }
        }
    }
}
