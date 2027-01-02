using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PolyPane.App.Models;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Models;
using PolyPane.Core.Traceability;

namespace PolyPane.App.Services;

public sealed class WindowDialogService : IWorkspaceDialogService
{
    public Window? Owner { get; set; }

    public async Task<string?> ShowInputAsync(string title, string prompt, string initialValue = "")
    {
        var dialog = new InputDialog(new InputDialogViewModel(title, prompt, initialValue));
        return await dialog.ShowDialog<string?>(RequireOwner());
    }

    public async Task<AiSettingsDraft?> ShowAiSettingsAsync(AiSettingsDraft draft)
    {
        var dialog = new AiSettingsDialog(new AiSettingsDialogViewModel(draft));
        return await dialog.ShowDialog<AiSettingsDraft?>(RequireOwner());
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var owner = RequireOwner();
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFileAsync(string title, string? startFolder, params string[] extensions)
    {
        var owner = RequireOwner();
        var start = string.IsNullOrWhiteSpace(startFolder)
            ? null
            : await owner.StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = extensions
                .Select(extension => new FilePickerFileType($"{extension.TrimStart('.').ToUpperInvariant()} file")
                {
                    Patterns = [$"*{extension}"]
                })
                .ToList()
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel")
    {
        var dialog = new MessageDialog
        {
            DataContext = new MessageDialogViewModel(title, message, confirmText, cancelText)
        };
        return await dialog.ShowDialog<bool>(RequireOwner());
    }

    public async Task<ConflictDecision> ShowConflictAsync(FileConflict conflict)
    {
        var dialog = new ConflictDialog(new ConflictDialogViewModel(conflict));
        return await dialog.ShowDialog<ConflictDecision?>(RequireOwner()) ?? new ConflictDecision(ConflictAction.Cancel);
    }

    public async Task<PaneTarget?> SelectTargetAsync(IReadOnlyList<PaneTarget> targets)
    {
        var dialog = new TargetDialog
        {
            DataContext = new TargetDialogViewModel(targets)
        };
        return await dialog.ShowDialog<PaneTarget?>(RequireOwner());
    }

    public async Task ShowComparisonAsync(FileComparisonResult result)
    {
        var dialog = new CompareDialog
        {
            DataContext = new ComparisonDialogViewModel(result)
        };
        await dialog.ShowDialog(RequireOwner());
    }

    public async Task ShowGitHistoryAsync(string path, IReadOnlyList<PolyPane.Core.Traceability.GitHistoryEntry> entries)
    {
        var dialog = new GitHistoryDialog
        {
            DataContext = new GitHistoryDialogViewModel(path, entries)
        };
        await dialog.ShowDialog(RequireOwner());
    }

    public async Task<RequirementSessionOutcome?> ShowRequirementSessionAsync(string projectRoot, string actor)
    {
        var owner = RequireOwner();

        // The confirmation panel is opened from the session panel, so it is owned by it: closing the
        // session cannot leave a confirmation panel behind.
        RequirementSessionDialog? sessionDialog = null;
        var viewModel = new RequirementSessionViewModel(
            projectRoot,
            actor,
            review: async (session, candidate) =>
            {
                var review = new RequirementReviewDialog(
                    new RequirementReviewViewModel(projectRoot, actor, session, candidate));
                return await review.ShowDialog<ReqGenConfirmResult?>(sessionDialog ?? owner);
            });

        sessionDialog = new RequirementSessionDialog(viewModel);
        try
        {
            return await sessionDialog.ShowDialog<RequirementSessionOutcome?>(owner);
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    public async Task<ReqGenConfirmResult?> ShowRequirementReconfirmAsync(
        string projectRoot,
        string actor,
        ReqGenSlots slots,
        string documentHash)
    {
        // A session is only the frame the review panel reads its provenance from. Re-confirming has no
        // dialogue, so the frame says so instead of pretending a turn produced this text.
        var session = new ReqGenSession
        {
            SessionId = "reconfirm-" + Guid.NewGuid().ToString("N")[..8],
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            CreatedBy = actor,
            Process = slots.Process,
            ItemKind = slots.Kind,
            Parents = slots.Links,
            Model = ReqGenSessionEngine.ManualModel,
            TemplateVersion = string.Empty,
            Candidates =
            [
                new ReqGenCandidate
                {
                    Slots = slots,
                    State = ReqGenCandidateStates.Ready,
                    Turn = 0,
                    ContentHash = ReqGenWriter.ContentHash(slots)
                }
            ]
        };

        var review = new RequirementReviewDialog(
            new RequirementReviewViewModel(projectRoot, actor, session, session.Candidate!, documentHash));
        return await review.ShowDialog<ReqGenConfirmResult?>(RequireOwner());
    }

    private Window RequireOwner() => Owner ?? throw new InvalidOperationException("The main window is not available for dialogs.");}
