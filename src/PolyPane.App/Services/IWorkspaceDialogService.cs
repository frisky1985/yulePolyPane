using PolyPane.App.Models;
using PolyPane.Core.Models;

namespace PolyPane.App.Services;

public interface IWorkspaceDialogService
{
    Task<string?> ShowInputAsync(string title, string prompt, string initialValue = "");
    Task<string?> PickFolderAsync(string title);
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel");
    Task<ConflictDecision> ShowConflictAsync(FileConflict conflict);
    Task<PaneTarget?> SelectTargetAsync(IReadOnlyList<PaneTarget> targets);
    Task ShowComparisonAsync(FileComparisonResult result);
}
