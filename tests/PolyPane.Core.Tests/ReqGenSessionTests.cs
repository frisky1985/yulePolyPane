using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class ReqGenSessionTests
{
    private static ReqGenCompletionSource Replies(params string[] replies)
    {
        var queue = new Queue<string>(replies);
        return (_, _) => Task.FromResult(new AiChatCompletion("fake-model", queue.Dequeue()));
    }

    private static ReqGenSessionEngine Engine(
        TempDirectory temp,
        params string[] replies) =>
        new(temp.Root, replies.Length == 0 ? null : Replies(replies), () => DateTimeOffset.UnixEpoch);

    private static ReqGenSessionStart Start(params string[] parents) => new()
    {
        Process = "SYS.2",
        ItemKind = TraceNodeKind.SystemRequirement,
        Parents = parents,
        CreatedBy = "zhang"
    };

    private static readonly string AskReply =
        """{"action":"ask","question":"What observable outcome proves the doors are locked?"}""";

    private static readonly string ProposalReply = """
        {"action":"propose","slots":{"title":"Doors lock when the vehicle moves","description":"The body controller shall lock all doors above 5 km/h.","acceptance":["All four doors report locked within 200 ms of the trigger."],"verification":"test","owner":"zhang"}}
        """;

    private static readonly string PartialProposalReply = """
        {"action":"propose","slots":{"title":"Doors lock when the vehicle moves","description":"The body controller shall lock all doors above 5 km/h.","verification":"test","owner":"zhang"}}
        """;

    private static void WriteStakeholder(TempDirectory temp, string id) =>
        temp.WriteFile(
            $"requirements/sys.1/{id}.md",
            $$"""
            # Passengers must not open doors while moving

            ```polypane
            {"id":"{{id}}","kind":"StakeholderRequirement","processes":["SYS.1"],"attributes":{"status":"draft","owner":"li","verification":"inspection"},"links":[]}
            ```
            """);

    [Fact]
    public void Only_the_three_documented_actions_are_accepted()
    {
        var ask = ReqGenReplyParser.Parse("""{"action":"ask","question":"Who owns this requirement?"}""");
        Assert.Equal(ReqGenAction.Ask, ask.Action);

        var fenced = ReqGenReplyParser.Parse(
            "```json\n{\"action\":\"summary\",\"summary\":\"Nothing settled yet.\"}\n```");
        Assert.Equal(ReqGenAction.Summary, fenced.Action);

        Assert.Throws<ReqGenReplyException>(() =>
            ReqGenReplyParser.Parse("The requirement should be clearer and more testable."));
        Assert.Throws<ReqGenReplyException>(() =>
            ReqGenReplyParser.Parse("""{"action":"rewrite","text":"better text"}"""));
        Assert.Throws<ReqGenReplyException>(() =>
            ReqGenReplyParser.Parse("""{"question":"Who owns this?"}"""));
        Assert.Throws<ReqGenReplyException>(() =>
            ReqGenReplyParser.Parse("""{"action":"propose","slots":{}}"""));
        Assert.Throws<ReqGenReplyException>(() =>
            ReqGenReplyParser.Parse("""{"action":"propose","slots":{"description":"```polypane\n{}\n```"}}"""));
    }

    [Fact]
    public async Task A_started_session_allocates_the_identifier_and_asks_for_the_first_gaps()
    {
        using var temp = new TempDirectory();
        var engine = Engine(temp, AskReply);

        var session = await engine.StartAsync(Start());

        Assert.Equal("SYSR-001", session.Candidate!.Slots.Id);
        Assert.Equal("SYS.2", session.Process);
        Assert.Equal(ReqGenPrompt.TemplateVersion, session.TemplateVersion);

        var result = await engine.AdvanceAsync(session);

        Assert.Equal(ReqGenAction.Ask, result.Action);
        Assert.Contains("observable outcome", result.Question, StringComparison.Ordinal);
        Assert.False(result.Ready);
        Assert.DoesNotContain("id", result.Missing);
        Assert.Contains("acceptance", result.Missing);
        Assert.Single(result.Session.Turns);
        Assert.Equal("ask", result.Session.Turns[0].Action);
        Assert.Equal("fake-model", result.Session.Turns[0].Model);

        var reloaded = await engine.ResumeAsync(session.SessionId);
        Assert.NotNull(reloaded);
        Assert.Single(reloaded!.Turns);
        Assert.Equal(session.SessionId, reloaded.SessionId);
    }

    [Fact]
    public async Task A_partial_proposal_is_not_ready_and_a_complete_one_is()
    {
        using var temp = new TempDirectory();
        var engine = Engine(temp, PartialProposalReply, ProposalReply);
        var session = await engine.StartAsync(Start());

        var partial = await engine.AdvanceAsync(session);
        Assert.Equal(ReqGenAction.Propose, partial.Action);
        Assert.False(partial.Ready);
        Assert.Equal(ReqGenCandidateStates.Draft, partial.Candidate!.State);
        Assert.Contains(partial.Problems, problem => problem.Field == "acceptance" && problem.IsBlocking);

        var complete = await engine.AdvanceAsync(partial.Session);
        Assert.True(complete.Ready);
        Assert.Equal(ReqGenCandidateStates.Ready, complete.Candidate!.State);
        Assert.Empty(complete.Missing);
        Assert.Equal(
            ReqGenWriter.ContentHash(complete.Candidate.Slots),
            complete.Candidate.ContentHash);
        // The start snapshot plus one candidate per applied proposal.
        Assert.Equal(3, complete.Session.Candidates.Count);
    }

    [Fact]
    public async Task A_link_the_model_invents_is_dropped_and_reported()
    {
        using var temp = new TempDirectory();
        WriteStakeholder(temp, "STKH-001");
        var engine = Engine(temp, """
            {"action":"propose","slots":{"title":"Doors lock when moving","description":"The body controller shall lock all doors above 5 km/h.","acceptance":["All four doors report locked within 200 ms."],"verification":"test","owner":"zhang","links":["STKH-001","STKH-404"]}}
            """);
        var session = await engine.StartAsync(Start("STKH-001"));

        var result = await engine.AdvanceAsync(session);

        Assert.Equal(new[] { "STKH-001" }, result.Candidate!.Slots.Links);
        Assert.Contains(result.Candidate.SuggestedLinks, link => link == "STKH-404");
        var warning = Assert.Single(result.Problems, problem => problem.Field == "links");
        Assert.False(warning.IsBlocking);
        Assert.Contains("STKH-404", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_that_is_not_json_leaves_the_session_untouched()
    {
        using var temp = new TempDirectory();
        var engine = Engine(temp, "Here is a nicer requirement for you.");
        var session = await engine.StartAsync(Start());

        await Assert.ThrowsAsync<ReqGenReplyException>(() => engine.AdvanceAsync(session));

        var stored = await engine.ResumeAsync(session.SessionId);
        Assert.Empty(stored!.Turns);
    }

    [Fact]
    public async Task A_parent_that_does_not_exist_stops_the_session_at_once()
    {
        using var temp = new TempDirectory();
        var engine = Engine(temp);

        await Assert.ThrowsAsync<ArgumentException>(() => engine.StartAsync(Start("STKH-404")));
    }

    [Fact]
    public async Task Without_a_model_the_manual_path_produces_the_same_ready_candidate()
    {
        using var temp = new TempDirectory();
        var engine = Engine(temp);
        Assert.False(engine.UsesAi);
        var session = await engine.StartAsync(Start());

        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.AdvanceAsync(session));

        var result = await engine.ApplyManualAsync(session, new ReqGenSlots
        {
            Id = "SYSR-001",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Doors lock when the vehicle moves",
            Description = "The body controller shall lock all doors above 5 km/h.",
            Acceptance = ["All four doors report locked within 200 ms."],
            Verification = "test",
            Process = "SYS.2",
            Owner = "zhang"
        });

        Assert.True(result.Ready);
        Assert.Equal(ReqGenSessionEngine.ManualModel, result.Model);
        Assert.Equal(ReqGenCandidateStates.Ready, result.Candidate!.State);
        Assert.Equal("manual", result.Session.Turns[0].Action);
    }

    [Fact]
    public async Task A_ready_candidate_can_be_confirmed_and_the_session_survives_a_restart()
    {
        using var temp = new TempDirectory();
        var engine = Engine(temp, ProposalReply);
        var session = await engine.StartAsync(Start());
        var ready = await engine.AdvanceAsync(session);
        Assert.True(ready.Ready);

        var confirmation = await new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch)
            .ConfirmAsync(new ReqGenConfirmRequest
            {
                Slots = ready.Candidate!.Slots,
                SessionId = session.SessionId,
                Model = ready.Model,
                TemplateVersion = session.TemplateVersion,
                Turn = ready.Candidate.Turn
            });

        Assert.True(confirmation.FileWritten);
        Assert.Equal(session.SessionId, confirmation.Record.SessionId);
        Assert.Equal("fake-model", confirmation.Record.Model);
        Assert.Equal("ai", confirmation.Record.GeneratedBy);

        var resumed = await engine.ResumeAsync(session.SessionId);
        Assert.Equal(ReqGenCandidateStates.Ready, resumed!.Candidate!.State);
        Assert.Equal(1, resumed.Candidate.Turn);

        var report = await TraceGate.RunAsync(temp.Root);
        Assert.DoesNotContain(report.Findings, finding => finding.Code == ReqGenGate.MissingCode);
        Assert.DoesNotContain(report.Findings, finding => finding.Code == ReqGenGate.StaleCode);
    }

    [Fact]
    public async Task A_project_without_ai_configuration_offers_no_engine()
    {
        using var temp = new TempDirectory();

        Assert.Null(await ReqGenSessionEngine.CreateForProjectAsync(temp.Root));
    }
}
