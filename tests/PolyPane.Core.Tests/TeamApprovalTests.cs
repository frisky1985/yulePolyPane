using System.Net;
using PolyPane.Core.Team;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TeamRoleTests
{
    [Theory]
    [InlineData("viewer", TeamRole.Viewer)]
    [InlineData("Reviewer", TeamRole.Reviewer)]
    [InlineData(" ADMIN ", TeamRole.Admin)]
    [InlineData("auditor", TeamRole.Admin)]
    [InlineData(null, TeamRole.Admin)]
    public void Roles_parse_case_insensitively_and_fall_back_to_admin(string? value, TeamRole expected) =>
        Assert.Equal(expected, TeamRoles.Parse(value));

    [Fact]
    public void Viewer_is_read_only_and_reviewers_can_act()
    {
        Assert.False(TeamPermissions.CanPushSnapshot(TeamRole.Viewer));
        Assert.False(TeamPermissions.CanSubmitApproval(TeamRole.Viewer));
        Assert.False(TeamPermissions.CanDecideApproval(TeamRole.Viewer));

        foreach (var role in new[] { TeamRole.Reviewer, TeamRole.Admin })
        {
            Assert.True(TeamPermissions.CanPushSnapshot(role));
            Assert.True(TeamPermissions.CanSubmitApproval(role));
            Assert.True(TeamPermissions.CanDecideApproval(role));
        }

        Assert.Equal("reviewer", TeamRoles.ToHeaderValue(TeamRole.Reviewer));
    }
}

public sealed class ApprovalWorkflowTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Submit_moves_a_draft_to_pending_and_stamps_the_submission()
    {
        var transition = ApprovalWorkflow.Submit(Draft(), TeamRole.Reviewer, Start.AddMinutes(1));

        Assert.True(transition.Success);
        Assert.Equal(ApprovalState.Pending, transition.Request!.State);
        Assert.Equal(Start.AddMinutes(1), transition.Request.SubmittedAt);
    }

    [Fact]
    public void Submit_rejects_viewers_and_requests_that_are_not_drafts()
    {
        Assert.False(ApprovalWorkflow.Submit(Draft(), TeamRole.Viewer, Start).Success);

        var pending = ApprovalWorkflow.Submit(Draft(), TeamRole.Reviewer, Start).Request!;
        Assert.False(ApprovalWorkflow.Submit(pending, TeamRole.Reviewer, Start).Success);
    }

    [Fact]
    public void Approve_and_reject_move_a_pending_request()
    {
        var pending = Pending();
        var approved = ApprovalWorkflow.Decide(
            pending,
            TeamRole.Reviewer,
            new ApprovalDecision { Approve = true, Actor = "Mia" },
            Start.AddMinutes(2));

        Assert.True(approved.Success);
        Assert.Equal(ApprovalState.Approved, approved.Request!.State);
        Assert.Equal("Mia", approved.Request.DecidedBy);
        Assert.Equal(Start.AddMinutes(2), approved.Request.DecidedAt);

        var rejected = ApprovalWorkflow.Decide(
            pending,
            TeamRole.Admin,
            new ApprovalDecision { Approve = false, Actor = "Noah", Note = " Missing test evidence. " },
            Start.AddMinutes(3));

        Assert.True(rejected.Success);
        Assert.Equal(ApprovalState.Rejected, rejected.Request!.State);
        Assert.Equal("Missing test evidence.", rejected.Request.Note);
    }

    [Fact]
    public void Four_eyes_blocks_self_approval_and_illegal_decisions()
    {
        var pending = Pending();

        Assert.False(ApprovalWorkflow.Decide(
            pending,
            TeamRole.Admin,
            new ApprovalDecision { Approve = true, Actor = "Ada" },
            Start).Success);
        Assert.False(ApprovalWorkflow.Decide(
            pending,
            TeamRole.Admin,
            new ApprovalDecision { Approve = true, Actor = " " },
            Start).Success);
        Assert.False(ApprovalWorkflow.Decide(
            pending,
            TeamRole.Viewer,
            new ApprovalDecision { Approve = true, Actor = "Mia" },
            Start).Success);
        Assert.False(ApprovalWorkflow.Decide(
            pending with { State = ApprovalState.Approved },
            TeamRole.Admin,
            new ApprovalDecision { Approve = true, Actor = "Mia" },
            Start).Success);
    }

    [Fact]
    public void Only_the_submitter_can_withdraw_a_pending_request()
    {
        var pending = Pending();

        Assert.False(ApprovalWorkflow.Withdraw(pending, "Mia", Start).Success);

        var withdrawn = ApprovalWorkflow.Withdraw(pending, "Ada", Start.AddMinutes(1));
        Assert.True(withdrawn.Success);
        Assert.Equal(ApprovalState.Withdrawn, withdrawn.Request!.State);
        Assert.Equal(Start.AddMinutes(1), withdrawn.Request.DecidedAt);
        Assert.False(ApprovalWorkflow.Withdraw(
            pending with { State = ApprovalState.Approved },
            "Ada",
            Start).Success);
    }

    private static ApprovalRequest Draft() => ApprovalRequest.CreateDraft(
        new ApprovalSubmission
        {
            ProjectId = "demo",
            Kind = ApprovalKind.BaselineFreeze,
            Title = "Freeze a baseline",
            SubmittedBy = "Ada",
            Revision = "abc123"
        },
        Start);

    private static ApprovalRequest Pending() =>
        ApprovalWorkflow.Submit(Draft(), TeamRole.Reviewer, Start).Request!;
}

