using PolyPane.App.Models;
using PolyPane.App.ViewModels;
using PolyPane.Core.Models;
using PolyPane.Core.Traceability;

namespace PolyPane.App.Services;

public interface IWorkspaceDialogService
{
    Task<string?> ShowInputAsync(string title, string prompt, string initialValue = "");
    Task<AiSettingsDraft?> ShowAiSettingsAsync(AiSettingsDraft draft);
    Task<string?> PickFolderAsync(string title);
    Task<string?> PickFileAsync(string title, string? startFolder, params string[] extensions);
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel");
    Task<ConflictDecision> ShowConflictAsync(FileConflict conflict);
    Task<PaneTarget?> SelectTargetAsync(IReadOnlyList<PaneTarget> targets);
    Task ShowComparisonAsync(FileComparisonResult result);
    Task ShowGitHistoryAsync(string path, IReadOnlyList<PolyPane.Core.Traceability.GitHistoryEntry> entries);

    /// <summary>
    /// Opens the requirement elicitation session (task 3.4). Returns the identifiers confirmed while
    /// the panel was open, or null when it was closed without one.
    /// </summary>
    Task<RequirementSessionOutcome?> ShowRequirementSessionAsync(string projectRoot, string actor);

    /// <summary>
    /// Opens the confirmation panel for a requirement that already exists on disk, so an edited
    /// (stale) requirement can be re-confirmed without a new elicitation session. The file is not
    /// rewritten: the record binds the text the reviewer just read.
    /// </summary>
    Task<ReqGenConfirmResult?> ShowRequirementReconfirmAsync(
        string projectRoot,
        string actor,
        ReqGenSlots slots,
        string documentHash);
}
