using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

/// <summary>Short forms the requirement panels share, so a hash reads the same in both.</summary>
internal static class RequirementDisplay
{
    private const string Sha256Prefix = "sha256:";

    public static string ShortHash(string hash)
    {
        var value = hash?.Trim() ?? string.Empty;
        if (value.StartsWith(Sha256Prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[Sha256Prefix.Length..];
        }

        return value.Length <= 12 ? value : value[..12];
    }

    public static string Stamp(string at)
    {
        return DateTimeOffset.TryParse(at, out var parsed)
            ? parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : at;
    }

    public static IReadOnlyList<string> SplitLines(string? text) => [.. (text ?? string.Empty)
        .Replace("\r\n", "\n", StringComparison.Ordinal)
        .Split('\n')
        .Select(line => line.TrimStart('-', '*', ' ').Trim())
        .Where(line => line.Length > 0)];

    public static IReadOnlyList<string> SplitIds(string? text) => [.. (text ?? string.Empty)
        .Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
        .Select(TraceIdentity.Normalize)
        .Where(item => item.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>One validator finding, shown next to the candidate it blocks or degrades.</summary>
public sealed class RequirementProblemViewModel
{
    public RequirementProblemViewModel(ReqGenProblem problem)
    {
        Field = problem.Field;
        Message = problem.Message;
        IsBlocking = problem.IsBlocking;
    }

    public string Field { get; }
    public string Message { get; }
    public bool IsBlocking { get; }
    public bool IsWarning => !IsBlocking;
    public string Label => IsBlocking ? "BLOCKING" : "WARNING";
}

/// <summary>
/// Task 3.3: the confirmation panel for one candidate. It shows the text, the acceptance criteria,
/// the verification method, the parent links, the process, the turn of the session and the content
/// hash — everything the reviewer has to see before an accept means anything (FR-3.1/FR-3.4).
///
/// The panel never writes a file itself: accepting calls <see cref="ReqGenConfirmService"/>, which
/// records the decision and writes the requirement in one step. Editing only reaches the text and the
/// acceptance criteria (FR-3.3); the identifier, process and owner stay what the session allocated.
/// </summary>
public sealed partial class RequirementReviewViewModel : ObservableObject
{
    private readonly string _actor;
    private readonly ReqGenCandidate _candidate;
    private readonly string _documentHashOnScreen;
    private readonly string _projectRoot;
    private readonly ReqGenSession _session;

    public RequirementReviewViewModel(
        string projectRoot,
        string actor,
        ReqGenSession session,
        ReqGenCandidate candidate,
        string documentHashOnScreen = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(candidate);

        _projectRoot = projectRoot;
        _actor = actor.Trim();
        _session = session;
        _candidate = candidate;
        _documentHashOnScreen = documentHashOnScreen ?? string.Empty;

        var slots = candidate.Slots;
        RequirementId = slots.Id;
        ItemTitle = slots.Title.Length > 0 ? slots.Title : "(no title yet)";
        KindLabel = TraceNodeViewModel.FormatKind(slots.Kind);
        Process = slots.Process;
        Verification = slots.Verification.Length > 0 ? slots.Verification : "(not set)";
        Owner = slots.Owner.Length > 0 ? slots.Owner : "(not set)";
        LinksText = slots.Links.Count == 0 ? "(no parent links)" : string.Join(", ", slots.Links);
        Description = slots.Description;
        AcceptanceText = string.Join(Environment.NewLine, slots.AcceptanceLines);
        Rationale = slots.Rationale;
        Turn = candidate.Turn;

        // The hash on screen is the hash the record stores, so the reviewer approves a value and not
        // a description of one.
        ContentHash = candidate.ContentHash;
        HashLabel = $"sha256:{RequirementDisplay.ShortHash(candidate.ContentHash)}";
        SessionId = session.SessionId;
        ModelText = string.IsNullOrWhiteSpace(session.Model) ? ReqGenSessionEngine.ManualModel : session.Model;
        TemplateVersion = session.TemplateVersion;
        ProvenanceText =
            $"Turn {Turn} · model {ModelText} · template {TemplateVersion} · session {SessionId}";

        EditDescription = slots.Description;
        EditAcceptance = string.Join(Environment.NewLine, slots.AcceptanceLines);
        RefreshProblems();

        // Re-confirming an edited requirement keeps the file exactly as the reviewer just read it.
        StatusText = _documentHashOnScreen.Length > 0
            ? "Accepting binds the text that is on disk now; the file is not rewritten."
            : "Nothing is written until you accept.";
    }

    public string RequirementId { get; }
    public string ItemTitle { get; }
    public string KindLabel { get; }
    public string Process { get; }
    public string Verification { get; }
    public string Owner { get; }
    public string LinksText { get; }
    public string Description { get; }
    public string AcceptanceText { get; }
    public string Rationale { get; }
    public int Turn { get; }
    public string ContentHash { get; }
    public string HashLabel { get; }
    public string SessionId { get; }
    public string ModelText { get; }
    public string TemplateVersion { get; }
    public string ProvenanceText { get; }

    public bool HasRationale => Rationale.Trim().Length > 0;

    /// <summary>The accepted or rejected result, once one exists.</summary>
    public ReqGenConfirmResult? Result { get; private set; }

    /// <summary>Raised after the decision is recorded, so the window can close with the result.</summary>
    public event EventHandler<ReqGenConfirmResult>? Decided;

    public ObservableCollection<RequirementProblemViewModel> Problems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAccept))]
    [NotifyPropertyChangedFor(nameof(CanReject))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "Nothing is written until you accept.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAccept))]
    private bool _hasBlockingProblems;

    [ObservableProperty]
    private bool _hasProblems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAccept))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _isEditing;

