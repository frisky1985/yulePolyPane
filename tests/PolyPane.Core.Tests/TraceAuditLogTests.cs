using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceAuditLogTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Entries_are_appended_in_sequence_and_newest_first()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);

        var first = await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-1", "2 nodes", At, "tester");
        var second = await log.AppendAsync(TraceAuditActions.DiffExport, "BL-1..BL-2", "diff.html", At.AddMinutes(1), "tester");

        Assert.Equal(1, first.Sequence);
        Assert.Equal(2, second.Sequence);
        Assert.Equal(first.Hash, second.PreviousHash);
        Assert.Equal(2, Directory.GetFiles(log.EntryDirectory, "*.json").Length);

        var entries = await log.ReadAsync();
        Assert.Equal(2, entries.Count);
        Assert.Equal(2, entries[0].Sequence);
        Assert.Equal(1, entries[1].Sequence);
        Assert.Equal("tester", entries[0].Actor);
    }

    [Fact]
    public async Task Every_entry_lands_in_its_own_file()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);

        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-1", "first", At, "tester");
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-2", "second", At.AddMinutes(1), "tester");

        Assert.Equal(2, Directory.GetFiles(log.EntryDirectory, "*.json").Length);
        Assert.False(File.Exists(log.FilePath));
    }

    [Fact]
    public async Task Verification_passes_for_a_clean_chain_and_defaults_the_actor()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);

        var entry = await log.AppendAsync(TraceAuditActions.DocumentSave, "sys.md", "14 lines", At);
        await log.AppendAsync(TraceAuditActions.ImpactExport, "BL-1", "impact.pdf", At.AddMinutes(1));

        Assert.False(string.IsNullOrWhiteSpace(entry.Actor));
        var verification = await log.VerifyAsync();
        Assert.True(verification.IsValid);
        Assert.Equal(2, verification.Count);
        Assert.Null(verification.BrokenSequence);
    }

    [Fact]
    public async Task Empty_log_verifies()
    {
        using var temp = new TempDirectory();

        var verification = await new TraceAuditLog(temp.Root).VerifyAsync();

        Assert.True(verification.IsValid);
        Assert.Equal(0, verification.Count);
        Assert.Empty(await new TraceAuditLog(temp.Root).ReadAsync());
    }

    [Fact]
    public async Task Tampered_entries_break_the_chain_at_the_changed_sequence()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-1", "first", At, "tester");
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-2", "second", At.AddMinutes(1), "tester");
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-3", "third", At.AddMinutes(2), "tester");

        var entryFile = Directory.GetFiles(log.EntryDirectory, "0000000003-*.json").Single();
        var text = await File.ReadAllTextAsync(entryFile);
        await File.WriteAllTextAsync(
            entryFile,
            text.Replace("\"actor\":\"tester\"", "\"actor\":\"intruder\"", StringComparison.Ordinal));

        var verification = await log.VerifyAsync();

        Assert.False(verification.IsValid);
        Assert.Equal(3, verification.BrokenSequence);
        Assert.Contains("hash", verification.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Removed_entries_are_reported_as_a_missing_predecessor()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-1", string.Empty, At, "tester");
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-2", string.Empty, At.AddMinutes(1), "tester");
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-3", string.Empty, At.AddMinutes(2), "tester");

        File.Delete(Directory.GetFiles(log.EntryDirectory, "0000000002-*.json").Single());

        var verification = await log.VerifyAsync();

        Assert.False(verification.IsValid);
        Assert.Equal(3, verification.BrokenSequence);
        Assert.Contains("previous hash", verification.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Two_entries_claiming_the_same_predecessor_are_reported_as_a_fork()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);
        var first = await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-1", string.Empty, At, "zhang");
        await log.AppendAsync(TraceAuditActions.BaselineFreeze, "BL-2", "mine", At.AddMinutes(1), "zhang");

        // What a merge of two branches produces: the same predecessor, two successors.
        var other = new TraceAuditEntry
        {
            Sequence = first.Sequence + 1,
            At = At.AddMinutes(2),
            Action = TraceAuditActions.BaselineFreeze,
            Target = "BL-2",
            Detail = "theirs",
            Actor = "li",
            PreviousHash = first.Hash,
            Hash = string.Empty
        };
        other = other with { Hash = TraceAuditLog.ComputeHash(other) };
        await File.WriteAllTextAsync(
            Path.Combine(log.EntryDirectory, $"0000000002-{other.Hash[..8]}.json"),
            System.Text.Json.JsonSerializer.Serialize(other));

        var verification = await log.VerifyAsync();

        Assert.False(verification.IsValid);
        Assert.Contains("same predecessor", verification.Problem, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("li", verification.Problem, StringComparison.Ordinal);
        Assert.Contains("zhang", verification.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_appends_keep_the_chain_continuous()
    {
        using var temp = new TempDirectory();
        var log = new TraceAuditLog(temp.Root);

        var tasks = Enumerable.Range(0, 20)
            .Select(index => log.AppendAsync(
                TraceAuditActions.ImpactCompare,
                $"BL-{index}",
                "concurrent",
                At.AddSeconds(index),
                "tester"));
        var entries = await Task.WhenAll(tasks);

        Assert.Equal(
            Enumerable.Range(1, 20).Select(value => (long)value),
            entries.Select(entry => entry.Sequence).OrderBy(value => value));
        var verification = await log.VerifyAsync();
        Assert.True(verification.IsValid);
        Assert.Equal(20, verification.Count);
    }
}
