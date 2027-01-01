using PolyPane.App.Models;
using PolyPane.App.ViewModels;
using PolyPane.Core.Models;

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
}