    [ObservableProperty]
    private string _editDescription = string.Empty;

    [ObservableProperty]
    private string _editAcceptance = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReject))]
    private string _rejectReason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _hasLockConflict;

    private ReqGenDecisionKind _lastDecision = ReqGenDecisionKind.Accept;

    public bool HasError => ErrorText.Length > 0;

    /// <summary>True while a lock conflict is the only thing standing between the reviewer and a retry.</summary>
    public bool CanRetry => HasLockConflict && !IsBusy;

    public bool CanAccept => !IsBusy && !HasBlockingProblems;

    public bool CanReject => !IsBusy && RejectReason.Trim().Length > 0;

    public bool CanEdit => !IsBusy;

    /// <summary>Accept as shown, or accept the edited text when the edit form is open.</summary>
    [RelayCommand]
    private Task AcceptAsync() => ConfirmAsync(IsEditing ? ReqGenDecisionKind.Edit : ReqGenDecisionKind.Accept);

    /// <summary>Repeats the decision that hit the lock, once the other writer is done.</summary>
    [RelayCommand]
    private Task RetryAsync() => ConfirmAsync(_lastDecision);

    [RelayCommand]
    private void BeginEdit()
    {
        EditDescription = _candidate.Slots.Description;
        EditAcceptance = string.Join(Environment.NewLine, _candidate.Slots.AcceptanceLines);
        IsEditing = true;
        RefreshProblems();
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditing = false;
        ErrorText = string.Empty;
        RefreshProblems();
    }

    /// <summary>A rejection always states a reason; the panel refuses to record one without it.</summary>
    [RelayCommand]
    private Task RejectAsync() => RejectReason.Trim().Length == 0
        ? Task.CompletedTask
        : ConfirmAsync(ReqGenDecisionKind.Reject);

    private async Task ConfirmAsync(ReqGenDecisionKind decision)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        _lastDecision = decision;
        HasLockConflict = false;
        ErrorText = string.Empty;
        try
        {
            var slots = decision == ReqGenDecisionKind.Reject || !IsEditing
                ? _candidate.Slots
                : EditedSlots();
            var result = await new ReqGenConfirmService(_projectRoot, _actor)
                .ConfirmAsync(new ReqGenConfirmRequest
                {
                    Slots = slots,
                    Decision = decision,
                    Reason = decision == ReqGenDecisionKind.Reject ? RejectReason : string.Empty,
                    SessionId = _session.SessionId,
                    Model = _session.Model,
                    TemplateVersion = _session.TemplateVersion,
                    Turn = _candidate.Turn,
                    DocumentReviewedInPlace = _documentHashOnScreen.Length > 0,
                    ExpectedDocumentHash = _documentHashOnScreen
                })
                .ConfigureAwait(true);

            Result = result;
            StatusText = Describe(result);
            Decided?.Invoke(this, result);
        }
        catch (ReqGenValidationException exception)
        {
            ShowProblems(exception.Problems);
            ErrorText = string.Join(" ", exception.Problems.Select(problem => problem.Message));
        }
        catch (TraceProjectLockException exception)
        {
            // Another window or another person holds the project lock: nothing was written, and the
            // panel keeps everything the reviewer typed so they can retry once the writer is done.
            ErrorText = exception.Message;
            HasLockConflict = true;
        }
        catch (ReqGenWriteConflictException exception)
        {
            ErrorText =
                $"{exception.RelativePath} changed on disk after this panel was opened, so nothing was overwritten. "
                + "Rescan the project and review the file again.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or NotSupportedException)
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private ReqGenSlots EditedSlots() => _candidate.Slots with
    {
        Description = EditDescription.Trim(),
        Acceptance = RequirementDisplay.SplitLines(EditAcceptance)
    };

    private static string Describe(ReqGenConfirmResult result)
    {
        var id = result.Record.RequirementId;
        var signature = result.SignatureText.Length > 0 ? $" {result.SignatureText}." : string.Empty;
        if (result.AlreadyRecorded)
        {
            return $"{id} already carries this decision; no duplicate record was written.{signature}";
        }

        if (result.Record.IsRejected)
        {
            return $"{id} rejected. The reason is in the evidence record; nothing was written to the project.{signature}";
        }

        return result.FileWritten
            ? $"{id} accepted and written to {result.RelativePath}.{signature}"
            : $"{id} accepted; the file was already in place.{signature}";
    }

    private void ShowProblems(IReadOnlyList<ReqGenProblem> problems)
    {
        Problems.Clear();
        foreach (var problem in problems)
        {
            Problems.Add(new RequirementProblemViewModel(problem));
        }

        HasProblems = Problems.Count > 0;
        HasBlockingProblems = Problems.Any(problem => problem.IsBlocking);
    }

    /// <summary>
    /// Runs the same validator the confirmation service runs, so a blocking gap is visible before the
    /// reviewer presses accept instead of after (FR-2.1: a warning is never a silent pass).
    /// </summary>
    private void RefreshProblems()
    {
        var slots = IsEditing ? EditedSlots() : _candidate.Slots;
        var problems = new List<ReqGenProblem>();
        foreach (var field in ReqGenValidator.MissingRequired(slots))
        {
            problems.Add(new ReqGenProblem(field, $"The slot '{field}' is still empty.", true));
        }

        foreach (var problem in ReqGenValidator.Validate(slots))
        {
            if (!problems.Any(existing => string.Equals(existing.Message, problem.Message, StringComparison.Ordinal)))
            {
                problems.Add(problem);
            }
        }

        ShowProblems(problems);
    }

    partial void OnIsEditingChanged(bool value) => RefreshProblems();

    partial void OnEditDescriptionChanged(string value)
    {
        if (IsEditing)
        {
            RefreshProblems();
        }
    }

    partial void OnEditAcceptanceChanged(string value)
    {
        if (IsEditing)
        {
            RefreshProblems();
        }
    }
}
