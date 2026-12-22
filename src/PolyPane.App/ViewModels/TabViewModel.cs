using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.App.Models;
using PolyPane.Core.Models;
using PolyPane.Core.Services;

namespace PolyPane.App.ViewModels;

public sealed class TabViewModel : ObservableObject, IDisposable
{
    private enum HistoryChange
    {
        Add,
        Reset,
        Preserve
    }

    private readonly FilePaneViewModel _pane;
    private readonly IFileSystemService _fileSystem;
    private readonly List<string> _history = [];
    private List<FileItemViewModel> _currentItems = [];
    private IReadOnlyList<FileItemViewModel> _selectedItems = [];
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _filterCancellation;
    private int _historyIndex = -1;
    private int _loadVersion;
    private bool _suspendFilter;
    private bool _disposed;
    private string _currentPath;
    private string _addressBarText;
    private string _filterText = string.Empty;
    private string _sortBy;
    private bool _sortDescending;
    private bool _isSearchResults;
    private bool _isBusy;
    private string _selectionSummary = "0 items";

    public TabViewModel(
        FilePaneViewModel pane,
        IFileSystemService fileSystem,
        string path,
        string sortBy,
        bool sortDescending,
        Action<TabViewModel> close)
    {
        _pane = pane;
        _fileSystem = fileSystem;
        _currentPath = path;
        _addressBarText = path;
        _sortBy = sortBy;
        _sortDescending = sortDescending;
        _history.Add(path);
        _historyIndex = 0;
        CloseCommand = new RelayCommand(() => close(this));
    }

    public ObservableCollection<FileItemViewModel> Items { get; } = [];
    public IRelayCommand CloseCommand { get; }
    public IReadOnlyList<FileItemViewModel> SelectedItems => _selectedItems;
    public IReadOnlyList<string> SelectedPaths => _selectedItems.Select(item => item.FullPath).ToArray();
    public event Action<IReadOnlyList<FileItemViewModel>>? SelectionRequested;
    public bool CanGoBack => _historyIndex > 0;
    public bool CanGoForward => _historyIndex >= 0 && _historyIndex < _history.Count - 1;
    public WorkspaceViewModel Workspace => _pane.Workspace;

    public string CurrentPath
    {
        get => _currentPath;
        private set
        {
            if (SetProperty(ref _currentPath, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string DisplayTitle
    {
        get
        {
            var trimmed = CurrentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? CurrentPath : name;
        }
    }

    public string AddressBarText
    {
        get => _addressBarText;
        set => SetProperty(ref _addressBarText, value);
    }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (!SetProperty(ref _filterText, value) || _suspendFilter)
            {
                return;
            }

            _filterCancellation?.Cancel();
            _filterCancellation = new CancellationTokenSource();
            _ = SearchAfterDelayAsync(_filterCancellation.Token);
        }
    }

    public string SortBy
    {
        get => _sortBy;
        private set => SetProperty(ref _sortBy, value);
    }

    public bool SortDescending
    {
        get => _sortDescending;
        private set => SetProperty(ref _sortDescending, value);
    }

    public bool IsSearchResults
    {
        get => _isSearchResults;
        private set => SetProperty(ref _isSearchResults, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string SelectionSummary
    {
        get => _selectionSummary;
        private set => SetProperty(ref _selectionSummary, value);
    }

    public async Task<bool> NavigateAsync(string path, bool addToHistory = true)
    {
        _filterCancellation?.Cancel();
        return await LoadDirectoryAsync(path, addToHistory ? HistoryChange.Add : HistoryChange.Reset);
    }

    public async Task<bool> NavigateFromAddressAsync()
    {
        var requestedPath = AddressBarText;
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            AddressBarText = CurrentPath;
            return false;
        }

        var success = await NavigateAsync(requestedPath);
        if (!success)
        {
            AddressBarText = CurrentPath;
        }

        return success;
    }

    public Task<bool> RefreshAsync() => LoadCurrentAsync();

    public async Task<bool> GoBackAsync()
    {
        if (!CanGoBack)
        {
            return false;
        }

        var targetIndex = _historyIndex - 1;
        if (!await LoadDirectoryAsync(_history[targetIndex], HistoryChange.Preserve))
        {
            return false;
        }

        _historyIndex = targetIndex;
        NotifyHistoryChanged();
        return true;
    }

    public async Task<bool> GoForwardAsync()
    {
        if (!CanGoForward)
        {
            return false;
        }

        var targetIndex = _historyIndex + 1;
        if (!await LoadDirectoryAsync(_history[targetIndex], HistoryChange.Preserve))
        {
            return false;
        }

        _historyIndex = targetIndex;
        NotifyHistoryChanged();
        return true;
    }

    public Task<bool> GoUpAsync()
    {
        var parent = _fileSystem.GetParentPath(CurrentPath);
        return string.IsNullOrWhiteSpace(parent) ? Task.FromResult(false) : NavigateAsync(parent);
    }

    public void SetSort(string? sortBy)
    {
        if (sortBy is not ("Name" or "Size" or "Modified" or "Type"))
        {
            return;
        }

        if (string.Equals(SortBy, sortBy, StringComparison.OrdinalIgnoreCase))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortBy = sortBy;
            SortDescending = false;
        }

        RebuildItems();
    }

    public void SetSelection(IEnumerable<FileItemViewModel> selectedItems, bool notifyView = false)
    {
        _selectedItems = selectedItems.Distinct().ToArray();
        var selectedBytes = _selectedItems.Where(item => !item.IsDirectory).Sum(item => item.Size);
        SelectionSummary = _selectedItems.Count == 0
            ? $"{Items.Count} items"
            : $"{_selectedItems.Count} selected of {Items.Count} items - {DisplayText.Bytes(selectedBytes)}";
        _pane.Workspace.NotifySelectionChanged();
        if (notifyView)
        {
            SelectionRequested?.Invoke(_selectedItems);
        }
    }

    public async Task OpenAsync(FileItemViewModel item)
    {
        if (item.IsDirectory)
        {
            await NavigateAsync(item.FullPath);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.FullPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Workspace.ReportError($"Could not open '{item.Name}': {ex.Message}");
        }
    }

    public TabSettings ToSettings() => new() { Path = CurrentPath };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loadCancellation?.Cancel();
        _filterCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _filterCancellation?.Dispose();
    }

    private async Task<bool> LoadDirectoryAsync(string path, HistoryChange historyChange)
    {
        string fullPath;
        try
        {
            fullPath = _fileSystem.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Workspace.ReportError($"Invalid path: {ex.Message}");
            return false;
        }

        if (!_fileSystem.Exists(fullPath) || !Directory.Exists(fullPath))
        {
            Workspace.ReportError($"The folder does not exist or is not a directory: '{fullPath}'.");
            return false;
        }

        var (cancellation, version) = BeginLoad();
        try
        {
            var listing = await _fileSystem.ListAsync(fullPath, Workspace.ShowHidden, cancellation.Token);
            if (version != _loadVersion)
            {
                return false;
            }

            _suspendFilter = true;
            FilterText = string.Empty;
            _suspendFilter = false;
            CurrentPath = listing.Path;
            AddressBarText = listing.Path;
            IsSearchResults = false;
            _currentItems = listing.Entries.Select(entry => new FileItemViewModel(entry)).ToList();
            UpdateHistory(listing.Path, historyChange);
            RebuildItems();
            ReportWarnings(listing.Warnings);
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                Workspace.ReportError($"Could not open '{fullPath}': {ex.Message}");
            }

            return false;
        }
        finally
        {
            EndLoad(version);
        }
    }

