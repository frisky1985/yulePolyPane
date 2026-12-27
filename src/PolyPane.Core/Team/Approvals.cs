namespace PolyPane.Core.Team;

/// <summary>Actions that can be gated by an approval instead of being done directly.</summary>
public enum ApprovalKind
{
    BaselineFreeze,
    ReqifExport,
    DocumentApproval
}

public enum ApprovalState
{
    Draft,
    Pending,
    Approved,
    Rejected,
    Withdrawn
}

public static class ApprovalKinds
{
    public static string Describe(ApprovalKind kind) => kind switch
    {
        ApprovalKind.BaselineFreeze => "Freeze a baseline",
        ApprovalKind.ReqifExport => "Export ReqIF",
        ApprovalKind.DocumentApproval => "Approve a document",
        _ => kind.ToString()
    };

    public static ApprovalKind Parse(string? value) =>
        Enum.TryParse<ApprovalKind>(value, ignoreCase: true, out var kind) ? kind : ApprovalKind.BaselineFreeze;
}

/// <summary>What the desktop posts to request a decision; the server assigns the id.</summary>
public sealed record ApprovalSubmission
{
    public required string ProjectId { get; init; }

    public required ApprovalKind Kind { get; init; }

    public required string Title { get; init; }

    public required string SubmittedBy { get; init; }

    public string Detail { get; init; } = string.Empty;

    /// <summary>Revision the approval is requested for; an empty value covers any revision.</summary>
    public string Revision { get; init; } = string.Empty;

    /// <summary>
    /// Object inside the project the approval is about, such as a document id.
    /// Empty keeps the approval project-wide for the requested revision.
    /// </summary>
    public string Subject { get; init; } = string.Empty;
}

public sealed record ApprovalRequest
{
    public required string Id { get; init; }

    public required string ProjectId { get; init; }

    public required ApprovalKind Kind { get; init; }

    public required string Title { get; init; }

    public string Detail { get; init; } = string.Empty;

    public string Revision { get; init; } = string.Empty;

    /// <summary>Document id or other object the approval covers; empty means project-wide.</summary>
    public string Subject { get; init; } = string.Empty;

    public ApprovalState State { get; init; } = ApprovalState.Draft;

    public required string SubmittedBy { get; init; }

    public DateTimeOffset SubmittedAt { get; init; }

    public string DecidedBy { get; init; } = string.Empty;

    public DateTimeOffset? DecidedAt { get; init; }

    public string Note { get; init; } = string.Empty;

    /// <summary>Builds the local draft; <see cref="ApprovalWorkflow.Submit"/> turns it into a request.</summary>
    public static ApprovalRequest CreateDraft(ApprovalSubmission submission, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(submission);
        return new ApprovalRequest
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            ProjectId = submission.ProjectId,
            Kind = submission.Kind,
            Title = submission.Title,
            Detail = submission.Detail,
            Revision = submission.Revision,
            Subject = submission.Subject,
            SubmittedBy = submission.SubmittedBy,
            SubmittedAt = at
        };
    }
}

public sealed record ApprovalDecision
{
    public required bool Approve { get; init; }

    public required string Actor { get; init; }

    public string Note { get; init; } = string.Empty;
}

public sealed record ApprovalWithdrawal
{
    public required string Actor { get; init; }
}

public sealed record ApprovalTransition(bool Success, string Message, ApprovalRequest? Request)
{
    public static ApprovalTransition Ok(string message, ApprovalRequest request) => new(true, message, request);

    public static ApprovalTransition Fail(string message) => new(false, message, null);
}

/// <summary>
/// State machine for approvals: Draft → Pending → Approved / Rejected, and Pending → Withdrawn.
/// A role check is part of every transition so the server cannot be talked into an illegal move.
/// </summary>
public static class ApprovalWorkflow
{
    public static ApprovalTransition Submit(ApprovalRequest request, TeamRole role, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.State != ApprovalState.Draft)
        {
            return ApprovalTransition.Fail("Only a draft can be submitted.");
        }

        if (!TeamPermissions.CanSubmitApproval(role))
        {
            return ApprovalTransition.Fail("The viewer role cannot submit approvals.");
        }

        if (string.IsNullOrWhiteSpace(request.ProjectId))
        {
            return ApprovalTransition.Fail("A project id is required.");
        }

        if (string.IsNullOrWhiteSpace(request.SubmittedBy))
        {
            return ApprovalTransition.Fail("A submitter is required.");
        }

