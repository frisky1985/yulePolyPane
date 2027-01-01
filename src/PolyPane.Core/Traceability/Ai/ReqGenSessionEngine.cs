namespace PolyPane.Core.Traceability;

/// <summary>Where a turn's reply comes from: the configured model, or a test double.</summary>
public delegate Task<AiChatCompletion> ReqGenCompletionSource(
    IReadOnlyList<AiChatMessage> messages,
    CancellationToken cancellationToken);

public sealed record ReqGenSessionStart
{
    public required string Process { get; init; }
    public required TraceNodeKind ItemKind { get; init; }
    public IReadOnlyList<string> Parents { get; init; } = [];
    public string CreatedBy { get; init; } = string.Empty;
}

public sealed record ReqGenTurnResult
{
    public required ReqGenSession Session { get; init; }

    /// <summary>Null when the slots were already complete and the model was not called.</summary>
    public ReqGenAction? Action { get; init; }

    public string Question { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public ReqGenCandidate? Candidate { get; init; }
    public bool Ready { get; init; }
    public IReadOnlyList<string> Missing { get; init; } = [];
    public IReadOnlyList<ReqGenProblem> Problems { get; init; } = [];
}

/// <summary>
/// Drives one requirement session: compute the missing slots, ask the model for exactly one turn,
/// apply the answer, and persist the session so it survives a restart.
///
/// The engine never writes a requirement file and never allocates a second identifier: it produces a
/// candidate whose slots the confirmation service takes over. Without an AI configuration the same
/// engine carries a manual entry, so the chain works offline (spec FR-7).
/// </summary>
public sealed class ReqGenSessionEngine : IDisposable
{
    public const string ManualModel = "manual";

    private readonly Func<DateTimeOffset> _clock;
    private readonly ReqGenCompletionSource? _complete;
    private readonly string _projectRoot;
    private readonly ReqGenSessionStore _sessions;
    private OpenAiChatClient? _client;

    /// <param name="complete">The model, or null for a manual-only engine.</param>
    public ReqGenSessionEngine(
        string projectRoot,
        ReqGenCompletionSource? complete,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
        _complete = complete;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _sessions = new ReqGenSessionStore(_projectRoot);
    }

    private ReqGenSessionEngine(string projectRoot, Func<DateTimeOffset>? clock)
    {
        _projectRoot = Path.GetFullPath(projectRoot);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _sessions = new ReqGenSessionStore(_projectRoot);
    }

    public bool UsesAi => _complete is not null;

    /// <summary>
    /// Builds an engine on the project's AI configuration. Returns null when nothing is configured:
    /// the caller then offers the manual path instead of pretending a model answered.
    /// </summary>
    public static async Task<ReqGenSessionEngine?> CreateForProjectAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var config = await AiProjectConfigStore.LoadAsync(projectRoot, cancellationToken).ConfigureAwait(false);
        if (config is null)
        {
            return null;
        }

        var problems = config.Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        var key = await AiKeyStores.CreateForProject(projectRoot).GetKeyAsync(cancellationToken)
            .ConfigureAwait(false);
        var client = OpenAiChatClient.CreateDefault(config, key);
        var engine = new ReqGenSessionEngine(projectRoot, client.CompleteAsync) { _client = client };
        return engine;
    }

    public async Task<ReqGenSession> StartAsync(
        ReqGenSessionStart start,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        var process = start.Process.Trim();
        if (!TraceProcessValues.IsKnown(process))
        {
            throw new ArgumentException($"'{start.Process}' is not a known process.", nameof(start));
        }

        var canonical = TraceProcessValues.Canonicalize(process);
        var scan = await new MarkdownTraceScanner().ScanAsync(_projectRoot, cancellationToken)
            .ConfigureAwait(false);
        var idsInProject = scan.Declarations.Select(declaration => declaration.Id).ToArray();
        var idsInModule = scan.Declarations
            .Where(declaration => declaration.Processes.Any(item => TraceIdentity.IsSameId(item, canonical)))
            .Select(declaration => declaration.Id)
            .ToArray();

        var parents = NormalizeParents(start.Parents, idsInProject);
        var id = TraceIdSequence.NextItemId(start.ItemKind, idsInModule, idsInProject);
        var slots = new ReqGenSlots
        {
            Id = id,
            Kind = start.ItemKind,
            Process = canonical,
            Links = parents
        };
        var session = new ReqGenSession
        {
            SessionId = CreateSessionId(),
            CreatedAt = Stamp(_clock()),
            CreatedBy = start.CreatedBy.Trim(),
            Process = canonical,
            ItemKind = start.ItemKind,
            Parents = parents,
            Candidates =
            [
                new ReqGenCandidate
                {
                    Slots = slots,
                    ContentHash = ReqGenWriter.ContentHash(slots)
                }
            ]
        };

        await _sessions.SaveAsync(session, cancellationToken).ConfigureAwait(false);
        return session;
    }

