using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

/// <summary>One option of the session's item-kind picker.</summary>
public sealed record RequirementKindOption(TraceNodeKind Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>What the session panel hands back when it closes.</summary>
public sealed record RequirementSessionOutcome
{
    public IReadOnlyList<string> ConfirmedIds { get; init; } = [];
    public string SessionId { get; init; } = string.Empty;
}

/// <summary>One line of the conversation: an assistant turn, or a note the person sent.</summary>
public sealed class RequirementTurnViewModel
{
    private RequirementTurnViewModel(bool isAssistant, string role, string text, string meta)
    {
        IsAssistant = isAssistant;
        Role = role;
        Text = text;
        Meta = meta;
    }

    public bool IsAssistant { get; }
    public string Role { get; }
    public string Text { get; }
    public string Meta { get; }

    public static RequirementTurnViewModel FromTurn(ReqGenTurn turn)
    {
        var assistant = string.Equals(turn.Role, "assistant", StringComparison.Ordinal);
        var text = turn.Text.Trim().Length > 0 ? turn.Text.Trim() : Describe(turn.Action);
        var meta = turn.Model.Length > 0
            ? $"{turn.Action} · {turn.Model} · {RequirementDisplay.Stamp(turn.At)}"
            : $"{turn.Action} · {RequirementDisplay.Stamp(turn.At)}";
        return new RequirementTurnViewModel(assistant, assistant ? "Assistant" : "You", text, meta);
    }

    /// <summary>
    /// A note is not part of the session file, so the panel says so instead of pretending the
    /// transcript on screen is the record (spec §5.1 keeps only the hashed turns).
    /// </summary>
    public static RequirementTurnViewModel Note(string text) =>
        new(false, "You", text, "note · sent with the next turn, not stored in the session");

    private static string Describe(string action) => action switch
    {
        "propose" => "Proposed the slots shown in the candidate list.",
        "ask" => "Asked for a missing slot.",
        "summary" => "Summarised the session.",
        "manual" => "Slots were filled by hand.",
        _ => action
    };
}

/// <summary>One candidate in the session list, with the hash the review panel will show.</summary>
public sealed class RequirementCandidateRowViewModel
{
    public RequirementCandidateRowViewModel(ReqGenCandidate candidate, bool confirmed)
    {
        Candidate = candidate;
        IsConfirmed = confirmed;
        Title = candidate.Slots.Title.Trim().Length > 0
            ? candidate.Slots.Title.Trim()
            : candidate.Slots.Id;
        Meta = $"turn {candidate.Turn} · sha256:{RequirementDisplay.ShortHash(candidate.ContentHash)}"
               + (candidate.Slots.Owner.Trim().Length > 0 ? $" · {candidate.Slots.Owner.Trim()}" : string.Empty);
        var missing = ReqGenValidator.MissingRequired(candidate.Slots);
        IsReady = confirmed || (candidate.State == ReqGenCandidateStates.Ready && missing.Count == 0);
        StateText = confirmed
            ? "confirmed"
            : IsReady
                ? "ready"
                : missing.Count > 0
                    ? $"draft · missing {string.Join(", ", missing)}"
                    : "draft";
    }

    public ReqGenCandidate Candidate { get; }
    public string Title { get; }
    public string Meta { get; }
    public string StateText { get; }
    public bool IsReady { get; }
    public bool IsConfirmed { get; }

    public override string ToString() => Title;
}

/// <summary>One resumable session, listed on the start screen (FR-1.4).</summary>
public sealed class RequirementSessionRowViewModel
{
    public RequirementSessionRowViewModel(ReqGenSession session)
    {
        Session = session;
        var title = session.Candidate?.Slots.Title.Trim() ?? string.Empty;
        Title = title.Length > 0
            ? title
            : $"{session.Process} · {TraceNodeViewModel.FormatKind(session.ItemKind)}";
        Meta = $"{RequirementDisplay.Stamp(session.CreatedAt)} · {session.Turns.Count} turn(s) · {session.SessionId}";
    }

    public ReqGenSession Session { get; }
    public string Title { get; }
    public string Meta { get; }

    public override string ToString() => $"{Title} ({Meta})";
}

/// <summary>
/// Task 3.4: the elicitation session panel. It owns the dialogue, the live gap list and the candidate
/// list, and it can resume a saved session after a restart.
///
/// Two behaviours are deliberate rather than convenient:
/// without a configured model the panel does not pretend the assistant is thinking — it says the
/// model is missing and opens the manual slot form (FR-7.1/FR-7.2); and a candidate only becomes
/// confirmable when the validator says every required slot is filled, so the panel never offers a
/// review that would fail a second later.
/// </summary>
public sealed partial class RequirementSessionViewModel : ObservableObject, IDisposable
{
    /// <summary>Shown instead of a fake "thinking" state when the project has no AI configuration.</summary>
    public const string NoAiNotice =
        "No AI model is configured for this project, so the assistant cannot ask anything. Fill the slots "
        + "below yourself; the confirmation record is the same and is marked model=manual.";

    private readonly string _actor;
    private readonly Func<CancellationToken, Task<ReqGenSessionEngine?>> _engineFactory;
    private readonly HashSet<string> _confirmedHashes = new(StringComparer.Ordinal);
    private readonly string _projectRoot;
    private readonly Func<ReqGenSession, ReqGenCandidate, Task<ReqGenConfirmResult?>>? _review;
    private ReqGenSessionEngine? _engine;
    private bool _reviewedAny;
    private ReqGenSession? _session;

    public RequirementSessionViewModel(
        string projectRoot,
        string actor,
        Func<CancellationToken, Task<ReqGenSessionEngine?>>? engineFactory = null,
        Func<ReqGenSession, ReqGenCandidate, Task<ReqGenConfirmResult?>>? review = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        _projectRoot = Path.GetFullPath(projectRoot);
        _actor = actor.Trim();
        _review = review;
        _engineFactory = engineFactory ??
                         (cancellationToken => ReqGenSessionEngine.CreateForProjectAsync(_projectRoot, cancellationToken));

        foreach (var kind in Enum.GetValues<TraceNodeKind>())
        {
            if (TraceProcessRules.DefaultProcessFor(kind) is not null)
            {
                KindOptions.Add(new RequirementKindOption(kind, TraceNodeViewModel.FormatKind(kind)));
            }
        }

        SelectedKind = KindOptions.FirstOrDefault(option => option.Kind == TraceNodeKind.SystemRequirement)
                       ?? KindOptions.FirstOrDefault();
        RefreshProcessOptions();
    }

    public string ProjectPath => _projectRoot;

    public string Title => "Requirement session";

    public IReadOnlyList<string> ConfirmedIds { get; private set; } = [];

    public ObservableCollection<RequirementKindOption> KindOptions { get; } = [];
    public ObservableCollection<string> ProcessOptions { get; } = [];
    public ObservableCollection<RequirementTurnViewModel> Turns { get; } = [];
    public ObservableCollection<RequirementTurnViewModel> SentNotes { get; } = [];
    public ObservableCollection<RequirementCandidateRowViewModel> Candidates { get; } = [];
    public ObservableCollection<RequirementSessionRowViewModel> SavedSessions { get; } = [];
    public IReadOnlyList<string> VerificationOptions => TraceAttributeNames.VerificationValues;

    [ObservableProperty]
    private RequirementKindOption? _selectedKind;

    [ObservableProperty]
    private string _selectedProcess = string.Empty;

    [ObservableProperty]
    private string _parents = string.Empty;

    [ObservableProperty]
    private bool _isStarted;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _usesAi;

    [ObservableProperty]
    private string _statusText = "Pick the process and the item kind, then start the session.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = string.Empty;

    [ObservableProperty]
    private string _sessionHeader = string.Empty;

    [ObservableProperty]
    private string _sessionMeta = string.Empty;

    [ObservableProperty]
    private string _modelText = ReqGenSessionEngine.ManualModel;

    [ObservableProperty]
    private string _missingHeader = "GAPS (0)";

    [ObservableProperty]
    private string _missingText = "Start a session to see which slots are still empty.";

    [ObservableProperty]
    private bool _hasMissing;

    [ObservableProperty]
    private string _problemsText = string.Empty;

    [ObservableProperty]
    private bool _hasProblems;

    [ObservableProperty]
    private bool _hasTurns;

    [ObservableProperty]
    private bool _hasCandidates;

    [ObservableProperty]
    private bool _hasSentNotes;

    [ObservableProperty]
    private bool _hasSavedSessions;

    [ObservableProperty]
    private RequirementCandidateRowViewModel? _selectedCandidate;

    [ObservableProperty]
    private string _note = string.Empty;

    [ObservableProperty]
    private bool _isManualEditorOpen;

    [ObservableProperty]
    private string _manualId = string.Empty;

    [ObservableProperty]
    private string _manualTitle = string.Empty;

    [ObservableProperty]
    private string _manualDescription = string.Empty;

    [ObservableProperty]
    private string _manualAcceptance = string.Empty;

    [ObservableProperty]
    private string _manualVerification = "test";

    [ObservableProperty]
    private string _manualOwner = string.Empty;

    [ObservableProperty]
    private string _manualLinks = string.Empty;

    [ObservableProperty]
    private RequirementSessionRowViewModel? _selectedSavedSession;

    public bool HasError => ErrorText.Length > 0;

    /// <summary>True when the start screen is showing instead of a session.</summary>
    public bool IsStartPanelVisible => !IsStarted;

    public bool CanSend => IsStarted && UsesAi && !IsBusy;

    public bool CanReview => IsStarted && !IsBusy && SelectedCandidate is not null && _review is not null;

    public bool CanStart => !IsBusy && SelectedKind is not null && SelectedProcess.Length > 0;

    public bool CanResume => !IsBusy && SelectedSavedSession is not null;

    public string EngineNotice => UsesAi
        ? "The model only fills slots. Nothing is written until you review a candidate and accept it."
        : NoAiNotice;

    /// <summary>Loads the engine and the resumable sessions; runs when the panel opens.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            await ResolveEngineAsync(cancellationToken).ConfigureAwait(true);
            await RefreshSavedSessionsAsync(cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (IsBusy || SelectedKind is not { } kind || SelectedProcess.Length == 0)
        {
            ErrorText = "Pick an item kind and a process before starting.";
            return;
        }

        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var engine = await ResolveEngineAsync(CancellationToken.None).ConfigureAwait(true);
            var session = await engine
                .StartAsync(new ReqGenSessionStart
                {
                    Process = SelectedProcess,
                    ItemKind = kind.Kind,
                    Parents = RequirementDisplay.SplitIds(Parents),
                    CreatedBy = _actor
                })
                .ConfigureAwait(true);

            ResetSessionState();
            ApplySession(session);
            IsManualEditorOpen = !UsesAi;
            StatusText = UsesAi
                ? "Session started. Send a note, or let the assistant ask for the first missing slot."
                : NoAiNotice;
        }
        catch (ArgumentException exception)
        {
            ErrorText = exception.Message;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        if (IsBusy || SelectedSavedSession is not { } row)
        {
            ErrorText = "Pick a saved session to resume.";
            return;
        }

        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var engine = await ResolveEngineAsync(CancellationToken.None).ConfigureAwait(true);
            var session = await engine.ResumeAsync(row.Session.SessionId).ConfigureAwait(true);
            if (session is null)
            {
                ErrorText = $"Session {row.Session.SessionId} is no longer on disk.";
                return;
            }

            ResetSessionState();
            ApplySession(session);
            IsManualEditorOpen = !UsesAi;
            StatusText = $"Resumed {session.SessionId} after {session.Turns.Count} turn(s).";
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        if (!CanSend || _session is null)
        {
            return;
        }

        var note = Note.Trim();
        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var engine = await ResolveEngineAsync(CancellationToken.None).ConfigureAwait(true);
            var result = await engine.AdvanceAsync(_session, note).ConfigureAwait(true);
            if (note.Length > 0)
            {
                SentNotes.Add(RequirementTurnViewModel.Note(note));
                HasSentNotes = true;
            }

            Note = string.Empty;
            ApplySession(result.Session);
            StatusText = result.Action switch
            {
                ReqGenAction.Ask => "The assistant asked for a missing slot.",
                ReqGenAction.Summary => "The assistant summarised the session.",
                ReqGenAction.Propose => result.Ready
                    ? "The assistant proposed a complete candidate. Review it before anything is written."
                    : $"The proposal still misses: {string.Join(", ", result.Missing)}.",
                _ => "Session updated."
            };
        }
        catch (ReqGenReplyException exception)
        {
            // FR-7.2: a failed turn is named, never silently turned into "no draft".
            ErrorText = $"The model reply could not be used: {exception.Message}";
        }
        catch (InvalidOperationException exception)
        {
            ErrorText = exception.Message;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = $"The model call failed: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ToggleManualEditor()
    {
        IsManualEditorOpen = !IsManualEditorOpen;
        if (IsManualEditorOpen)
        {
            PrefillManualSlots();
        }
    }

    /// <summary>
    /// The offline path: the same session and the same candidate shape, recorded as <c>manual</c> so a
    /// reviewer can see no model was involved (FR-7.1).
    /// </summary>
    [RelayCommand]
    private async Task ApplyManualAsync()
    {
        if (IsBusy || _session is null)
        {
            return;
        }

        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var engine = await ResolveEngineAsync(CancellationToken.None).ConfigureAwait(true);
            var slots = new ReqGenSlots
            {
                Id = ManualId.Trim().Length > 0 ? ManualId.Trim() : _session.Candidate?.Slots.Id ?? string.Empty,
                Kind = _session.ItemKind,
                Title = ManualTitle,
                Description = ManualDescription,
                Acceptance = RequirementDisplay.SplitLines(ManualAcceptance),
                Verification = ManualVerification.Trim(),
                Process = _session.Process,
                Owner = ManualOwner,
                Links = RequirementDisplay.SplitIds(ManualLinks)
            };

            var result = await engine.ApplyManualAsync(_session, slots).ConfigureAwait(true);
            ApplySession(result.Session);
            StatusText = result.Ready
                ? "Every required slot is filled. Review the candidate before it is written."
                : $"Still missing: {string.Join(", ", result.Missing)}.";
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ReviewAsync()
    {
        if (IsBusy || _session is not { } session || SelectedCandidate is not { } row || _review is null)
        {
            return;
        }

        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var result = await _review(session, row.Candidate).ConfigureAwait(true);
            if (result is null)
            {
                StatusText = "The confirmation panel was closed without a decision; nothing was written.";
                return;
            }

            if (result.Record.IsRejected)
            {
                StatusText = $"{result.Record.RequirementId} rejected. The reason is in the evidence record.";
            }
            else if (result.AlreadyRecorded)
            {
                StatusText = $"{result.Record.RequirementId} already carried this decision; no record was duplicated.";
            }
            else
            {
                _confirmedHashes.Add(row.Candidate.ContentHash);
                if (!ConfirmedIds.Contains(result.Record.RequirementId, StringComparer.OrdinalIgnoreCase))
                {
                    ConfirmedIds = [.. ConfirmedIds, result.Record.RequirementId];
                    OnPropertyChanged(nameof(ConfirmedIds));
                }

                StatusText = $"{result.Record.RequirementId} accepted and written to {result.RelativePath}.";
                _reviewedAny = true;
            }

            RefreshRows();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task NewSessionAsync()
    {
        ResetSessionState();
        IsStarted = false;
        IsManualEditorOpen = false;
        Turns.Clear();
        SentNotes.Clear();
        HasSentNotes = false;
        Candidates.Clear();
        HasTurns = false;
        HasCandidates = false;
        SelectedCandidate = null;
        SessionHeader = string.Empty;
        SessionMeta = string.Empty;
        MissingHeader = "GAPS (0)";
        MissingText = "Start a session to see which slots are still empty.";
        HasMissing = false;
        ProblemsText = string.Empty;
        HasProblems = false;
        ManualId = string.Empty;
        ManualTitle = string.Empty;
        ManualDescription = string.Empty;
        ManualAcceptance = string.Empty;
        ManualOwner = string.Empty;
        ManualLinks = string.Empty;
        StatusText = "Pick the process and the item kind, then start the session.";
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(IsStartPanelVisible));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanReview));
        await RefreshSavedSessionsAsync(CancellationToken.None).ConfigureAwait(true);
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _engine = null;
    }

    /// <summary>What the panel reports back to the explorer once it closes.</summary>
    public RequirementSessionOutcome CreateOutcome() => new()
    {
        ConfirmedIds = ConfirmedIds,
        SessionId = _session?.SessionId ?? string.Empty
    };

    /// <summary>True once at least one candidate was accepted here, so the dialog can report it.</summary>
    public bool ReviewedAny => _reviewedAny;

    private static bool IsExpected(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or JsonException or NotSupportedException or HttpRequestException
            or TaskCanceledException or UriFormatException or ArgumentException;

    private async Task<ReqGenSessionEngine> ResolveEngineAsync(CancellationToken cancellationToken)
    {
        if (_engine is not null)
        {
            return _engine;
        }

        ReqGenSessionEngine? engine = null;
        try
        {
            engine = await _engineFactory(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // An unusable configuration is reported, not hidden behind a silent manual mode (FR-7.2).
            ErrorText = $"The AI configuration cannot be used: {exception.Message}";
        }

        if (engine is null)
        {
            engine = new ReqGenSessionEngine(_projectRoot, complete: null);
        }

        _engine = engine;
        UsesAi = engine.UsesAi;
        OnPropertyChanged(nameof(EngineNotice));
        OnPropertyChanged(nameof(CanSend));
        return engine;
    }

    private async Task RefreshSavedSessionsAsync(CancellationToken cancellationToken)
    {
        SavedSessions.Clear();
        try
        {
            var sessions = await new ReqGenSessionStore(_projectRoot)
                .ListAsync(cancellationToken)
                .ConfigureAwait(true);
            foreach (var session in sessions.Reverse())
            {
                SavedSessions.Add(new RequirementSessionRowViewModel(session));
            }

            SelectedSavedSession = SavedSessions.FirstOrDefault();
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException
                                             or UnauthorizedAccessException)
        {
            ErrorText = $"Saved sessions could not be read: {exception.Message}";
        }

        HasSavedSessions = SavedSessions.Count > 0;
    }

    private void ApplySession(ReqGenSession session)
    {
        _session = session;
        SessionMeta = $"{session.SessionId} · created {RequirementDisplay.Stamp(session.CreatedAt)}"
                      + (session.CreatedBy.Length > 0 ? $" by {session.CreatedBy}" : string.Empty);
        SessionHeader = $"{session.Process} · {TraceNodeViewModel.FormatKind(session.ItemKind)}";
        ModelText = string.IsNullOrWhiteSpace(session.Model) ? ReqGenSessionEngine.ManualModel : session.Model;
        if (!UsesAi)
        {
            ModelText = ReqGenSessionEngine.ManualModel;
        }

        Turns.Clear();
        foreach (var turn in session.Turns)
        {
            Turns.Add(RequirementTurnViewModel.FromTurn(turn));
        }

        HasTurns = Turns.Count > 0;
        IsStarted = true;
        OnPropertyChanged(nameof(IsStartPanelVisible));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanReview));
        RefreshGaps();
        RefreshRows();
        PrefillManualSlots();
    }

    private void ResetSessionState()
    {
        _session = null;
        _confirmedHashes.Clear();
        ConfirmedIds = [];
        _reviewedAny = false;
    }

    /// <summary>The live gap list: what the assistant may ask about and what blocks a review (FR-1.3).</summary>
    private void RefreshGaps()
    {
        var candidate = _session?.Candidate;
        if (candidate is null)
        {
            MissingHeader = "GAPS";
            MissingText = "No candidate yet.";
            HasMissing = false;
            ProblemsText = string.Empty;
            HasProblems = false;
            return;
        }

        var missing = ReqGenValidator.MissingRequired(candidate.Slots);
        MissingHeader = $"GAPS ({missing.Count})";
        MissingText = missing.Count == 0
            ? "Every required slot is filled; the candidate can be reviewed."
            : $"Still missing: {string.Join(", ", missing)}";
        HasMissing = missing.Count > 0;

        var problems = ReqGenValidator.Validate(candidate.Slots)
            .Where(problem => !problem.IsBlocking ||
                              !missing.Any(field => string.Equals(field, problem.Field, StringComparison.Ordinal)))
            .ToArray();
        ProblemsText = string.Join(
            Environment.NewLine,
            problems.Select(problem => $"{(problem.IsBlocking ? "Blocking" : "Warning")}: {problem.Message}"));
        HasProblems = problems.Length > 0;
    }

    private void RefreshRows()
    {
        var previousCount = Candidates.Count;
        var previousIndex = SelectedCandidate is null ? -1 : Candidates.IndexOf(SelectedCandidate);
        Candidates.Clear();
        if (_session is not null)
        {
            foreach (var candidate in _session.Candidates)
            {
                Candidates.Add(new RequirementCandidateRowViewModel(
                    candidate,
                    _confirmedHashes.Contains(candidate.ContentHash)));
            }
        }

        HasCandidates = Candidates.Count > 0;
        // A turn adds a candidate, and that new one is what the person wants to look at; a plain
        // refresh keeps whatever was selected so a reviewer is not moved mid-review.
        var index = Candidates.Count > previousCount || previousIndex < 0
            ? Candidates.Count - 1
            : Math.Clamp(previousIndex, 0, Candidates.Count - 1);
        SelectedCandidate = Candidates.Count == 0 ? null : Candidates[index];
        OnPropertyChanged(nameof(CanReview));
    }

    private void PrefillManualSlots()
    {
        if (_session is null)
        {
            return;
        }

        var slots = _session.Candidate?.Slots;
        ManualId = slots?.Id ?? string.Empty;
        ManualTitle = slots?.Title ?? string.Empty;
        ManualDescription = slots?.Description ?? string.Empty;
        ManualAcceptance = string.Join(Environment.NewLine, slots?.AcceptanceLines ?? []);
        if (!string.IsNullOrWhiteSpace(slots?.Verification))
        {
            ManualVerification = slots!.Verification;
        }

        ManualOwner = slots?.Owner ?? string.Empty;
        ManualLinks = slots is { Links.Count: > 0 }
            ? string.Join(", ", slots.Links)
            : string.Join(", ", _session.Parents);
    }

    private void RefreshProcessOptions()
    {
        var kind = SelectedKind?.Kind;
        var options = kind is null
            ? TraceProcessValues.All
            : TraceProcessValues.All
                .Where(process => TraceProcessRules.Find(process, kind.Value) is not null)
                .ToArray();

        ProcessOptions.Clear();
        foreach (var process in options)
        {
            ProcessOptions.Add(process);
        }

        if (kind is not null && options.Contains(SelectedProcess, StringComparer.Ordinal))
        {
            return;
        }

        SelectedProcess = kind is not null && TraceProcessRules.DefaultProcessFor(kind.Value) is { } preferred
            ? preferred
            : options.Count > 0
                ? options[0]
                : string.Empty;
    }

    partial void OnSelectedKindChanged(RequirementKindOption? value)
    {
        RefreshProcessOptions();
        OnPropertyChanged(nameof(CanStart));
    }

    partial void OnSelectedProcessChanged(string value) => OnPropertyChanged(nameof(CanStart));

    partial void OnSelectedSavedSessionChanged(RequirementSessionRowViewModel? value) =>
        OnPropertyChanged(nameof(CanResume));

    partial void OnSelectedCandidateChanged(RequirementCandidateRowViewModel? value) =>
        OnPropertyChanged(nameof(CanReview));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanReview));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanResume));
    }

    partial void OnIsStartedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsStartPanelVisible));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanReview));
    }

    partial void OnUsesAiChanged(bool value) => OnPropertyChanged(nameof(EngineNotice));
}