        return ApprovalTransition.Ok(
            "Submitted for review.",
            request with
            {
                State = ApprovalState.Pending,
                SubmittedAt = at,
                DecidedBy = string.Empty,
                DecidedAt = null,
                Note = string.Empty
            });
    }

    public static ApprovalTransition Decide(
        ApprovalRequest request,
        TeamRole role,
        ApprovalDecision decision,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(decision);
        if (!TeamPermissions.CanDecideApproval(role))
        {
            return ApprovalTransition.Fail("The viewer role cannot decide approvals.");
        }

        if (request.State != ApprovalState.Pending)
        {
            return ApprovalTransition.Fail(
                $"Only a pending request can be decided; this one is {request.State}.");
        }

        var actor = decision.Actor?.Trim() ?? string.Empty;
        if (actor.Length == 0)
        {
            return ApprovalTransition.Fail("A reviewer name is required.");
        }

        if (string.Equals(actor, request.SubmittedBy.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return ApprovalTransition.Fail("Four-eyes: the submitter cannot decide their own request.");
        }

        return ApprovalTransition.Ok(
            decision.Approve ? "Approved." : "Rejected.",
            request with
            {
                State = decision.Approve ? ApprovalState.Approved : ApprovalState.Rejected,
                DecidedBy = actor,
                DecidedAt = at,
                Note = decision.Note?.Trim() ?? string.Empty
            });
    }

    public static ApprovalTransition Withdraw(ApprovalRequest request, string actor, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.State != ApprovalState.Pending)
        {
            return ApprovalTransition.Fail(
                $"Only a pending request can be withdrawn; this one is {request.State}.");
        }

        var trimmed = actor?.Trim() ?? string.Empty;
        if (!string.Equals(trimmed, request.SubmittedBy.Trim(), StringComparison.Ordinal))
        {
            return ApprovalTransition.Fail("Only the submitter can withdraw a request.");
        }

        return ApprovalTransition.Ok(
            "Withdrawn.",
            request with
            {
                State = ApprovalState.Withdrawn,
                DecidedBy = trimmed,
                DecidedAt = at
            });
    }
}

public sealed record ApprovalGateResult(bool Allowed, string Reason, ApprovalRequest? Request)
{
    public static ApprovalGateResult Allow(ApprovalRequest request) =>
        new(true, $"Approved by {request.DecidedBy}.", request);

    public static ApprovalGateResult Block(string reason, ApprovalRequest? request = null) =>
        new(false, reason, request);
}

/// <summary>
/// Decides whether a gated action may run. An approval covers one project, one action and the
/// revision it was requested for, so a freeze approved for one revision does not unlock the next.
/// </summary>
public static class ApprovalGate
{
    public static ApprovalGateResult Evaluate(
        ApprovalKind kind,
        string projectId,
        string revision,
        IEnumerable<ApprovalRequest> requests) =>
        Evaluate(kind, projectId, revision, requests, subject: null);

    /// <summary>
    /// Evaluates an approval for one object inside the project. A request with a subject only
    /// covers that subject, so approving document A never unlocks document B. Older requests
    /// without a subject are accepted only when their revision encodes <c>revision#subject</c>.
    /// </summary>
    public static ApprovalGateResult Evaluate(
        ApprovalKind kind,
        string projectId,
        string revision,
        IEnumerable<ApprovalRequest> requests,
        string? subject)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var normalizedSubject = subject?.Trim() ?? string.Empty;
        var matching = requests
            .Where(request => request.Kind == kind)
            .Where(request => string.Equals(request.ProjectId, projectId, StringComparison.Ordinal))
            .Where(request => CoversRevision(request.Revision, revision) ||
                              MatchesLegacySubject(request, normalizedSubject, revision))
            .Where(request => CoversSubject(request, normalizedSubject, revision))
            .ToList();

        var approved = matching
            .Where(request => request.State == ApprovalState.Approved)
            .OrderByDescending(request => request.DecidedAt ?? request.SubmittedAt)
            .FirstOrDefault();
        if (approved is not null)
        {
            return ApprovalGateResult.Allow(approved);
        }

        var pending = matching
            .Where(request => request.State == ApprovalState.Pending)
            .OrderByDescending(request => request.SubmittedAt)
            .FirstOrDefault();
        if (pending is not null)
        {
            return ApprovalGateResult.Block(
                $"Awaiting a decision on {pending.Id} submitted by {pending.SubmittedBy}.",
                pending);
        }

        var rejected = matching
            .Where(request => request.State == ApprovalState.Rejected)
            .OrderByDescending(request => request.DecidedAt ?? request.SubmittedAt)
            .FirstOrDefault();
        if (rejected is not null)
        {
            return ApprovalGateResult.Block(
                rejected.Note.Length > 0
                    ? $"The last request was rejected: {rejected.Note}"
                    : "The last request was rejected.",
                rejected);
        }

        return ApprovalGateResult.Block("No approval was requested for this action.");
    }

    private static bool CoversRevision(string requestRevision, string revision) =>
        requestRevision.Length == 0 ||
        revision.Length == 0 ||
        string.Equals(requestRevision, revision, StringComparison.Ordinal);

    private static bool CoversSubject(ApprovalRequest request, string subject, string revision) =>
        subject.Length == 0 ||
        (request.Subject.Length > 0
            ? string.Equals(request.Subject.Trim(), subject, StringComparison.Ordinal)
            : string.Equals(request.Revision, $"{revision}#{subject}", StringComparison.Ordinal));

    private static bool MatchesLegacySubject(ApprovalRequest request, string subject, string revision) =>
        subject.Length > 0 &&
        request.Subject.Length == 0 &&
        string.Equals(request.Revision, $"{revision}#{subject}", StringComparison.Ordinal);
}
