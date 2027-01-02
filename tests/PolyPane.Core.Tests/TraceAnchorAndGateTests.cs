using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceAnchorAndGateTests
{
    private const string ApprovedDocument = """
        ```polypane-doc
        {"id":"SUP-1-001","title":"Plan","version":"v1.0","status":"Approved","owner":"qa","approvedBy":"lead"}
        ```
        """;

    private static async Task<TraceAnchorRecord> CaptureAsync(string root, TraceSigningKey? key = null) =>
        await TraceAuditAnchors.CaptureAsync(root, key);

    private static TraceAnchorCheck Check(
        TraceAnchorRecord? record,
        IReadOnlyList<TraceAuditEntry> entries,
        IReadOnlyDictionary<string, string>? keys = null) =>
        TraceAnchorVerifier.Check(record, entries, keys ?? new Dictionary<string, string>());

    private static async Task<List<TraceAuditEntry>> EntriesAsync(string root) =>
        [.. (await new TraceAuditLog(root).ReadAsync(int.MaxValue)).OrderBy(entry => entry.Sequence)];

    [Fact]
    public async Task Appending_after_an_anchor_still_verifies_because_only_the_pinned_prefix_counts()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);
        await log.AppendAsync("baseline.freeze", "B-1", "first", DateTimeOffset.UnixEpoch);
        using var key = TraceSigningKey.Create();
        var anchor = await CaptureAsync(temp.Root, key);
        await log.AppendAsync("document.sign", "SUP-1-001", "later work", DateTimeOffset.UnixEpoch);

        var check = Check(
            anchor,
            await EntriesAsync(temp.Root),
            new Dictionary<string, string> { [key.KeyId] = key.ExportPublicPem() });

        Assert.Equal(TraceAnchorStatus.Verified, check.Status);
    }

    [Fact]
    public async Task Rewriting_a_pinned_entry_reports_a_broken_chain()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);
        await log.AppendAsync("baseline.freeze", "B-1", "first", DateTimeOffset.UnixEpoch);
        using var key = TraceSigningKey.Create();
        var anchor = await CaptureAsync(temp.Root, key);

        var entryFile = Directory.GetFiles(new TraceAuditLog(temp.Root).EntryDirectory, "*.json").Single();
        await File.WriteAllTextAsync(
            entryFile,
            (await File.ReadAllTextAsync(entryFile)).Replace("first", "silently changed", StringComparison.Ordinal));

        var check = Check(
            anchor,
            await EntriesAsync(temp.Root),
            new Dictionary<string, string> { [key.KeyId] = key.ExportPublicPem() });

        Assert.Equal(TraceAnchorStatus.Broken, check.Status);
    }

    [Fact]
    public async Task An_anchor_signed_by_an_unregistered_key_is_unverified()
    {
        using var temp = new TempDirectory();
        await new TraceAuditLog(temp.Root).AppendAsync("baseline.freeze", "B-1", "first", DateTimeOffset.UnixEpoch);
        using var key = TraceSigningKey.Create();
        var anchor = await CaptureAsync(temp.Root, key);

        var check = Check(anchor, await EntriesAsync(temp.Root));

        Assert.Equal(TraceAnchorStatus.Unverified, check.Status);
    }

    [Fact]
    public async Task Without_an_anchor_the_chain_is_only_reported_as_unanchored()
    {
        using var temp = new TempDirectory();
        await new TraceAuditLog(temp.Root).AppendAsync("baseline.freeze", "B-1", "first", DateTimeOffset.UnixEpoch);

        Assert.Equal(
            TraceAnchorStatus.Missing,
            TraceAnchorVerifier.Check(null, await EntriesAsync(temp.Root), new Dictionary<string, string>()).Status);
    }

    [Fact]
    public async Task The_gate_passes_a_project_whose_chain_is_anchored()
    {
        using var temp = new TempDirectory();
        await new TraceAuditLog(temp.Root).AppendAsync("baseline.freeze", "B-1", "first", DateTimeOffset.UnixEpoch);
        new TraceAnchorStore(temp.Root).Write(await CaptureAsync(temp.Root));

        var report = await TraceGate.RunAsync(temp.Root);

        Assert.True(report.Pass);
        Assert.Equal(0, report.ErrorCount);
    }

    [Fact]
    public async Task The_gate_blocks_an_approved_document_edited_after_it_was_signed()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/sup.md", ApprovedDocument);
        var store = new TraceApprovalStore(temp.Root);
        using var key = store.CreateLocalKey("lead");
        var path = Path.Combine(temp.Root, "docs", "sup.md");
        var content = await File.ReadAllTextAsync(path);
        var claim = new TraceApprovalClaim
        {
            DocumentId = "SUP-1-001",
            Version = "v1.0",
            ContentHash = TraceApprovalClaims.ContentHash(content),
            Decision = "Approved",
            Actor = "lead",
            At = "2027-01-01T09:00:00Z",
            KeyId = key.KeyId
        };
        var payload = TraceApprovalClaims.Canonicalize(claim);
        await store.AppendAsync(new TraceApprovalRecord(payload, key.Sign(payload)));

        var clean = await TraceGate.RunAsync(temp.Root);
        Assert.True(clean.Pass, string.Join(" · ", clean.Findings.Select(finding => finding.Message)));

        await File.AppendAllTextAsync(path, "\nEdited after approval.\n");

        var stale = await TraceGate.RunAsync(temp.Root);
        Assert.False(stale.Pass);
        Assert.Contains(stale.Findings, finding => finding.Code == "approval.stale" && finding.IsError);
    }

    [Fact]
    public void The_write_guard_refuses_a_file_that_changed_after_it_was_read()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/sup.md", "first version\n");
        var path = Path.Combine(temp.Root, "docs", "sup.md");
        var expected = TraceWriteGuard.HashFile(path);

        Assert.True(TraceWriteGuard.StillMatches(path, expected));

        File.WriteAllText(path, "someone else edited this\n");

        Assert.False(TraceWriteGuard.StillMatches(path, expected));
        Assert.True(TraceWriteGuard.StillMatches(path, TraceWriteGuard.HashFile(path)));
    }

    [Fact]
    public void An_absent_expectation_leaves_the_write_unprotected_on_purpose()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/new.md", "created by the template\n");

        Assert.True(TraceWriteGuard.StillMatches(Path.Combine(temp.Root, "docs", "new.md"), string.Empty));
        Assert.False(TraceWriteGuard.StillMatches(Path.Combine(temp.Root, "docs", "missing.md"), "abc"));
    }

    [Fact]
    public async Task The_gate_blocks_a_tampered_audit_log()
    {
        using var temp = new TempDirectory();
        await new TraceAuditLog(temp.Root).AppendAsync("baseline.freeze", "B-1", "first", DateTimeOffset.UnixEpoch);
        var log = new TraceAuditLog(temp.Root);
        var entryFile = Directory.GetFiles(log.EntryDirectory, "*.json").Single();
        await File.WriteAllTextAsync(
            Path.Combine(log.EntryDirectory, "0000000009-tampered.json"),
            (await File.ReadAllTextAsync(entryFile)).Replace("first", "changed", StringComparison.Ordinal));

        var report = await TraceGate.RunAsync(temp.Root);

        Assert.False(report.Pass);
        Assert.Contains(report.Findings, finding => finding.Code == "audit.chain");
    }
}
