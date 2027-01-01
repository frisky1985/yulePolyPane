using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed record ReqGenConfirmRequest
{
    public required ReqGenSlots Slots { get; init; }

    public ReqGenDecisionKind Decision { get; init; } = ReqGenDecisionKind.Accept;

    /// <summary>Required when <see cref="Decision"/> is <see cref="ReqGenDecisionKind.Reject"/>.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Dialogue session the candidate came from; empty for a manual entry.</summary>
    public string SessionId { get; init; } = string.Empty;

    /// <summary>Model identifier, or <c>manual</c> when a person filled the slots.</summary>
    public string Model { get; init; } = "manual";

    /// <summary>Prompt template version, recorded so template changes stay traceable.</summary>
    public string TemplateVersion { get; init; } = string.Empty;

    /// <summary>Turn of the session this candidate belongs to.</summary>
    public int Turn { get; init; }

    /// <summary>
    /// <c>documentHash</c> of the record that was on screen. Used to refuse writing over a file that
    /// changed after the reviewer looked at it.
    /// </summary>
    public string ExpectedDocumentHash { get; init; } = string.Empty;
}

public sealed record ReqGenConfirmResult
{
    public required ReqGenRecord Record { get; init; }
    public bool FileWritten { get; init; }
    public bool AlreadyRecorded { get; init; }
    public string AbsolutePath { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public IReadOnlyList<ReqGenProblem> Warnings { get; init; } = [];
}

/// <summary>
/// Turns one reviewed candidate into evidence: a record under
/// <c>.polypane/trace/reqgen/</c>, an audit entry, and — only for an accept — the requirement file.
///
/// Three rules hold here and nowhere else:
/// a candidate that is not confirmed never reaches the project (FR-3.6); a rejection always states
/// why (FR-3.2); and a broken audit chain blocks the confirmation instead of extending it (FR-6.5).
/// </summary>
public sealed class ReqGenConfirmService
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _projectRoot;

