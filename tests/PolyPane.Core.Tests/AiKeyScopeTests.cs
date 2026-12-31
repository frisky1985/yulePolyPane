using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// Key scopes: a project key beats a shared key, a session key beats both for the life of the
/// process, and a session key never reaches disk.
/// </summary>
public sealed class AiKeyScopeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"polypane-scope-{Guid.NewGuid():N}");
    private readonly string _other;

    public AiKeyScopeTests()
    {
        Directory.CreateDirectory(_root);
        _other = Path.Combine(_root, "other-project");
        Directory.CreateDirectory(_other);
        SessionAiKeyStore.Clear();
    }

    public void Dispose()
    {
        SessionAiKeyStore.Clear();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string KeyFile => Path.Combine(_root, "secrets", "ai-key");

    [Fact]
    public async Task A_shared_key_answers_for_a_project_without_its_own()
    {
        var store = new EncryptedAiKeyStore(_root, KeyFile);
        await store.SetKeyAsync("sk-shared", AiKeyScope.Shared);

        var otherProject = new EncryptedAiKeyStore(_other, KeyFile);

        Assert.Equal("sk-shared", await otherProject.GetKeyAsync());
        Assert.Equal(AiKeyScope.Shared, await otherProject.GetScopeAsync());
    }

    [Fact]
    public async Task A_project_key_beats_the_shared_key()
    {
        var shared = new EncryptedAiKeyStore(_root, KeyFile);
        await shared.SetKeyAsync("sk-shared", AiKeyScope.Shared);
        await shared.SetKeyAsync("sk-project", AiKeyScope.Project);

        var otherProject = new EncryptedAiKeyStore(_other, KeyFile);

        Assert.Equal("sk-project", await shared.GetKeyAsync());
        Assert.Equal(AiKeyScope.Project, await shared.GetScopeAsync());
        Assert.Equal("sk-shared", await otherProject.GetKeyAsync());
    }

    [Fact]
    public async Task Removing_a_project_key_leaves_the_shared_key_for_others()
    {
        var store = new EncryptedAiKeyStore(_root, KeyFile);
        await store.SetKeyAsync("sk-shared", AiKeyScope.Shared);
        await store.SetKeyAsync("sk-project", AiKeyScope.Project);

        await store.RemoveKeyAsync();

        Assert.Equal("sk-shared", await store.GetKeyAsync());
        Assert.Equal(AiKeyScope.Shared, await store.GetScopeAsync());
    }

    [Fact]
    public async Task A_session_key_is_readable_but_never_written_to_the_file()
    {
        var session = new SessionAiKeyStore(_root);

        await session.SetKeyAsync("sk-session-only", AiKeyScope.Session);

        Assert.Equal("sk-session-only", await session.GetKeyAsync());
        Assert.Equal(AiKeyScope.Session, await session.GetScopeAsync());
        Assert.False(File.Exists(KeyFile));
    }

    [Fact]
    public async Task Session_keys_are_kept_per_project()
    {
        var first = new SessionAiKeyStore(_root);
        var second = new SessionAiKeyStore(_other);
        await first.SetKeyAsync("sk-first", AiKeyScope.Session);

        Assert.Equal("sk-first", await first.GetKeyAsync());
        Assert.Null(await second.GetKeyAsync());
    }

    [Fact]
    public async Task Clearing_drops_every_session_key()
    {
        await new SessionAiKeyStore(_root).SetKeyAsync("sk-session", AiKeyScope.Session);

        SessionAiKeyStore.Clear();

        Assert.Null(await new SessionAiKeyStore(_root).GetKeyAsync());
    }

    [Fact]
    public async Task The_session_store_refuses_to_pretend_a_key_was_persisted()
    {
        var session = new SessionAiKeyStore(_root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.SetKeyAsync("sk-nope", AiKeyScope.Project));
    }

    [Fact]
    public async Task The_persisted_store_refuses_a_session_key()
    {
        var store = new EncryptedAiKeyStore(_root, KeyFile);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SetKeyAsync("sk-nope", AiKeyScope.Session));
        Assert.False(File.Exists(KeyFile));
    }

    [Fact]
    public async Task A_session_key_shadows_the_stored_one_without_removing_it()
    {
        var persisted = new EncryptedAiKeyStore(_root, KeyFile);
        await persisted.SetKeyAsync("sk-stored");
        var chain = new LayeredAiKeyStore(persisted, new IAiKeyStore[] { new SessionAiKeyStore(_root), persisted });

        await new SessionAiKeyStore(_root).SetKeyAsync("sk-session", AiKeyScope.Session);

        Assert.Equal("sk-session", await chain.GetKeyAsync());

        SessionAiKeyStore.Clear();
        Assert.Equal("sk-stored", await chain.GetKeyAsync());
    }

    [Fact]
    public async Task The_shared_key_is_available_through_the_chain_scope_lookup()
    {
        var persisted = new EncryptedAiKeyStore(_root, KeyFile);
        await persisted.SetKeyAsync("sk-shared", AiKeyScope.Shared);
        var chain = new LayeredAiKeyStore(persisted, new IAiKeyStore[] { new SessionAiKeyStore(_other), persisted });

        Assert.Equal(AiKeyScope.Shared, await chain.GetScopeAsync());
        Assert.Equal("sk-shared", await chain.GetKeyAsync());
    }

    [Fact]
    public async Task The_keychain_store_also_honours_the_shared_slot()
    {
        var backend = new RecordingBackend();
        var first = new KeychainAiKeyStore(backend, _root);
        await first.SetKeyAsync("sk-shared", AiKeyScope.Shared);

        var second = new KeychainAiKeyStore(backend, _other);

        Assert.Equal("sk-shared", await second.GetKeyAsync());
        Assert.Equal(AiKeyScope.Shared, await second.GetScopeAsync());
        Assert.Equal(1, backend.Count);
    }

    [Fact]
    public async Task The_storage_warning_survives_the_layered_chain()
    {
        var legacy = new EncryptedAiKeyStore(_root, KeyFile);
        await legacy.SetKeyAsync("sk-on-disk");
        var keychain = new KeychainAiKeyStore(new LockedBackend(), _root, legacy);
        var chain = new LayeredAiKeyStore(keychain, new IAiKeyStore[] { keychain, legacy });

        Assert.Null(AiKeyStores.GetStorageWarning(chain));
        Assert.Equal("sk-on-disk", await chain.GetKeyAsync());

        Assert.Contains("still in use", AiKeyStores.GetStorageWarning(chain), StringComparison.Ordinal);
    }

    private sealed class LockedBackend : IAiSecretBackend
    {
        public string? Read(string service, string account) =>
            throw new KeychainException("the login keychain is locked", -25308);

        public void Write(string service, string account, string secret) =>
            throw new KeychainException("the login keychain is locked", -25308);

        public void Delete(string service, string account) =>
            throw new KeychainException("the login keychain is locked", -25308);
    }

    private sealed class RecordingBackend : IAiSecretBackend
    {
        private readonly Dictionary<string, string> _items = new(StringComparer.Ordinal);

        public int Count => _items.Count;

        public string? Read(string service, string account) =>
            _items.TryGetValue(account, out var value) ? value : null;

        public void Write(string service, string account, string secret) => _items[account] = secret;

        public void Delete(string service, string account) => _items.Remove(account);
    }
}