    public Task<ReqGenSession?> ResumeAsync(string sessionId, CancellationToken cancellationToken = default) =>
        _sessions.LoadAsync(sessionId, cancellationToken);

    public async Task<ReqGenTurnResult> AdvanceAsync(
        ReqGenSession session,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var candidate = session.Candidate ?? ReqGenSession.EmptyCandidate(session);
        var missing = ReqGenValidator.MissingRequired(candidate.Slots);
        if (missing.Count == 0)
        {
            return new ReqGenTurnResult
            {
                Session = session,
                Candidate = candidate,
                Ready = true,
                Missing = missing
            };
        }

        if (_complete is null)
        {
            throw new InvalidOperationException(
                "No AI is configured for this project, so the assistant cannot ask. Fill the slots manually or configure a model.");
        }

        var completion = await _complete(ReqGenPrompt.BuildMessages(session, note), cancellationToken)
            .ConfigureAwait(false);
        var reply = ReqGenReplyParser.Parse(completion.Content);
        var at = Stamp(_clock());

        switch (reply.Action)
        {
            case ReqGenAction.Ask:
            {
                var next = AppendTurn(session, new ReqGenTurn
                {
                    Role = "assistant",
                    At = at,
                    Action = "ask",
                    Model = completion.Model,
                    TemplateVersion = ReqGenPrompt.TemplateVersion,
                    ContentHash = reply.ContentHash,
                    Text = reply.Question
                }, completion.Model);
                await _sessions.SaveAsync(next, cancellationToken).ConfigureAwait(false);
                return new ReqGenTurnResult
                {
                    Session = next,
                    Action = ReqGenAction.Ask,
                    Question = reply.Question,
                    Model = completion.Model,
                    Candidate = next.Candidate,
                    Missing = missing
                };
            }

            case ReqGenAction.Summary:
            {
                var next = AppendTurn(session, new ReqGenTurn
                {
                    Role = "assistant",
                    At = at,
                    Action = "summary",
                    Model = completion.Model,
                    TemplateVersion = ReqGenPrompt.TemplateVersion,
                    ContentHash = reply.ContentHash,
                    Text = reply.Summary
                }, completion.Model);
                await _sessions.SaveAsync(next, cancellationToken).ConfigureAwait(false);
                return new ReqGenTurnResult
                {
                    Session = next,
                    Action = ReqGenAction.Summary,
                    Summary = reply.Summary,
                    Model = completion.Model,
                    Candidate = next.Candidate,
                    Missing = missing
                };
            }

            default:
                return await ApplyProposalAsync(
                    session,
                    candidate,
                    reply.Slots!,
                    reply.ContentHash,
                    completion.Model,
                    at,
                    cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The manual path: the same session and candidate shape, with <c>model=manual</c>, so an offline
    /// project still produces an equivalent confirmation record (FR-7.1).
    /// </summary>
    public async Task<ReqGenTurnResult> ApplyManualAsync(
        ReqGenSession session,
        ReqGenSlots slots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(slots);
        var current = session.Candidate ?? ReqGenSession.EmptyCandidate(session);
        var merged = slots with
        {
            Id = string.IsNullOrWhiteSpace(slots.Id) ? current.Slots.Id : TraceIdentity.Normalize(slots.Id),
            Kind = session.ItemKind,
            Process = session.Process,
            Links = [.. slots.Links
                .Select(TraceIdentity.Normalize)
                .Where(link => link.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)]
        };

        var existingIds = await ReadExistingIdsAsync(cancellationToken).ConfigureAwait(false);
        var problems = ReqGenValidator.Validate(merged, existingIds, merged.Id);
        var ready = problems.All(problem => !problem.IsBlocking) &&
                    ReqGenValidator.MissingRequired(merged).Count == 0;
        var at = Stamp(_clock());
        var next = AppendCandidate(
            session,
            merged,
            ready,
            [],
            new ReqGenTurn
            {
                Role = "user",
                At = at,
                Action = "manual",
                Model = ManualModel,
                TemplateVersion = ReqGenPrompt.TemplateVersion,
                ContentHash = ReqGenWriter.ContentHash(merged),
                Text = string.Empty
            },
            ManualModel);

        await _sessions.SaveAsync(next, cancellationToken).ConfigureAwait(false);
        return new ReqGenTurnResult
        {
            Session = next,
            Candidate = next.Candidate,
            Ready = ready,
            Model = ManualModel,
            Missing = ReqGenValidator.MissingRequired(merged),
            Problems = problems
        };
    }

    public void Dispose() => _client?.Dispose();

    private async Task<ReqGenTurnResult> ApplyProposalAsync(
        ReqGenSession session,
        ReqGenCandidate candidate,
        ReqGenSlotPatch patch,
        string contentHash,
        string model,
        string at,
        CancellationToken cancellationToken)
    {
        var existingIds = await ReadExistingIdsAsync(cancellationToken).ConfigureAwait(false);
        var problems = new List<ReqGenProblem>();
        var suggestions = patch.Links ?? [];
        var knownLinks = new List<string>();
        foreach (var link in suggestions.Select(TraceIdentity.Normalize).Where(item => item.Length > 0))
        {
            if (existingIds.Any(existing => TraceIdentity.IsSameId(existing, link)))
            {
                if (!knownLinks.Contains(link, StringComparer.OrdinalIgnoreCase))
                {
                    knownLinks.Add(link);
                }
            }
            else
            {
                problems.Add(new ReqGenProblem(
                    "links",
                    $"'{link}' does not exist in this project; the suggestion was dropped.",
                    false));
            }
        }

        var baseSlots = candidate.Slots;
        var merged = baseSlots with
        {
            Title = FirstNonEmpty(patch.Title, baseSlots.Title),
            Description = FirstNonEmpty(patch.Description, baseSlots.Description),
            Acceptance = patch.Acceptance is { Count: > 0 } ? patch.Acceptance : baseSlots.Acceptance,
            Verification = FirstNonEmpty(patch.Verification, baseSlots.Verification),
            Owner = FirstNonEmpty(patch.Owner, baseSlots.Owner),
            Rationale = FirstNonEmpty(patch.Rationale, baseSlots.Rationale),
            Links = [.. baseSlots.Links
                .Concat(knownLinks)
                .Distinct(StringComparer.OrdinalIgnoreCase)]
        };

        problems.AddRange(ReqGenValidator.Validate(merged, existingIds, merged.Id));
        var ready = problems.All(problem => !problem.IsBlocking) &&
                    ReqGenValidator.MissingRequired(merged).Count == 0;
        var next = AppendCandidate(
            session,
            merged,
            ready,
            suggestions,
            new ReqGenTurn
            {
                Role = "assistant",
                At = at,
                Action = "propose",
                Model = model,
                TemplateVersion = ReqGenPrompt.TemplateVersion,
                ContentHash = contentHash,
                Text = string.Empty
            },
            model);

        await _sessions.SaveAsync(next, cancellationToken).ConfigureAwait(false);
        return new ReqGenTurnResult
        {
            Session = next,
            Action = ReqGenAction.Propose,
            Model = model,
            Candidate = next.Candidate,
            Ready = ready,
            Missing = ReqGenValidator.MissingRequired(merged),
            Problems = problems
        };
    }

    private static ReqGenSession AppendTurn(ReqGenSession session, ReqGenTurn turn, string model) => session with
    {
        Model = model,
        Turns = [.. session.Turns, turn]
    };

    private static ReqGenSession AppendCandidate(
        ReqGenSession session,
        ReqGenSlots slots,
        bool ready,
        IReadOnlyList<string> suggestedLinks,
        ReqGenTurn turn,
        string model)
    {
        var turns = session.Turns.Count + 1;
        return session with
        {
            Model = model,
            Turns = [.. session.Turns, turn],
            Candidates =
            [
                .. session.Candidates,
                new ReqGenCandidate
                {
                    Slots = slots,
                    State = ready ? ReqGenCandidateStates.Ready : ReqGenCandidateStates.Draft,
                    Turn = turns,
                    ContentHash = ReqGenWriter.ContentHash(slots),
                    SuggestedLinks = [.. suggestedLinks.Distinct(StringComparer.OrdinalIgnoreCase)]
                }
            ]
        };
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

    private static IReadOnlyList<string> NormalizeParents(
        IReadOnlyList<string> parents,
        IReadOnlyList<string> existingIds)
    {
        var result = new List<string>();
        foreach (var parent in parents.Select(TraceIdentity.Normalize).Where(item => item.Length > 0))
        {
            if (!existingIds.Any(existing => TraceIdentity.IsSameId(existing, parent)))
            {
                throw new ArgumentException(
                    $"Parent '{parent}' does not exist in this project; parents are never guessed.",
                    nameof(parents));
            }

            if (!result.Contains(parent, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(parent);
            }
        }

        return result;
    }

    private string CreateSessionId() =>
        _clock().ToUniversalTime().ToString("yyyy-MM-ddTHH-mm-ss")
        + "Z-"
        + Guid.NewGuid().ToString("N")[..4];

    private static string FirstNonEmpty(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("O");
}
