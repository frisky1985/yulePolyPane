using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.App.Tests;

/// <summary>
/// Task 3.3 and 3.4: the confirmation panel and the session panel. These tests drive the view models
/// the windows bind to, plus a headless instantiation of both windows, which proves the XAML compiles
/// and the views build — not that the layout looks right on a real display (AGENTS.md UI gate).
/// </summary>
public sealed class RequirementPanelTests
{
    private static readonly DateTimeOffset FrozenClock = DateTimeOffset.UnixEpoch;

    /// <summary>The hash the panels show, shortened to twelve characters so it fits a chip.</summary>
    private static string RequirementDisplay_ShortHash(string hash)
    {
        var value = hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? hash[7..] : hash;
        return value.Length <= 12 ? value : value[..12];
    }

    private static ReqGenSlots CompleteSlots(string id) => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = "Doors lock when the vehicle moves",
        Description = "The body controller shall lock all doors above 5 km/h.",
        Acceptance = ["All four doors report locked within 200 ms of the trigger."],
        Verification = "test",
        Process = "SYS.2",
        Owner = "zhang"
    };

    /// <summary>Builds a session with one ready candidate through the offline (manual) path.</summary>
    private static async Task<(ReqGenSession Session, ReqGenCandidate Candidate)> ReadyCandidateAsync(string root)
    {
        using var engine = new ReqGenSessionEngine(root, complete: null, () => FrozenClock);
        var session = await engine.StartAsync(new ReqGenSessionStart
        {
            Process = "SYS.2",
            ItemKind = TraceNodeKind.SystemRequirement,
            CreatedBy = "zhang"
        });
        var applied = await engine.ApplyManualAsync(session, CompleteSlots(session.Candidate!.Slots.Id));
        Assert.True(applied.Ready);
        return (applied.Session, applied.Candidate!);
    }

    [AvaloniaFact]
    public async Task Review_panel_states_the_slots_the_hash_and_the_turn()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);

        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);

        Assert.Equal(candidate.Slots.Id, viewModel.RequirementId);
        Assert.Equal("SYS.2", viewModel.Process);
        Assert.Equal("test", viewModel.Verification);
        Assert.Equal("zhang", viewModel.Owner);
        Assert.Contains("200 ms", viewModel.AcceptanceText, StringComparison.Ordinal);
        Assert.Equal(candidate.Turn, viewModel.Turn);
        Assert.Contains($"Turn {candidate.Turn}", viewModel.ProvenanceText, StringComparison.Ordinal);
        Assert.Equal(RequirementDisplay_ShortHash(candidate.ContentHash), RequirementDisplay_ShortHash(viewModel.ContentHash));
        Assert.StartsWith("sha256:", viewModel.HashLabel, StringComparison.Ordinal);
        Assert.True(viewModel.CanAccept);
        Assert.False(viewModel.HasBlockingProblems);
    }

    [AvaloniaFact]
    public async Task Accepting_writes_the_requirement_its_record_and_a_default_draft_status()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);
        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);

        await viewModel.AcceptCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.Result);
        Assert.True(viewModel.Result!.FileWritten);
        Assert.False(viewModel.HasError);
        var path = Path.Combine(temp.Root, "requirements", "sys.2", candidate.Slots.Id + ".md");
        Assert.True(File.Exists(path));
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("```polypane-doc", text, StringComparison.Ordinal);
        Assert.Contains("draft", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("approved", text, StringComparison.OrdinalIgnoreCase);

        var record = await new ReqGenStore(temp.Root).ReadLatestAsync(candidate.Slots.Id);
        Assert.NotNull(record);
        Assert.True(record!.IsConfirmed);
        Assert.Equal("zhang", record.ConfirmedBy);
        Assert.Equal(candidate.ContentHash, record.ContentHash);
    }

    [AvaloniaFact]
    public async Task Rejecting_needs_a_reason_and_never_writes_the_file()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);
        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);

        Assert.False(viewModel.CanReject);
        await viewModel.RejectCommand.ExecuteAsync(null);
        Assert.Null(viewModel.Result);

        viewModel.RejectReason = "The acceptance criterion is not measurable.";
        Assert.True(viewModel.CanReject);
        await viewModel.RejectCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.Result);
        Assert.True(viewModel.Result!.Record.IsRejected);
        Assert.False(viewModel.Result.FileWritten);
        Assert.False(File.Exists(Path.Combine(temp.Root, "requirements", "sys.2", candidate.Slots.Id + ".md")));
        var record = await new ReqGenStore(temp.Root).ReadLatestAsync(candidate.Slots.Id);
        Assert.Equal(ReqGenDecisionNames.Rejected, record!.LatestDecision);
        Assert.Contains("not measurable", record.Decisions[^1].Reason, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Editing_only_reaches_the_text_and_the_acceptance_criteria()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);
        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);

        viewModel.BeginEditCommand.Execute(null);
        Assert.True(viewModel.IsEditing);
        viewModel.EditDescription = "The body controller shall lock every door above 5 km/h.";
        viewModel.EditAcceptance = "Each door reports locked within 150 ms." + Environment.NewLine + "Every door reports locked.";
        await viewModel.AcceptCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.Result);
        Assert.Equal(ReqGenDecisionNames.Edited, viewModel.Result!.Record.LatestDecision);
        var text = await File.ReadAllTextAsync(
            Path.Combine(temp.Root, "requirements", "sys.2", candidate.Slots.Id + ".md"));
        Assert.Contains("lock every door above 5 km/h", text, StringComparison.Ordinal);
        Assert.Contains("within 150 ms", text, StringComparison.Ordinal);
        // The identifier, process and owner are not editable here, so they stay what the session allocated.
        Assert.Equal(candidate.Slots.Id, viewModel.Result.Record.RequirementId);
        Assert.Equal("SYS.2", viewModel.Result.Record.Process);
    }

    [AvaloniaFact]
    public async Task A_blocking_problem_disables_accept_instead_of_failing_later()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);
        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);

        viewModel.BeginEditCommand.Execute(null);
        viewModel.EditAcceptance = string.Empty;

        Assert.True(viewModel.HasBlockingProblems);
        Assert.False(viewModel.CanAccept);
        Assert.Contains(viewModel.Problems, problem => problem.Field == "acceptance" && problem.IsBlocking);
    }

    [AvaloniaFact]
    public async Task A_session_without_a_model_says_so_and_opens_the_manual_form()
    {
        using var temp = new TempDirectory();
        using var viewModel = new RequirementSessionViewModel(
            temp.Root,
            "zhang",
            engineFactory: _ => Task.FromResult<ReqGenSessionEngine?>(null));
        await viewModel.InitializeAsync();

        Assert.False(viewModel.UsesAi);
        Assert.Equal(RequirementSessionViewModel.NoAiNotice, viewModel.EngineNotice);
        Assert.True(viewModel.IsStartPanelVisible);

        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsStarted);
        Assert.True(viewModel.IsManualEditorOpen);
        Assert.Equal("manual", viewModel.ModelText);
        Assert.False(viewModel.CanSend);
        Assert.True(viewModel.HasMissing);
        Assert.Contains("title", viewModel.MissingText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task The_gap_list_updates_and_the_filled_candidate_becomes_reviewable()
    {
        using var temp = new TempDirectory();
        using var viewModel = new RequirementSessionViewModel(
            temp.Root,
            "zhang",
            engineFactory: _ => Task.FromResult<ReqGenSessionEngine?>(null));
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync(null);

        viewModel.ManualTitle = "Only a title";
        await viewModel.ApplyManualCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasMissing);
        Assert.Contains("owner", viewModel.MissingText, StringComparison.OrdinalIgnoreCase);
        Assert.False(viewModel.SelectedCandidate!.IsReady);

        viewModel.ManualDescription = "The body controller shall lock all doors above 5 km/h.";
        viewModel.ManualAcceptance = "All four doors report locked within 200 ms.";
        viewModel.ManualVerification = "test";
        viewModel.ManualOwner = "zhang";
        await viewModel.ApplyManualCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasMissing);
        Assert.Contains("Every required slot is filled", viewModel.MissingText, StringComparison.Ordinal);
        Assert.Equal(3, viewModel.Candidates.Count);
        Assert.True(viewModel.SelectedCandidate!.IsReady, viewModel.ProblemsText + " | " + viewModel.MissingText);
        Assert.Contains("sha256:", viewModel.SelectedCandidate.Meta, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Confirming_from_the_session_panel_returns_the_identifier_and_marks_the_candidate()
    {
        using var temp = new TempDirectory();
        RequirementReviewViewModel? review = null;
        using var viewModel = new RequirementSessionViewModel(
            temp.Root,
            "zhang",
            engineFactory: _ => Task.FromResult<ReqGenSessionEngine?>(null),
            review: async (session, candidate) =>
            {
                review = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);
                await review.AcceptCommand.ExecuteAsync(null);
                return review.Result;
            });
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync(null);
        viewModel.ManualTitle = "Doors lock when the vehicle moves";
        viewModel.ManualDescription = "The body controller shall lock all doors above 5 km/h.";
        viewModel.ManualAcceptance = "All four doors report locked within 200 ms.";
        viewModel.ManualOwner = "zhang";
        await viewModel.ApplyManualCommand.ExecuteAsync(null);

        await viewModel.ReviewCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasError);
        var id = viewModel.SelectedCandidate!.Candidate.Slots.Id;
        Assert.True(viewModel.ConfirmedIds.Contains(id), viewModel.StatusText + " | " + (review?.ErrorText ?? string.Empty));
        Assert.True(viewModel.SelectedCandidate.IsConfirmed);
        Assert.True(viewModel.ReviewedAny);
        Assert.True(File.Exists(Path.Combine(temp.Root, "requirements", "sys.2", id + ".md")));
        Assert.Equal(id, viewModel.CreateOutcome().ConfirmedIds[^1]);
    }

    [AvaloniaFact]
    public async Task Review_panel_constructs_and_shows_headlessly()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);
        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);

        var window = new RequirementReviewDialog(viewModel) { Width = 900, Height = 760 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => "Accept".Equals(button.Content));
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => "Reject".Equals(button.Content));
            Assert.Contains(
                window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                text => text.Text is { } value && value.Contains("200 ms", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Session_panel_constructs_and_shows_headlessly()
    {
        using var temp = new TempDirectory();
        using var viewModel = new RequirementSessionViewModel(
            temp.Root,
            "zhang",
            engineFactory: _ => Task.FromResult<ReqGenSessionEngine?>(null));

        var window = new RequirementSessionDialog(viewModel) { Width = 1000, Height = 780 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => "Start session".Equals(button.Content));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => "RESUME".Equals(text.Text));
            Assert.Contains(window.GetVisualDescendants().OfType<ScrollViewer>(), _ => true);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_explorer_rescans_and_selects_what_the_session_confirmed()
    {
        using var temp = new TempDirectory();
        var confirmedId = string.Empty;
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            requirementSession: async (root, actor) =>
            {
                using var engine = new ReqGenSessionEngine(root, complete: null, () => FrozenClock);
                var session = await engine.StartAsync(new ReqGenSessionStart
                {
                    Process = "SYS.2",
                    ItemKind = TraceNodeKind.SystemRequirement,
                    CreatedBy = actor
                });
                var applied = await engine.ApplyManualAsync(session, CompleteSlots(session.Candidate!.Slots.Id));
                var confirmation = await new ReqGenConfirmService(root, actor, () => FrozenClock)
                    .ConfirmAsync(new ReqGenConfirmRequest
                    {
                        Slots = applied.Candidate!.Slots,
                        SessionId = session.SessionId,
                        Model = ReqGenSessionEngine.ManualModel,
                        TemplateVersion = session.TemplateVersion,
                        Turn = applied.Candidate.Turn
                    });
                confirmedId = confirmation.Record.RequirementId;
                return new RequirementSessionOutcome
                {
                    ConfirmedIds = [confirmedId],
                    SessionId = session.SessionId
                };
            });

        await viewModel.ScanAsync(temp.Root);
        Assert.True(viewModel.IsEmpty);

        await viewModel.RequirementSessionCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsEmpty);
        Assert.Equal(confirmedId, viewModel.SelectedNode?.Id);
        Assert.Contains(viewModel.TableRows, row => row.Id == confirmedId);
        // The sidebar row has to be reachable, which is what "selected in the tree" means here.
        Assert.Contains(
            viewModel.Groups.SelectMany(group => group.Nodes),
            node => node.Id == confirmedId && node.IsSelected);
        Assert.Contains("Confirmed", viewModel.StatusText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_lock_conflict_keeps_the_panel_and_offers_a_retry()
    {
        using var temp = new TempDirectory();
        var (session, candidate) = await ReadyCandidateAsync(temp.Root);

        // Another process holding the lock: a live process on this machine, and no wait budget so the
        // conflict surfaces immediately instead of after the default 1.5 seconds.
        var traceFolder = Path.Combine(temp.Root, ".polypane", "trace");
        Directory.CreateDirectory(traceFolder);
        await File.WriteAllTextAsync(Path.Combine(traceFolder, "lock.json"), """{"waitMilliseconds":0}""");
        await File.WriteAllTextAsync(
            Path.Combine(traceFolder, ".lock"),
            $$"""
              {"actor":"li","purpose":"confirm {{candidate.Slots.Id}}","processId":{{Environment.ProcessId}},"machine":"{{Environment.MachineName}}","at":"{{DateTimeOffset.UtcNow:O}}"}
              """);

        var viewModel = new RequirementReviewViewModel(temp.Root, "zhang", session, candidate);
        await viewModel.AcceptCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.True(viewModel.HasLockConflict);
        Assert.True(viewModel.CanRetry);
        Assert.Contains("li", viewModel.ErrorText, StringComparison.Ordinal);
        Assert.Null(viewModel.Result);

        File.Delete(Path.Combine(temp.Root, ".polypane", "trace", ".lock"));
        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasLockConflict);
        Assert.True(viewModel.Result?.FileWritten);
        Assert.Single(await new ReqGenStore(temp.Root).ReadAsync(candidate.Slots.Id));
    }
}
