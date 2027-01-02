using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// Two writers at the same time used to lose a decision (the record array is rewritten as a whole)
/// and to leave an audit chain that could never verify again (both entries claim the same
/// predecessor). Both failures are silent, which is the worst kind for evidence.
/// </summary>
public sealed class ReqGenConcurrencyTests
{
    private static ReqGenSlots Slots(string id) => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = "Doors lock when the vehicle moves",
        Description = "The body controller shall lock all doors once vehicle speed exceeds 5 km/h.",
        Acceptance = ["All four doors report locked within 200 ms of the trigger."],
        Verification = "test",
        Process = "SYS.2",
        Owner = "zhang"
    };

    private static ReqGenConfirmRequest Request(
        ReqGenSlots slots,
        ReqGenDecisionKind decision = ReqGenDecisionKind.Accept,
        string reason = "") => new()
        {
            Slots = slots,
            Decision = decision,
            Reason = reason,
            Turn = 1,
            SessionId = "2027-01-01T10-22-31Z-7f3a",
            Model = "manual",
            TemplateVersion = "requirement-elicitation/1"
        };

    [Fact]
    public async Task Two_decisions_confirmed_at_once_both_survive_and_the_chain_stays_valid()
    {
        using var temp = new TempDirectory();
        var accept = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);
        var reject = new ReqGenConfirmService(temp.Root, "li", () => DateTimeOffset.UnixEpoch);

        await Task.WhenAll(
            accept.ConfirmAsync(Request(Slots("SYSR-001"))),
            reject.ConfirmAsync(Request(Slots("SYSR-001"), ReqGenDecisionKind.Reject, "The threshold is wrong.")));

        var records = await new ReqGenStore(temp.Root).ReadAsync("SYSR-001");
        Assert.Equal(2, records.Count);
        Assert.Contains(
            records.SelectMany(record => record.Decisions),
            decision => decision.Decision == "rejected" && decision.Reason == "The threshold is wrong.");
        Assert.Contains(records.SelectMany(record => record.Decisions), decision => decision.Decision == "accepted");

        var chain = await new TraceAuditLog(temp.Root).VerifyAsync();
        Assert.True(chain.IsValid, chain.Problem);
        Assert.Equal(2, chain.Count);
    }

    [Fact]
    public async Task A_second_decision_never_rewrites_the_first_file()
    {
        using var temp = new TempDirectory();
        var service = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);

        await service.ConfirmAsync(Request(Slots("SYSR-001")));
        var directory = new ReqGenStore(temp.Root).DirectoryOf("SYSR-001");
        var firstFile = Directory.GetFiles(directory, "*.json").OrderBy(file => file, StringComparer.Ordinal).First();
        var firstBytes = await File.ReadAllBytesAsync(firstFile);

        await service.ConfirmAsync(Request(Slots("SYSR-001"), ReqGenDecisionKind.Reject, "Second thoughts."));

        Assert.Equal(2, Directory.GetFiles(directory, "*.json").Length);
        Assert.Equal(firstBytes, await File.ReadAllBytesAsync(firstFile));
        Assert.Equal(2, (await new ReqGenStore(temp.Root).ReadAsync("SYSR-001")).Count);
    }

    [Fact]
    public async Task Two_requirements_confirmed_at_once_keep_one_continuous_chain()
    {
        using var temp = new TempDirectory();
        var first = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);
        var second = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);

        await Task.WhenAll(
            first.ConfirmAsync(Request(Slots("SYSR-001"))),
            second.ConfirmAsync(Request(Slots("SYSR-002"))));

        var chain = await new TraceAuditLog(temp.Root).VerifyAsync();
        Assert.True(chain.IsValid, chain.Problem);
        Assert.Equal(2, chain.Count);

        var store = new ReqGenStore(temp.Root);
        Assert.Single(await store.ReadAsync("SYSR-001"));
        Assert.Single(await store.ReadAsync("SYSR-002"));
    }
}
