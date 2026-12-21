using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.App.Models;
using PolyPane.Core.Models;

namespace PolyPane.App.ViewModels;

public sealed partial class TaskCenterViewModel : ObservableObject
{
    private CancellationTokenSource? _cancellation;

    [ObservableProperty]
    private string _description = "No active operation";

    [ObservableProperty]
    private string _currentPath = string.Empty;

    [ObservableProperty]
    private string _progressText = "0 / 0 items";

    [ObservableProperty]
    private string _bytesText = "0 B / 0 B";

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasActivity;

    [ObservableProperty]
    private bool _isCancellationRequested;

    public CancellationToken Token => _cancellation?.Token ?? CancellationToken.None;
    public IProgress<OperationProgress>? Progress { get; private set; }

    public void Begin(string description)
    {
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        Progress = new Progress<OperationProgress>(Update);
        Description = description;
        CurrentPath = string.Empty;
        ProgressText = "Preparing...";
        BytesText = "0 B / 0 B";
        ProgressValue = 0;
        IsCancellationRequested = false;
        HasActivity = true;
        IsRunning = true;
    }

    public void Complete(OperationResult result)
    {
        IsRunning = false;
        IsCancellationRequested = false;
        ProgressValue = result.Cancelled ? ProgressValue : 100;
        Description = result.Cancelled ? "Operation cancelled" : result.Success ? "Operation completed" : "Operation completed with errors";
        ProgressText = $"{result.Succeeded} succeeded, {result.Skipped} skipped, {result.Errors.Count} errors";
        if (!string.IsNullOrWhiteSpace(result.Message))
        {
            CurrentPath = result.Message;
        }
    }

    public void Fail(string message)
    {
        IsRunning = false;
        Description = "Operation failed";
        CurrentPath = message;
        ProgressText = message;
    }

    private void Update(OperationProgress progress)
    {
        CurrentPath = progress.Status ?? progress.CurrentPath;
        ProgressText = $"{progress.ProcessedItems} / {progress.TotalItems} items";
        BytesText = $"{DisplayText.Bytes(progress.ProcessedBytes)} / {DisplayText.Bytes(progress.TotalBytes)}";
        if (progress.TotalBytes > 0)
        {
            ProgressValue = Math.Clamp(progress.ProcessedBytes * 100d / progress.TotalBytes, 0, 100);
        }
        else if (progress.TotalItems > 0)
        {
            ProgressValue = Math.Clamp(progress.ProcessedItems * 100d / progress.TotalItems, 0, 100);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (_cancellation is null || _cancellation.IsCancellationRequested)
        {
            return;
        }

        IsCancellationRequested = true;
        CurrentPath = "Cancellation requested; finishing the current item...";
        _cancellation.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanDismiss))]
    private void Dismiss() => HasActivity = false;

    private bool CanCancel() => IsRunning;
    private bool CanDismiss() => !IsRunning;

    partial void OnIsRunningChanged(bool value)
    {
        CancelCommand.NotifyCanExecuteChanged();
        DismissCommand.NotifyCanExecuteChanged();
    }
}
