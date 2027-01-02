using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// The snapshot is what turns "the hash differs" into "these lines changed". Its file name comes from
/// the record's own documentHash, so these tests also pin that no record field was added for it.
/// </summary>
public sealed class ReqGenSnapshotTests
{
    private static ReqGenSlots Slots() => new()
    {
        Id = "SYSR-001",
        Kind = TraceNodeKind.SystemRequirement,
        Title = "Doors lock when the vehicle moves",
        Description = "The body controller shall lock all doors above 5 km/h.",
        Acceptance = ["All four doors report locked within 200 ms of the trigger."],
        Verification = "test",
        Process = "SYS.2",
        Owner = "zhang"
    };

    private static Task<ReqGenConfirmResult> ConfirmAsync(string root) =>
        new ReqGenConfirmService(root, "zhang", () => DateTimeOffset.UnixEpoch)
            .ConfirmAsync(new ReqGenConfirmRequest { Slots = Slots(), Turn = 1 });

    [Fact]
    public async Task A_confirmation_keeps_the_text_it_bound()
    {
        using var temp = new TempDirectory();
        var result = await ConfirmAsync(temp.Root);

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Missing, check.Status);
        Assert.EndsWith(".md", check.SnapshotPath, StringComparison.Ordinal);
        Assert.Contains("SYSR-001.", check.SnapshotPath, StringComparison.Ordinal);

        var snapshot = File.ReadAllText(Path.Combine(temp.Root, check.SnapshotPath));
        Assert.Equal(await File.ReadAllTextAsync(result.AbsolutePath), snapshot);

        // The record itself gained no field for this: the hash in the record names the file.
        var recordFile = Directory
            .GetFiles(new ReqGenStore(temp.Root).DirectoryOf("SYSR-001"), "*.json")
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal)
            .Last();
        Assert.DoesNotContain(
            "snapshot",
            await File.ReadAllTextAsync(recordFile),
            StringComparison.OrdinalIgnoreCase);

        var diff = await ReqGenRecordCheck.DiffAsync(temp.Root, "SYSR-001");
        Assert.NotNull(diff);
        Assert.False(diff!.HasChanges);
    }

    [Fact]
    public async Task An_edit_after_confirmation_shows_the_lines_that_changed()
    {
        using var temp = new TempDirectory();
        var result = await ConfirmAsync(temp.Root);
        await File.AppendAllTextAsync(result.AbsolutePath, "\nThe doors may also lock at 3 km/h.\n");

        var diff = await ReqGenRecordCheck.DiffAsync(temp.Root, "SYSR-001");

        Assert.NotNull(diff);
        Assert.True(diff!.HasChanges);
        Assert.Contains(diff.Lines, line =>
            line.Kind == TraceDocumentDiffKind.Added &&
            line.Text.Contains("3 km/h", StringComparison.Ordinal));
        Assert.DoesNotContain(diff.Lines, line =>
            line.Kind == TraceDocumentDiffKind.Removed &&
            line.Text.Contains("200 ms", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_record_without_a_snapshot_reports_no_diff_instead_of_inventing_one()
    {
        using var temp = new TempDirectory();
        var result = await ConfirmAsync(temp.Root);
        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        File.Delete(Path.Combine(temp.Root, check.SnapshotPath));
        await File.AppendAllTextAsync(result.AbsolutePath, "\nOne more line.\n");

        Assert.Null(await ReqGenRecordCheck.DiffAsync(temp.Root, "SYSR-001"));
        var after = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Empty(after.SnapshotPath);
    }

    [Fact]
    public async Task A_rejection_keeps_no_snapshot_because_nothing_was_written()
    {
        using var temp = new TempDirectory();
        var service = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);
        await service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = Slots(),
            Decision = ReqGenDecisionKind.Reject,
            Reason = "验收准则不可判定",
            Turn = 1
        });

        Assert.Null(await ReqGenRecordCheck.DiffAsync(temp.Root, "SYSR-001"));
    }

    [Fact]
    public async Task Re_confirming_a_new_version_keeps_the_previous_snapshot()
    {
        using var temp = new TempDirectory();
        var service = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);
        var first = await service.ConfirmAsync(new ReqGenConfirmRequest { Slots = Slots(), Turn = 1 });
        var read = ReqGenSlotsReader.ReadFile(first.AbsolutePath, "SYSR-001");
        await File.AppendAllTextAsync(first.AbsolutePath, "\nThe doors may also lock at 3 km/h.\n");

        await service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = read.Slots!,
            DocumentReviewedInPlace = true,
            ExpectedDocumentHash = ReqGenWriter.DocumentHashOfFile(first.AbsolutePath),
            Turn = 2
        });

        var directory = Path.Combine(temp.Root, ".polypane", "trace", "reqgen");
        var snapshots = Directory.GetFiles(directory, "SYSR-001.*.md");
        Assert.Equal(2, snapshots.Length);
        Assert.False((await ReqGenRecordCheck.DiffAsync(temp.Root, "SYSR-001"))!.HasChanges);
    }
}
