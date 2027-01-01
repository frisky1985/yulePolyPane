using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceApprovalSigningTests
{
    private const string Content = "polypane-doc\nid: SUP-1-001\nversion: v1.0\n";

    private static TraceApprovalClaim Claim(TraceSigningKey key, string content = Content) => new()
    {
        DocumentId = "SUP-1-001",
        Version = "v1.0",
        ContentHash = TraceApprovalClaims.ContentHash(content),
        Decision = "Approved",
        Actor = "张工",
        At = "2027-01-01T08:30:00Z",
        KeyId = key.KeyId
    };

    private static TraceApprovalRecord Sign(TraceSigningKey key, TraceApprovalClaim claim) =>
        new(TraceApprovalClaims.Canonicalize(claim), key.Sign(TraceApprovalClaims.Canonicalize(claim)));

    [Fact]
    public void A_signed_claim_verifies_against_the_same_content()
    {
        using var key = TraceSigningKey.Create();
        var record = Sign(key, Claim(key));

        var check = TraceApprovalVerifier.Check(
            record,
            Content,
            new Dictionary<string, string> { [key.KeyId] = key.ExportPublicPem() });

        Assert.Equal(TraceSignatureStatus.Verified, check.Status);
        Assert.Empty(check.Problem);
    }

    [Fact]
    public void Editing_the_signed_payload_breaks_the_signature()
    {
        using var key = TraceSigningKey.Create();
        var record = Sign(key, Claim(key));
        var tampered = record with { Payload = record.Payload.Replace("Approved", "Released") };

        var check = TraceApprovalVerifier.Check(
            tampered,
            Content,
            new Dictionary<string, string> { [key.KeyId] = key.ExportPublicPem() });

        Assert.Equal(TraceSignatureStatus.Invalid, check.Status);
    }

    [Fact]
    public void Changing_the_document_after_approval_makes_the_signature_stale()
    {
        using var key = TraceSigningKey.Create();
        var record = Sign(key, Claim(key));

        var check = TraceApprovalVerifier.Check(
            record,
            Content + "one more line\n",
            new Dictionary<string, string> { [key.KeyId] = key.ExportPublicPem() });

        Assert.Equal(TraceSignatureStatus.Stale, check.Status);
    }

    [Fact]
    public void A_key_outside_the_trust_store_is_unverified_rather_than_invalid()
    {
        using var key = TraceSigningKey.Create();
        var record = Sign(key, Claim(key));

        var check = TraceApprovalVerifier.Check(record, Content, new Dictionary<string, string>());

        Assert.Equal(TraceSignatureStatus.Unverified, check.Status);
    }

    [Fact]
    public void An_approved_document_without_a_signature_reports_missing()
    {
        var check = TraceApprovalVerifier.Check(null, Content, new Dictionary<string, string>());

        Assert.Equal(TraceSignatureStatus.Missing, check.Status);
    }

    [Fact]
    public async Task Records_survive_a_store_round_trip_per_document()
    {
        using var temp = new TempDirectory();
        var store = new TraceApprovalStore(temp.Root);
        using var key = store.CreateLocalKey("张工");
        var record = Sign(key, Claim(key));

        await store.AppendAsync(record);

        var latest = await store.ReadLatestAsync("SUP-1-001");
        Assert.NotNull(latest);
        Assert.Equal(record.Payload, latest!.Payload);
        Assert.Single(store.LoadTrustedKeys());
        Assert.Equal("张工", store.TrustedKeyName(key.KeyId));
        Assert.True(File.Exists(Path.Combine(temp.Root, ".polypane", "trace", "approvals", "SUP-1-001.jsonl")));
    }

    [Fact]
    public void A_replaced_public_key_invalidates_the_old_record()
    {
        using var temp = new TempDirectory();
        var store = new TraceApprovalStore(temp.Root);
        using var key = store.CreateLocalKey("张工");
        var record = Sign(key, Claim(key));

        using var replacement = TraceSigningKey.Create();
        store.SaveTrustedKey(key.KeyId, replacement.ExportPublicPem(), "冒名");

        var check = TraceApprovalVerifier.Check(record, Content, store.LoadTrustedKeys());

        Assert.Equal(TraceSignatureStatus.Invalid, check.Status);
    }

    [Fact]
    public void The_key_identifier_follows_the_public_key_material()
    {
        using var key = TraceSigningKey.Create();
        using var reloaded = TraceSigningKey.Load(key.ExportPrivatePem());

        Assert.Equal(key.KeyId, reloaded.KeyId);
        Assert.Equal(key.ExportPublicPem(), reloaded.ExportPublicPem());
    }
}