    private async Task<bool> LoadCurrentAsync()
    {
        var path = CurrentPath;
        var query = FilterText.Trim();
        var (cancellation, version) = BeginLoad();
        try
        {
            IReadOnlyList<FileEntry> entries;
            IReadOnlyList<string> warnings = [];
            if (query.Length == 0)
            {
                var listing = await _fileSystem.ListAsync(path, Workspace.ShowHidden, cancellation.Token);
                entries = listing.Entries;
                warnings = listing.Warnings;
            }
            else
            {
                entries = await _fileSystem.SearchAsync(path, query, Workspace.ShowHidden, cancellationToken: cancellation.Token);
            }

            if (version != _loadVersion)
            {
                return false;
            }

            _currentItems = entries.Select(entry => new FileItemViewModel(entry)).ToList();
            IsSearchResults = query.Length > 0;
            RebuildItems();
            ReportWarnings(warnings);
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                Workspace.ReportError(query.Length == 0
                    ? $"Could not refresh '{path}': {ex.Message}"
                    : $"Search failed: {ex.Message}");
            }

            return false;
        }
        finally
        {
            EndLoad(version);
        }
    }

    private async Task SearchAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(350, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                await LoadCurrentAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private (CancellationTokenSource Cancellation, int Version) BeginLoad()
    {
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var version = ++_loadVersion;
        IsBusy = true;
        return (_loadCancellation, version);
    }

    private void EndLoad(int version)
    {
        if (version == _loadVersion)
        {
            IsBusy = false;
        }
    }

    private void UpdateHistory(string path, HistoryChange change)
    {
        if (change == HistoryChange.Reset)
        {
            _history.Clear();
            _history.Add(path);
            _historyIndex = 0;
        }
        else if (change == HistoryChange.Add)
        {
            if (_historyIndex >= 0 && _historyIndex < _history.Count - 1)
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            }

            if (_history.Count == 0 || !string.Equals(_history[^1], path, StringComparison.Ordinal))
            {
                _history.Add(path);
            }

            _historyIndex = _history.Count - 1;
        }

        NotifyHistoryChanged();
    }

    private void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        _pane.NotifyNavigationStateChanged();
    }

    private void RebuildItems()
    {
        var directoryOrdered = _currentItems.OrderByDescending(item => item.IsDirectory);
        var sorted = SortBy switch
        {
            "Size" => SortDescending
                ? directoryOrdered.ThenByDescending(item => item.Size)
                : directoryOrdered.ThenBy(item => item.Size),
            "Modified" => SortDescending
                ? directoryOrdered.ThenByDescending(item => item.Modified)
                : directoryOrdered.ThenBy(item => item.Modified),
            "Type" => SortDescending
                ? directoryOrdered.ThenByDescending(item => item.TypeText)
                : directoryOrdered.ThenBy(item => item.TypeText),
            _ => SortDescending
                ? directoryOrdered.ThenByDescending(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : directoryOrdered.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
        };

        sorted = sorted.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase);
        Items.Clear();
        foreach (var item in sorted)
        {
            Items.Add(item);
        }

        SetSelection([]);
    }

    private void ReportWarnings(IReadOnlyList<string> warnings)
    {
        if (warnings.Count > 0)
        {
            Workspace.ReportStatus($"{warnings.Count} folder warning(s): {warnings[0]}", true);
        }
    }
}