public sealed class ApprovalGateTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_approval_covers_one_action_project_and_revision()
    {
        var approved = Request(ApprovalState.Approved, "abc123", "demo", ApprovalKind.BaselineFreeze);

        Assert.True(ApprovalGate.Evaluate(ApprovalKind.BaselineFreeze, "demo", "abc123", [approved]).Allowed);
        Assert.False(ApprovalGate.Evaluate(ApprovalKind.BaselineFreeze, "demo", "def456", [approved]).Allowed);
        Assert.False(ApprovalGate.Evaluate(ApprovalKind.ReqifExport, "demo", "abc123", [approved]).Allowed);
        Assert.False(ApprovalGate.Evaluate(ApprovalKind.BaselineFreeze, "other", "abc123", [approved]).Allowed);
        Assert.True(ApprovalGate.Evaluate(
            ApprovalKind.BaselineFreeze,
            "demo",
            "abc123",
            [approved with { Revision = string.Empty }]).Allowed);
    }

    [Fact]
    public void A_document_approval_covers_one_subject_and_revision()
    {
        var approved = Request(ApprovalState.Approved, "abc123", "demo", ApprovalKind.DocumentApproval) with
        {
            Subject = "SUP7-DOC"
        };

        Assert.True(ApprovalGate.Evaluate(
            ApprovalKind.DocumentApproval, "demo", "abc123", [approved], "SUP7-DOC").Allowed);
        Assert.False(ApprovalGate.Evaluate(
            ApprovalKind.DocumentApproval, "demo", "abc123", [approved], "MAN5-RISK").Allowed);
        Assert.False(ApprovalGate.Evaluate(
            ApprovalKind.DocumentApproval, "demo", "def456", [approved], "SUP7-DOC").Allowed);

        var legacy = Request(ApprovalState.Approved, "abc123#SUP7-DOC", "demo", ApprovalKind.DocumentApproval);
        Assert.True(ApprovalGate.Evaluate(
            ApprovalKind.DocumentApproval, "demo", "abc123", [legacy], "SUP7-DOC").Allowed);
        Assert.False(ApprovalGate.Evaluate(
            ApprovalKind.DocumentApproval, "demo", "abc123", [legacy], "MAN5-RISK").Allowed);
    }

    [Fact]
    public void Pending_rejected_and_missing_requests_block_with_a_reason()
    {
        var pending = Request(ApprovalState.Pending, "abc123", "demo", ApprovalKind.BaselineFreeze);
        var pendingGate = ApprovalGate.Evaluate(ApprovalKind.BaselineFreeze, "demo", "abc123", [pending]);
        Assert.False(pendingGate.Allowed);
        Assert.Contains("Awaiting a decision", pendingGate.Reason, StringComparison.Ordinal);
        Assert.Equal(pending.Id, pendingGate.Request?.Id);

        var rejected = pending with
        {
            State = ApprovalState.Rejected,
            Note = "Missing evidence.",
            DecidedBy = "Noah",
            DecidedAt = Start
        };
        var rejectedGate = ApprovalGate.Evaluate(ApprovalKind.BaselineFreeze, "demo", "abc123", [rejected]);
        Assert.False(rejectedGate.Allowed);
        Assert.Contains("Missing evidence.", rejectedGate.Reason, StringComparison.Ordinal);

        var empty = ApprovalGate.Evaluate(ApprovalKind.BaselineFreeze, "demo", "abc123", []);
        Assert.False(empty.Allowed);
        Assert.Contains("No approval was requested", empty.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_newer_approval_wins_over_an_older_rejection()
    {
        var rejected = Request(ApprovalState.Rejected, "abc123", "demo", ApprovalKind.ReqifExport) with
        {
            SubmittedAt = Start,
            DecidedAt = Start.AddMinutes(1)
        };
        var approved = Request(ApprovalState.Approved, "abc123", "demo", ApprovalKind.ReqifExport) with
        {
            SubmittedAt = Start.AddMinutes(5),
            DecidedAt = Start.AddMinutes(6)
        };

        var gate = ApprovalGate.Evaluate(ApprovalKind.ReqifExport, "demo", "abc123", [rejected, approved]);

        Assert.True(gate.Allowed);
        Assert.Equal(approved.Id, gate.Request?.Id);
    }

    private static ApprovalRequest Request(
        ApprovalState state,
        string revision,
        string projectId,
        ApprovalKind kind) => new()
    {
        Id = Guid.NewGuid().ToString("N")[..12],
        ProjectId = projectId,
        Kind = kind,
        Title = ApprovalKinds.Describe(kind),
        Revision = revision,
        State = state,
        SubmittedBy = "Ada",
        SubmittedAt = Start
    };
}

public sealed class InMemoryApprovalStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Store_filters_by_project_and_state_newest_first()
    {
        var store = new InMemoryApprovalStore();
        await store.AddAsync(Request("a", "demo", ApprovalState.Pending, Start));
        await store.AddAsync(Request("b", "demo", ApprovalState.Approved, Start.AddMinutes(1)));
        await store.AddAsync(Request("c", "other", ApprovalState.Pending, Start.AddMinutes(2)));

        var demo = await store.ListAsync("demo");
        var pending = await store.ListAsync(state: ApprovalState.Pending);

        Assert.Equal(["b", "a"], demo.Select(request => request.Id));
        Assert.Equal(["c", "a"], pending.Select(request => request.Id));
        Assert.Single(await store.ListAsync("demo", ApprovalState.Approved));
    }

    [Fact]
    public async Task Try_update_only_succeeds_while_the_expected_state_still_holds()
    {
        var store = new InMemoryApprovalStore();
        var pending = Request("a", "demo", ApprovalState.Pending, Start);
        await store.AddAsync(pending);

        var approved = pending with { State = ApprovalState.Approved, DecidedBy = "Mia", DecidedAt = Start };
        Assert.True(await store.TryUpdateAsync(approved, ApprovalState.Pending));
        Assert.False(await store.TryUpdateAsync(approved, ApprovalState.Pending));
        Assert.Equal(ApprovalState.Approved, (await store.GetAsync("a"))!.State);
        Assert.Null(await store.GetAsync("missing"));
    }

    private static ApprovalRequest Request(
        string id,
        string projectId,
        ApprovalState state,
        DateTimeOffset submittedAt) => new()
    {
        Id = id,
        ProjectId = projectId,
        Kind = ApprovalKind.BaselineFreeze,
        Title = "Freeze a baseline",
        State = state,
        SubmittedBy = "Ada",
        SubmittedAt = submittedAt
    };
}

