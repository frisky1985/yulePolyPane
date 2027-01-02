using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.App.Services;
using PolyPane.Core.Models;
using PolyPane.Core.Services;

namespace PolyPane.App.ViewModels;

public sealed partial class MainWindowViewModel : WorkspaceViewModel
{
    private const double MinPaneRatio = 0.15;
    private const double MaxPaneRatio = 0.85;

    private bool _isProcessView;

    [ObservableProperty]
    private double _twoPaneColumnRatio = 0.5;

    [ObservableProperty]
    private double _fourPaneColumnRatio = 0.5;

    [ObservableProperty]
    private double _fourPaneRowRatio = 0.5;

    public MainWindowViewModel(
        IFileSystemService fileSystem,
        IFileOperationService operations,
        IFileComparisonService comparisons,
        ISettingsService settings,
        IWorkspaceDialogService dialogs)
        : base(fileSystem, operations, comparisons, settings, dialogs)
    {
        TraceExplorer = new TraceExplorerViewModel(
            () => ActivePane.SelectedTab.CurrentPath,
            OpenTraceSourceAsync,
            message => ReportStatus(message),
            () => dialogs.PickFolderAsync("Select a project folder"),
            startFolder => dialogs.PickFileAsync("Select a Word or Excel file to import", startFolder, ".docx", ".xlsx"),
            startFolder => dialogs.PickFileAsync("Select the Excel template to fill", startFolder, ".xlsx"),
            configureAi: draft => dialogs.ShowAiSettingsAsync(draft),
            pickImage: startFolder => dialogs.PickFileAsync(
                "Select an image for this document",
                startFolder,
                ".png",
                ".jpg",
                ".jpeg",
                ".gif",
                ".webp",
                ".bmp"),
            confirm: (title, message, confirmText) => dialogs.ConfirmAsync(title, message, confirmText),
            git: Git,
            requirementSession: (root, actor) => dialogs.ShowRequirementSessionAsync(root, actor),
            requirementReconfirm: (root, actor, slots, documentHash) =>
                dialogs.ShowRequirementReconfirmAsync(root, actor, slots, documentHash));

        // A commit is only allowed to land when the graph still agrees with itself; the gate lives in
        // the trace explorer because that is where the graph is.
        Git.BeforeCommit = TraceExplorer.CheckTraceGateAsync;
    }

    /// <summary>
    /// In the Trace view Delete removes the selected trace item from its Markdown
    /// source; the file panes are not on screen, so they never receive the request.
    /// </summary>
    protected override Task DeleteSelectionAsync(bool permanent) => IsProcessView
        ? TraceExplorer.DeleteSelectedNodeAsync()
        : base.DeleteSelectionAsync(permanent);

    public TraceExplorerViewModel TraceExplorer { get; }

    public bool IsProcessView
    {
        get => _isProcessView;
        set
        {
            if (!SetProperty(ref _isProcessView, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsFilesView));
            OnPropertyChanged(nameof(DeleteToolTip));
            if (value)
            {
                _ = TraceExplorer.ScanAsync(TraceExplorer.ScanTarget);
            }
        }
    }

    public bool IsFilesView => !IsProcessView;

    /// <summary>The toolbar trash button deletes whatever the window is showing.</summary>
    public string DeleteToolTip => IsProcessView
        ? "Delete the selected trace item (Delete)"
        : "Move selected items to Recycle Bin (Delete)";

    public event EventHandler? FocusAddressRequested;

    public event EventHandler? FocusFilterRequested;

    [RelayCommand]
    private void ShowFiles() => IsProcessView = false;

    [RelayCommand]
    private void ShowProcess() => IsProcessView = true;

    [RelayCommand]
    private void FocusAddress() => FocusAddressRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void FocusFilter() => FocusFilterRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Moves the active pane to the next (or previous) visible pane in the current layout.
    /// </summary>
    public void CyclePane(int direction)
    {
        var visible = Panes.Take(Layout).ToList();
        if (visible.Count <= 1)
        {
            return;
        }

        var index = Math.Max(0, visible.IndexOf(ActivePane));
        var next = ((index + direction) % visible.Count + visible.Count) % visible.Count;
        ActivePane = visible[next];
    }

    /// <summary>
    /// Opens a folder passed on the command line, or reveals a file inside its folder.
    /// </summary>
    public async Task OpenStartupPathAsync(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ReportError($"Path could not be resolved: {path}");
            return;
        }

        if (Directory.Exists(fullPath))
        {
            await ActivePane.SelectedTab.NavigateAsync(fullPath);
            return;
        }

        if (File.Exists(fullPath))
        {
            if (await RevealFileAsync(fullPath))
            {
                ReportStatus($"Opened '{Path.GetFileName(fullPath)}'.");
            }

            return;
        }

        ReportError($"Path not found: {path}");
    }

    private async Task<bool> RevealFileAsync(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory) || !await ActivePane.SelectedTab.NavigateAsync(directory))
        {
            return false;
        }

        var item = ActivePane.SelectedTab.Items.FirstOrDefault(candidate =>
            string.Equals(candidate.FullPath, path, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal));
        if (item is not null)
        {
            ActivePane.SelectedTab.SetSelection([item], notifyView: true);
        }

        return true;
    }

    private async Task OpenTraceSourceAsync(string path)
    {
        IsProcessView = false;
        if (!await RevealFileAsync(path))
        {
            ReportError($"Trace source could not be opened: {path}");
            return;
        }

        ReportStatus($"Located trace source '{Path.GetFileName(path)}'.");
    }

    protected override void ApplyAdditionalSettings(AppSettings settings)
    {
        TraceExplorer.PinnedPath = settings.ProcessRoot ?? string.Empty;
        IsProcessView = settings.ProcessView;
        TraceExplorer.AssuranceView = Enum.TryParse<AssuranceViewMode>(settings.AssuranceView, ignoreCase: true, out var view)
            ? view
            : AssuranceViewMode.VModel;
        TwoPaneColumnRatio = NormalizePaneRatio(settings.TwoPaneColumnRatio);
        FourPaneColumnRatio = NormalizePaneRatio(settings.FourPaneColumnRatio);
        FourPaneRowRatio = NormalizePaneRatio(settings.FourPaneRowRatio);
        TraceExplorer.SplitRatio = settings.TraceSplitRatio;
        TraceExplorer.IsAiPinned = settings.AiPanelPinned;
        TraceExplorer.ApplyExpandedGroups(settings.ExpandedProcessGroups);
    }

    protected override void CaptureAdditionalSettings(AppSettings settings)
    {
        settings.ProcessView = IsProcessView;
        settings.AssuranceView = TraceExplorer.AssuranceView.ToString();
        settings.ProcessRoot = TraceExplorer.PinnedPath;
        settings.TwoPaneColumnRatio = NormalizePaneRatio(TwoPaneColumnRatio);
        settings.FourPaneColumnRatio = NormalizePaneRatio(FourPaneColumnRatio);
        settings.FourPaneRowRatio = NormalizePaneRatio(FourPaneRowRatio);
        settings.TraceSplitRatio = TraceExplorer.SplitRatio;
        settings.AiPanelPinned = TraceExplorer.IsAiPinned;
        settings.ExpandedProcessGroups = [.. TraceExplorer.ExpandedGroups];
    }

    private static double NormalizePaneRatio(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinPaneRatio, MaxPaneRatio) : 0.5;
}
