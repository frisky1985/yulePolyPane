using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using PolyPane.App.Models;
using PolyPane.App.Services;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Models;
using PolyPane.Core.Services;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.App.Tests;

/// <summary>
/// The toolbar trash button and the Delete key share <c>DeleteCommand</c>, so these
/// tests drive the window view model the way that button does: through the command,
/// with the Trace view on screen. The file dialog service is stubbed so a confirm
/// can be answered without a window, and everything else is the production service.
/// </summary>
public sealed class TraceDeleteRoutingTests
{
    private const string Items = """
        ```polypane
        {"id":"STKH-001","kind":"StakeholderRequirement","title":"Avoid obstacles","processes":["SYS.1"],"links":["SYS2-001 refines"]}
        ```

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"Anti-pinch force","processes":["SYS.2"]}
        ```
        """;

    [AvaloniaFact]
    public async Task The_toolbar_delete_removes_the_item_selected_in_the_processes_panel()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(sourcePath, Items);
        var dialogs = new RecordingDialogs();
        var viewModel = CreateViewModel(temp.Root, dialogs);

        viewModel.TraceExplorer.PinnedPath = temp.Root;
        viewModel.IsProcessView = true;
        await viewModel.TraceExplorer.ScanAsync(temp.Root);
        viewModel.TraceExplorer.TableRows.First(row => row.Id == "STKH-001").SelectCommand.Execute(null);

        await viewModel.DeleteCommand.ExecuteAsync(null);

        Assert.True(dialogs.Confirmed);
        Assert.Equal("Delete trace item", dialogs.LastTitle);
        Assert.Contains("STKH-001", dialogs.LastMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("STKH-001", await File.ReadAllTextAsync(sourcePath), StringComparison.Ordinal);
        Assert.Contains("SYS2-001", await File.ReadAllTextAsync(sourcePath), StringComparison.Ordinal);
        Assert.DoesNotContain(viewModel.TraceExplorer.TableRows, row => row.Id == "STKH-001");
    }

    [AvaloniaFact]
    public async Task A_cancelled_confirm_keeps_the_item_in_the_file_and_in_the_panel()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(sourcePath, Items);
        var dialogs = new RecordingDialogs { Answer = false };
        var viewModel = CreateViewModel(temp.Root, dialogs);

        viewModel.TraceExplorer.PinnedPath = temp.Root;
        viewModel.IsProcessView = true;
        await viewModel.TraceExplorer.ScanAsync(temp.Root);
        viewModel.TraceExplorer.TableRows.First(row => row.Id == "STKH-001").SelectCommand.Execute(null);

        await viewModel.DeleteCommand.ExecuteAsync(null);

        Assert.True(dialogs.Confirmed);
        Assert.Equal(Items, await File.ReadAllTextAsync(sourcePath));
        Assert.Contains(viewModel.TraceExplorer.TableRows, row => row.Id == "STKH-001");
    }

    [AvaloniaFact]
    public async Task The_panel_delete_button_is_only_live_while_an_item_is_selected()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(sourcePath, Items);
        var dialogs = new RecordingDialogs();
        var viewModel = CreateViewModel(temp.Root, dialogs);

        Assert.False(viewModel.TraceExplorer.DeleteSelectedNodeCommand.CanExecute(null));

        await viewModel.TraceExplorer.ScanAsync(temp.Root);
        Assert.True(viewModel.TraceExplorer.DeleteSelectedNodeCommand.CanExecute(null));

        await viewModel.TraceExplorer.DeleteSelectedNodeCommand.ExecuteAsync(null);

        Assert.True(dialogs.Confirmed);
        Assert.Equal("SYS2-001", viewModel.TraceExplorer.SelectedNode?.Id);
        Assert.DoesNotContain(viewModel.TraceExplorer.TableRows, row => row.Id == "STKH-001");

        await viewModel.TraceExplorer.DeleteSelectedNodeCommand.ExecuteAsync(null);

        Assert.True(viewModel.TraceExplorer.IsEmpty);
        Assert.False(viewModel.TraceExplorer.DeleteSelectedNodeCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task The_window_wires_both_delete_buttons_to_their_commands()
    {
        using var temp = new TempDirectory();
        var window = new MainWindow();
        var viewModel = Assert.IsType<MainWindowViewModel>(window.DataContext);

        var toolbar = window.FindControl<Button>("DeleteButton");
        Assert.NotNull(toolbar);
        Assert.Same(viewModel.DeleteCommand, toolbar.Command);
        Assert.Equal("Move selected items to Recycle Bin (Delete)", viewModel.DeleteToolTip);

        var panel = window.FindControl<Button>("DeleteTraceItemButton");
        Assert.NotNull(panel);
        Assert.Same(viewModel.TraceExplorer.DeleteSelectedNodeCommand, panel.Command);

        viewModel.TraceExplorer.PinnedPath = temp.Root;
        viewModel.IsProcessView = true;
        await viewModel.TraceExplorer.ScanAsync(temp.Root);
        Assert.Equal("Delete the selected trace item (Delete)", viewModel.DeleteToolTip);
    }

    private static MainWindowViewModel CreateViewModel(string settingsRoot, RecordingDialogs dialogs)
    {
        var fileSystem = new FileSystemService();
        return new MainWindowViewModel(
            fileSystem,
            new FileOperationService(fileSystem, new PlatformTrashService()),
            new FileComparisonService(),
            new JsonSettingsService(Path.Combine(settingsRoot, ".settings")),
            dialogs);
    }

    private sealed class RecordingDialogs : IWorkspaceDialogService
    {
        public bool Answer { get; init; } = true;
        public bool Confirmed { get; private set; }
        public string LastTitle { get; private set; } = string.Empty;
        public string LastMessage { get; private set; } = string.Empty;

        public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel")
        {
            Confirmed = true;
            LastTitle = title;
            LastMessage = message;
            return Task.FromResult(Answer);
        }

        public Task<string?> ShowInputAsync(string title, string prompt, string initialValue = "") =>
            Task.FromResult<string?>(null);

        public Task<AiSettingsDraft?> ShowAiSettingsAsync(AiSettingsDraft draft) =>
            Task.FromResult<AiSettingsDraft?>(draft);

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);

        public Task<string?> PickFileAsync(string title, string? startFolder, params string[] extensions) =>
            Task.FromResult<string?>(null);

        public Task<ConflictDecision> ShowConflictAsync(FileConflict conflict) =>
            Task.FromResult(new ConflictDecision(ConflictAction.Cancel));

        public Task<PaneTarget?> SelectTargetAsync(IReadOnlyList<PaneTarget> targets) =>
            Task.FromResult<PaneTarget?>(null);

        public Task ShowComparisonAsync(FileComparisonResult result) => Task.CompletedTask;

        public Task ShowGitHistoryAsync(string path, IReadOnlyList<PolyPane.Core.Traceability.GitHistoryEntry> entries) =>
            Task.CompletedTask;

        public Task<RequirementSessionOutcome?> ShowRequirementSessionAsync(string projectRoot, string actor) =>
            Task.FromResult<RequirementSessionOutcome?>(null);

        public Task<ReqGenConfirmResult?> ShowRequirementReconfirmAsync(
            string projectRoot,
            string actor,
            ReqGenSlots slots,
            string documentHash) =>
            Task.FromResult<ReqGenConfirmResult?>(null);
    }
}
