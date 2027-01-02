using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// Re-confirming a stale requirement means reading the text that is on disk, not asking a model for a
/// new proposal. These tests pin the two halves of that: the file reads back into the same slots, and
/// the confirmation binds the bytes without rewriting them.
/// </summary>
public sealed class ReqGenSlotsReaderTests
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
        Owner = "zhang",
        Links = ["STKH-001"],
        Rationale = "Prevents passengers from opening a door while the vehicle is moving."
    };

    [Fact]
    public void A_rendered_requirement_reads_back_into_the_same_slots()
    {
        var slots = Slots();
        var read = ReqGenSlotsReader.Read(ReqGenWriter.Render(slots));

        Assert.True(read.IsSuccess);
        var parsed = read.Slots!;
        Assert.Equal(slots.Id, parsed.Id);
        Assert.Equal(slots.Kind, parsed.Kind);
        Assert.Equal(slots.Title, parsed.Title);
        Assert.Equal(slots.Description, parsed.Description);
        Assert.Equal(slots.Acceptance, parsed.Acceptance);
        Assert.Equal(slots.Verification, parsed.Verification);
        Assert.Equal(slots.Process, parsed.Process);
        Assert.Equal(slots.Owner, parsed.Owner);
        Assert.Equal(slots.Links, parsed.Links);
        Assert.Equal(slots.Rationale, parsed.Rationale);
        Assert.Equal(ReqGenWriter.ContentHash(slots), ReqGenWriter.ContentHash(parsed));
    }

    [Fact]
    public void A_file_without_an_item_block_is_refused_instead_of_guessed()
    {
        var read = ReqGenSlotsReader.Read("# Doors\n\nSome prose without a polypane block.\n");

        Assert.False(read.IsSuccess);
        Assert.Contains("polypane", read.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_that_documents_another_identifier_is_refused()
    {
        var read = ReqGenSlotsReader.Read(ReqGenWriter.Render(Slots()), "SYSR-002");

        Assert.False(read.IsSuccess);
        Assert.Contains("SYSR-001", read.Problem, StringComparison.Ordinal);
    }

    private static void WriteStakeholder(TempDirectory temp) =>
        temp.WriteFile(
            "requirements/sys.1/STKH-001.md",
            """
            # Passengers must not open doors while moving

            ```polypane
            {"id":"STKH-001","kind":"StakeholderRequirement","processes":["SYS.1"],"attributes":{"status":"draft","owner":"li","verification":"inspection"},"links":[]}
            ```
            """);

    private static void CreateKey(TempDirectory temp)
    {
        using var key = new TraceApprovalStore(temp.Root).CreateLocalKey("zhang");
    }

    [Fact]
    public async Task Re_confirming_an_edited_requirement_binds_the_bytes_and_leaves_them_alone()
    {
        using var temp = new TempDirectory();
        WriteStakeholder(temp);
        CreateKey(temp);
        var service = new ReqGenConfirmService(temp.Root, "zhang");
        var first = await service.ConfirmAsync(new ReqGenConfirmRequest { Slots = Slots(), Turn = 1 });

        // Someone edits the body after confirmation: the record is now stale.
        await File.AppendAllTextAsync(first.AbsolutePath, "\nThe doors may also lock at 3 km/h.\n");
        var stale = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Stale, stale.Status);

        var read = ReqGenSlotsReader.ReadFile(first.AbsolutePath, "SYSR-001");
        Assert.True(read.IsSuccess);
        var bytesBefore = await File.ReadAllBytesAsync(first.AbsolutePath);

        var reconfirmed = await service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = read.Slots!,
            DocumentReviewedInPlace = true,
            ExpectedDocumentHash = ReqGenWriter.DocumentHashOfFile(first.AbsolutePath),
            Turn = 2
        });

        Assert.Equal(ReqGenWriter.DocumentHashOfFile(first.AbsolutePath), reconfirmed.Record.DocumentHash);
        Assert.Equal(bytesBefore, await File.ReadAllBytesAsync(first.AbsolutePath));

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Verified, check.Status);
    }

    [Fact]
    public async Task Re_confirming_refuses_a_file_that_changed_after_it_was_read()
    {
        using var temp = new TempDirectory();
        WriteStakeholder(temp);
        CreateKey(temp);
        var service = new ReqGenConfirmService(temp.Root, "zhang");
        var first = await service.ConfirmAsync(new ReqGenConfirmRequest { Slots = Slots(), Turn = 1 });
        var read = ReqGenSlotsReader.ReadFile(first.AbsolutePath, "SYSR-001");
        var hashOnScreen = ReqGenWriter.DocumentHashOfFile(first.AbsolutePath);

        // Edited between review and accept: the reviewer never saw this text.
        await File.AppendAllTextAsync(first.AbsolutePath, "\nOne more line nobody reviewed.\n");

        await Assert.ThrowsAsync<ReqGenWriteConflictException>(() => service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = read.Slots!,
            DocumentReviewedInPlace = true,
            ExpectedDocumentHash = hashOnScreen,
            Turn = 2
        }));
    }
}
