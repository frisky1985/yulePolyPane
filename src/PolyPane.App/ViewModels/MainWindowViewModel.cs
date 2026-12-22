using CommunityToolkit.Mvvm.Input;
using PolyPane.App.Services;
using PolyPane.Core.Models;
using PolyPane.Core.Services;

namespace PolyPane.App.ViewModels;

public sealed partial class MainWindowViewModel : WorkspaceViewModel
{
    private bool _isProcessView;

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
            message => ReportStatus(message));
    }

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
            if (value)
            {
                _ = TraceExplorer.ScanAsync(ActivePane.SelectedTab.CurrentPath);
            }
        }
    }

    public bool IsFilesView => !IsProcessView;

    public event EventHandler? FocusAddressRequested;

    [RelayCommand]
    private void ShowFiles() => IsProcessView = false;

    [RelayCommand]
    private void ShowProcess() => IsProcessView = true;

    [RelayCommand]
    private void FocusAddress() => FocusAddressRequested?.Invoke(this, EventArgs.Empty);

    private async Task OpenTraceSourceAsync(string path)
    {
        IsProcessView = false;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            await ActivePane.SelectedTab.NavigateAsync(directory);
        }

        var item = ActivePane.SelectedTab.Items.FirstOrDefault(candidate =>
            string.Equals(candidate.FullPath, path, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal));
        if (item is not null)
        {
            ActivePane.SelectedTab.SetSelection([item], notifyView: true);
        }

        ReportStatus($"Located trace source '{Path.GetFileName(path)}'.");
    }

    protected override void ApplyAdditionalSettings(AppSettings settings) =>
        IsProcessView = settings.ProcessView;

    protected override void CaptureAdditionalSettings(AppSettings settings) =>
        settings.ProcessView = IsProcessView;
}