    public ReqGenConfirmService(
        string projectRoot,
        string actor,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        _projectRoot = Path.GetFullPath(projectRoot);
        Actor = actor.Trim();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string Actor { get; }

    public async Task<ReqGenConfirmResult> ConfirmAsync(
        ReqGenConfirmRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var slots = request.Slots;
        var id = TraceIdentity.Normalize(slots.Id);
        if (!ReqGenValidator.IsValidId(id))
        {
            throw new ReqGenValidationException(
                [new ReqGenProblem("id", "An identifier such as SYS-REQ-0042 is required.", true)]);
        }

        var audit = new TraceAuditLog(_projectRoot);
        var chain = await audit.VerifyAsync(cancellationToken).ConfigureAwait(false);
        if (!chain.IsValid)
        {
            throw new InvalidOperationException(
                $"The audit chain is broken at entry {chain.BrokenSequence}, so nothing may be recorded: {chain.Problem}");
        }

        var store = new ReqGenStore(_projectRoot);
        var writer = new ReqGenWriter(_projectRoot);
        var path = writer.PathOf(slots);
        var exists = File.Exists(path);

        var problems = request.Decision == ReqGenDecisionKind.Reject
            ? RejectProblems(request)
            : ReqGenValidator.Validate(slots, await ReadExistingIdsAsync(cancellationToken).ConfigureAwait(false), exists ? id : null);
        var blocking = problems.Where(problem => problem.IsBlocking).ToArray();
        if (blocking.Length > 0)
        {
            throw new ReqGenValidationException(blocking);
        }

        var contentHash = ReqGenWriter.ContentHash(slots);
        var previous = await store.ReadLatestAsync(id, cancellationToken).ConfigureAwait(false);
        if (previous is not null && IsSameDecision(previous, contentHash, request))
        {
            return new ReqGenConfirmResult
            {
                Record = previous,
                FileWritten = false,
                AlreadyRecorded = true,
                AbsolutePath = exists ? path : string.Empty,
                RelativePath = exists ? writer.RelativePathOf(slots) : string.Empty,
                Warnings = problems
            };
        }

        string documentHash = string.Empty;
        string fileHash = string.Empty;
        if (request.Decision != ReqGenDecisionKind.Reject)
        {
            var written = await writer
                .WriteAsync(
                    slots,
                    string.IsNullOrEmpty(request.ExpectedDocumentHash)
                        ? previous?.DocumentHash ?? string.Empty
                        : request.ExpectedDocumentHash,
                    previous?.DocumentFileHash ?? string.Empty,
                    cancellationToken)
                .ConfigureAwait(false);
            documentHash = written.DocumentHash;
            fileHash = written.FileHash;
        }

        var at = _clock();
        var decisions = (previous?.Decisions ?? []).ToList();
        decisions.Add(new ReqGenDecision
        {
            Turn = request.Turn,
            Decision = request.Decision.ToDecisionName(),
            ContentHash = contentHash,
            By = Actor,
            At = at.ToUniversalTime().ToString("O"),
            Reason = request.Reason.Trim()
        });

        var model = string.IsNullOrWhiteSpace(request.Model) ? "manual" : request.Model.Trim();
        var record = new ReqGenRecord
        {
            RequirementId = id,
            Process = CanonicalProcess(slots),
            SessionId = request.SessionId.Trim(),
            Model = model,
            TemplateVersion = request.TemplateVersion.Trim(),
            Turns = Math.Max(request.Turn, previous?.Turns ?? 0),
            GeneratedBy = string.Equals(model, "manual", StringComparison.OrdinalIgnoreCase) ? "manual" : "ai",
            Decisions = decisions,
            ConfirmedBy = request.Decision == ReqGenDecisionKind.Reject ? string.Empty : Actor,
            ConfirmedAt = request.Decision == ReqGenDecisionKind.Reject
                ? string.Empty
                : at.ToUniversalTime().ToString("O"),
            ContentHash = contentHash,
            DocumentHash = documentHash,
            DocumentFileHash = fileHash,
            Links = [.. slots.Links
                .Select(TraceIdentity.Normalize)
                .Where(link => link.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)]
        };
        await store.AppendAsync(record, cancellationToken).ConfigureAwait(false);

        var detail = JsonSerializer.Serialize(
            new
            {
                requirementId = id,
                decision = request.Decision.ToDecisionName(),
                contentHash,
                documentHash,
                sessionId = record.SessionId,
                model = record.Model
            },
            ReqGenJson.Compact);
        await audit.AppendAsync(
            request.Decision == ReqGenDecisionKind.Reject
                ? TraceAuditActions.RequirementReject
                : TraceAuditActions.RequirementConfirm,
            id,
            detail,
            at,
            Actor,
            cancellationToken).ConfigureAwait(false);

        return new ReqGenConfirmResult
        {
            Record = record,
            FileWritten = request.Decision != ReqGenDecisionKind.Reject,
            AlreadyRecorded = false,
            AbsolutePath = request.Decision == ReqGenDecisionKind.Reject ? string.Empty : path,
            RelativePath = request.Decision == ReqGenDecisionKind.Reject ? string.Empty : writer.RelativePathOf(slots),
            Warnings = problems
        };
    }

    private static IReadOnlyList<ReqGenProblem> RejectProblems(ReqGenConfirmRequest request) =>
        request.Reason.Trim().Length == 0
            ? [new ReqGenProblem("reason", "A rejection has to state the reason.", true)]
            : [];

    private static bool IsSameDecision(
        ReqGenRecord previous,
        string contentHash,
        ReqGenConfirmRequest request)
    {
        if (!string.Equals(previous.ContentHash, contentHash, StringComparison.Ordinal) ||
            !string.Equals(previous.LatestDecision, request.Decision.ToDecisionName(), StringComparison.Ordinal))
        {
            return false;
        }

        return request.Decision != ReqGenDecisionKind.Reject ||
               string.Equals(previous.Decisions[^1].Reason, request.Reason.Trim(), StringComparison.Ordinal);
    }

    private async Task<IReadOnlyList<string>> ReadExistingIdsAsync(CancellationToken cancellationToken)
    {
        var items = await new MarkdownTraceScanner().ScanAsync(_projectRoot, cancellationToken).ConfigureAwait(false);
        var documents = await new SupDocumentScanner().ScanAsync(_projectRoot, cancellationToken).ConfigureAwait(false);
        return
        [
            .. items.Declarations.Select(declaration => declaration.Id),
            .. documents.Documents.Select(document => document.Id)
        ];
    }

    private static string CanonicalProcess(ReqGenSlots slots)
    {
        var process = slots.Process.Trim();
        return TraceProcessValues.IsKnown(process) ? TraceProcessValues.Canonicalize(process) : process;
    }
}