public sealed class ApprovalClientTests
{
    [Fact]
    public async Task Submit_posts_to_the_approval_route_with_the_role_header()
    {
        var handler = new RecordingHandler(HttpStatusCode.Created, """
            {"id":"abc123","projectId":"demo","kind":"BaselineFreeze","state":"Pending",
             "title":"Freeze a baseline","submittedBy":"Ada","submittedAt":"2026-12-25T03:00:00+00:00"}
            """);
        using var client = new TeamServerClient(
            new HttpClient(handler),
            new Uri("http://team.local:5290/"),
            "secret-token",
            TeamRole.Reviewer);

        var result = await client.SubmitApprovalAsync(new ApprovalSubmission
        {
            ProjectId = "demo",
            Kind = ApprovalKind.BaselineFreeze,
            Title = "Freeze a baseline",
            SubmittedBy = "Ada",
            Revision = "abc123"
        });

        Assert.True(result.Success);
        Assert.Equal(ApprovalState.Pending, result.Request!.State);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://team.local:5290/api/approvals", request.Uri);
        Assert.Equal("reviewer", request.Role);
        Assert.Equal("Bearer secret-token", request.Authorization);
        Assert.Contains("\"submittedBy\": \"Ada\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"BaselineFreeze\"", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decide_posts_the_decision_and_turns_errors_into_messages()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """
            {"id":"abc123","projectId":"demo","kind":"BaselineFreeze","state":"Approved",
             "title":"Freeze a baseline","submittedBy":"Ada","submittedAt":"2026-12-25T03:00:00+00:00",
             "decidedBy":"Mia","decidedAt":"2026-12-25T03:05:00+00:00"}
            """);
        using var client = new TeamServerClient(new HttpClient(handler), new Uri("http://team.local:5290/"));

        var result = await client.DecideApprovalAsync("abc123", approve: true, actor: "Mia");

        Assert.True(result.Success);
        Assert.Equal(ApprovalState.Approved, result.Request!.State);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://team.local:5290/api/approvals/abc123/decide", request.Uri);
        Assert.Contains("\"actor\": \"Mia\"", request.Body, StringComparison.Ordinal);

        var failing = new RecordingHandler(HttpStatusCode.BadRequest, """{"error":"Four-eyes."}""");
        using var rejectedClient = new TeamServerClient(
            new HttpClient(failing),
            new Uri("http://team.local:5290/"));
        var failed = await rejectedClient.DecideApprovalAsync("abc123", approve: true, actor: "Ada");
        Assert.False(failed.Success);
        Assert.Contains("400", failed.Message, StringComparison.Ordinal);
        Assert.Contains("Four-eyes.", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_requests_a_project_filter_and_reads_the_requests()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """
            [{"id":"abc123","projectId":"demo","kind":"ReqifExport","state":"Pending",
              "title":"Export ReqIF","submittedBy":"Ada","submittedAt":"2026-12-25T03:00:00+00:00"}]
            """);
        using var client = new TeamServerClient(new HttpClient(handler), new Uri("http://team.local:5290/"));

        var requests = await client.ListApprovalsAsync("demo", ApprovalState.Pending);

        Assert.Single(requests);
        Assert.Equal(ApprovalKind.ReqifExport, requests[0].Kind);
        Assert.Equal(
            "http://team.local:5290/api/approvals?projectId=demo&state=Pending",
            Assert.Single(handler.Requests).Uri);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public RecordingHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public List<(HttpMethod Method, string Uri, string Authorization, string Role, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var role = request.Headers.TryGetValues(TeamRoles.HeaderName, out var values)
                ? string.Join(",", values)
                : string.Empty;
            Requests.Add((
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString() ?? string.Empty,
                role,
                body));
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
