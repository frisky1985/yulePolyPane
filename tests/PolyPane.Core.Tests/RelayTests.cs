using System.Security.Cryptography;
using System.Text;
using PolyPane.Core.Traceability.Relay;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class RelayTests
{
    private const string SignatureHeader = "X-Lark-Signature";

    [Fact]
    public void Feishu_signature_matches_the_documented_formula()
    {
        var signature = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("1700000000" + "nonce" + "key" + "{\"a\":1}"))).ToLowerInvariant();

        Assert.True(RelayEndpoint.IsFeishuSignatureValid("1700000000", "nonce", "key", "{\"a\":1}", signature));
        Assert.False(RelayEndpoint.IsFeishuSignatureValid("1700000000", "nonce", "key", "{\"a\":1}", "deadbeef"));
        Assert.False(RelayEndpoint.IsFeishuSignatureValid("1700000000", "nonce", "key", "{\"a\":1}", string.Empty));
    }

    [Fact]
    public async Task Feishu_url_verification_echoes_the_challenge()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root });

        var response = await endpoint.HandleAsync(Post(
            "/feishu/events",
            """{"type":"url_verification","challenge":"abc123"}"""));

        Assert.Equal(200, response.Status);
        Assert.Contains("abc123", response.Body, StringComparison.Ordinal);
        Assert.Equal(0, await RelayInbox.CountAsync(temp.Root));
    }

    [Fact]
    public async Task Feishu_event_is_stored_once_and_duplicates_are_reported()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root });
        var body = """
            {"header":{"event_id":"evt-1","event_type":"drive.file.edit"},
             "event":{"title":"01-requirements.md"}}
            """;

        var first = await endpoint.HandleAsync(Post("/feishu/events", body));
        var second = await endpoint.HandleAsync(Post("/feishu/events", body));

        Assert.Equal(202, first.Status);
        Assert.Contains("stored", first.Body, StringComparison.Ordinal);
        Assert.Contains("duplicate", second.Body, StringComparison.Ordinal);
        var events = await RelayInbox.LoadAsync(RelayInbox.GetPath(temp.Root));
        var stored = Assert.Single(events);
        Assert.Equal(RelaySource.Feishu, stored.Source);
        Assert.Equal("01-requirements.md", stored.Summary);
    }

    [Fact]
    public async Task Feishu_signature_is_enforced_when_an_encrypt_key_is_configured()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root, FeishuEncryptKey = "key" });
        var body = """{"header":{"event_id":"evt-2","event_type":"drive.file.edit"}}""";

        var unsigned = await endpoint.HandleAsync(Post("/feishu/events", body));
        var signature = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("1" + "n" + "key" + body))).ToLowerInvariant();
        var signed = await endpoint.HandleAsync(Post("/feishu/events", body, new Dictionary<string, string>
        {
            [SignatureHeader] = signature,
            ["X-Lark-Request-Timestamp"] = "1",
            ["X-Lark-Request-Nonce"] = "n"
        }));

        Assert.Equal(401, unsigned.Status);
        Assert.Equal(202, signed.Status);
    }

    [Fact]
    public async Task Encrypted_feishu_payloads_are_accepted_but_not_recorded()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root });

        var response = await endpoint.HandleAsync(Post("/feishu/events", """{"encrypt":"cipher"}"""));

        Assert.Equal(202, response.Status);
        Assert.Contains("encrypted", response.Body, StringComparison.Ordinal);
        Assert.Equal(0, await RelayInbox.CountAsync(temp.Root));
    }

    [Fact]
    public async Task GitLab_token_is_enforced_and_events_are_deduplicated_by_sha()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root, GitLabToken = "secret" });
        var body = """
            {"object_kind":"merge_request","checkout_sha":"9f3c41a8",
             "object_attributes":{"iid":42,"title":"Add anti-pinch"}}
            """;

        var wrongToken = await endpoint.HandleAsync(Post(
            "/gitlab/events",
            body,
            new Dictionary<string, string> { ["X-Gitlab-Token"] = "nope", ["X-Gitlab-Event"] = "Merge Request Hook" }));
        var headers = new Dictionary<string, string>
        {
            ["X-Gitlab-Token"] = "secret",
            ["X-Gitlab-Event"] = "Merge Request Hook"
        };
        var first = await endpoint.HandleAsync(Post("/gitlab/events", body, headers));
        var second = await endpoint.HandleAsync(Post("/gitlab/events", body, headers));

        Assert.Equal(401, wrongToken.Status);
        Assert.Contains("stored", first.Body, StringComparison.Ordinal);
        Assert.Contains("duplicate", second.Body, StringComparison.Ordinal);
        var stored = Assert.Single(await RelayInbox.LoadAsync(RelayInbox.GetPath(temp.Root)));
        Assert.Equal("Merge Request Hook:merge_request:9f3c41a8", stored.Id);
        Assert.Equal("merge_request: Add anti-pinch", stored.Summary);
    }

    [Fact]
    public async Task Health_reports_pending_events_and_unknown_routes_are_rejected()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root });
        await endpoint.HandleAsync(Post(
            "/feishu/events",
            """{"header":{"event_id":"evt-3","event_type":"drive.file.edit"}}"""));

        var health = await endpoint.HandleAsync(new RelayRequest("GET", "/health", new Dictionary<string, string>(), string.Empty));
        var missing = await endpoint.HandleAsync(Post("/nope", "{}"));

        Assert.Equal(200, health.Status);
        Assert.Contains("\"pending\":1", health.Body, StringComparison.Ordinal);
        Assert.Equal(404, missing.Status);
    }

    [Fact]
    public async Task Clear_removes_every_event_for_one_source_only()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root });
        await endpoint.HandleAsync(Post(
            "/feishu/events",
            """{"header":{"event_id":"evt-f","event_type":"drive.file.edit"}}"""));
        await endpoint.HandleAsync(Post(
            "/gitlab/events",
            """{"object_kind":"push","checkout_sha":"abc"}"""));

        var removed = await RelayInbox.ClearAsync(temp.Root, RelaySource.Feishu);

        Assert.Equal(1, removed);
        var remaining = Assert.Single(await RelayInbox.LoadAsync(RelayInbox.GetPath(temp.Root)));
        Assert.Equal(RelaySource.GitLab, remaining.Source);
    }

    [Fact]
    public async Task Pending_count_can_be_scoped_to_one_source()
    {
        using var temp = new TempDirectory();
        var endpoint = new RelayEndpoint(new RelayOptions { ProjectRoot = temp.Root });
        await endpoint.HandleAsync(Post(
            "/feishu/events",
            """{"header":{"event_id":"evt-a","event_type":"drive.file.edit"}}"""));
        await endpoint.HandleAsync(Post(
            "/gitlab/events",
            """{"object_kind":"push","checkout_sha":"abc"}"""));

        Assert.Equal(1, await RelayInbox.CountAsync(temp.Root, RelaySource.Feishu));
        Assert.Equal(1, await RelayInbox.CountAsync(temp.Root, RelaySource.GitLab));
        Assert.Equal(2, await RelayInbox.CountAsync(temp.Root));
    }

    private static RelayRequest Post(
        string path,
        string body,
        IReadOnlyDictionary<string, string>? headers = null) =>
        new("POST", path, headers ?? new Dictionary<string, string>(), body);
}
