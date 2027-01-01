using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.App.Models;
using PolyPane.App.Services;
using PolyPane.Core.Models;
using PolyPane.Core.Services;

namespace PolyPane.App.ViewModels;

public partial class WorkspaceViewModel : ObservableObject
{
    private readonly IFileSystemService _fileSystem;
    private readonly IFileOperationService _operations;
    private readonly IFileComparisonService _comparisons;
    private readonly ISettingsService _settings;
    private readonly IWorkspaceDialogService _dialogs;
    private ClipboardPayload? _clipboard;
    private bool _initialized;
    private bool _confirmDelete = true;
    private int _layout = 4;
    private bool _showHidden;
    private string _themeMode = "System";
    private FilePaneViewModel _activePane;
    private DirectoryTreeItemViewModel? _selectedDirectory;
    private string _statusMessage = "Ready";
    private bool _hasStatus;
    private bool _isStatusError;

    public WorkspaceViewModel(
        IFileSystemService fileSystem,
        IFileOperationService operations,
        IFileComparisonService comparisons,
        ISettingsService settings,
        IWorkspaceDialogService dialogs)
    {
        _fileSystem = fileSystem;
        _operations = operations;
        _comparisons = comparisons;
        _settings = settings;
        _dialogs = dialogs;
        HomePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(HomePath))
        {
            HomePath = fileSystem.GetFullPath(".");
        }

        // One session for the window: the Files pane and the Processes tree then show the same branch,
        // the same badges and the same config, instead of two snapshots that disagree after a commit.
        // Built before the panes, because each pane mirrors its status changes.
        Git = new GitSession(
            new PolyPane.Core.Traceability.GitClient(),
            (title, message, confirmText) => _dialogs.ConfirmAsync(title, message, confirmText),
            (title, prompt, initial) => _dialogs.ShowInputAsync(title, prompt, initial),
            CompareFilesAsync,
            (path, entries) => _dialogs.ShowGitHistoryAsync(path, entries),
            message => ReportStatus(message));

        for (var index = 0; index < 4; index++)
        {
            Panes.Add(new FilePaneViewModel(this, fileSystem, index + 1, HomePath));
        }

        _activePane = Panes[0];
        UpdateVisiblePanes();
        ActivePane.IsActive = true;
    }

    public GitSession Git { get; }

    public string HomePath { get; }
    public List<FilePaneViewModel> Panes { get; } = [];
    public ObservableCollection<FilePaneViewModel> VisiblePanes { get; } = [];
    public ObservableCollection<DirectoryTreeItemViewModel> DirectoryRoots { get; } = [];
    public ObservableCollection<FavoriteItemViewModel> Favorites { get; } = [];
    public TaskCenterViewModel TaskCenter { get; } = new();
    public string ActiveSelectionSummary => ActivePane.SelectedTab.SelectionSummary;
    public string CurrentLocation => ActivePane.SelectedTab.CurrentPath;
    public bool CanUndo => _operations.CanUndo;
    public bool CanRedo => _operations.CanRedo;

    public FilePaneViewModel ActivePane
    {
        get => _activePane;
        set
        {
            if (!Panes.Contains(value) || !SetProperty(ref _activePane, value))
            {
                return;
            }

            foreach (var pane in Panes)
            {
                pane.IsActive = pane == value;
            }

            OnPropertyChanged(nameof(ActiveSelectionSummary));
            OnPropertyChanged(nameof(CurrentLocation));
            NotifySelectionChanged();
        }
    }

    public int Layout
    {
        get => _layout;
        set
        {
            if (value is not (1 or 2 or 4))
            {
                return;
            }

            if (SetProperty(ref _layout, value))
            {
                UpdateVisiblePanes();
            }
        }
    }

    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (SetProperty(ref _showHidden, value) && _initialized)
            {
                _ = RefreshAllTabsAsync();
            }
        }
    }

    /// <summary>
    /// Light, Dark or System. System defers to the operating system preference and
    /// keeps following it while the app is running.
    /// </summary>
    public string ThemeMode
    {
        get => _themeMode;
        private set
        {
            var normalized = NormalizeThemeMode(value);
            if (!SetProperty(ref _themeMode, normalized))
            {
                return;
            }

            ApplyThemeMode();
            OnPropertyChanged(nameof(IsLightTheme));
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(IsSystemTheme));
            OnPropertyChanged(nameof(ThemeButtonText));
        }
    }

    public bool IsLightTheme => _themeMode == "Light";
    public bool IsDarkTheme => _themeMode == "Dark";
    public bool IsSystemTheme => _themeMode == "System";

    public string ThemeButtonText => _themeMode switch
    {
        "Dark" => "Theme: Dark. Click for System.",
        "System" => "Theme: System. Click for Light.",
        _ => "Theme: Light. Click for Dark."
    };

    public DirectoryTreeItemViewModel? SelectedDirectory
    {
        get => _selectedDirectory;
        set
        {
            if (SetProperty(ref _selectedDirectory, value) && value is { IsPlaceholder: false })
            {
                _ = ActivePane.SelectedTab.NavigateAsync(value.FullPath);
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasStatus
    {
        get => _hasStatus;
        private set => SetProperty(ref _hasStatus, value);
    }

    public bool IsStatusError
    {
        get => _isStatusError;
        private set => SetProperty(ref _isStatusError, value);
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        AppSettings settings;
        try
        {
            settings = await _settings.LoadAsync();
        }
        catch (Exception ex)
        {
            settings = new AppSettings();
            ReportError($"Settings could not be loaded; defaults are in use. {ex.Message}");
        }

        ThemeMode = settings.Theme;
        _showHidden = settings.ShowHidden;
        OnPropertyChanged(nameof(ShowHidden));
        _confirmDelete = settings.ConfirmDelete;

        for (var index = 0; index < Panes.Count; index++)
        {
            Panes[index].RestoreTabs(index < settings.Panes.Count ? settings.Panes[index] : null);
        }

        Favorites.Clear();
        foreach (var favorite in settings.Favorites.Where(item => !string.IsNullOrWhiteSpace(item.Path)))
        {
            Favorites.Add(new FavoriteItemViewModel(this, favorite));
        }

        Layout = settings.Layout;
        BuildDirectoryTree();
        ActivePane = Panes[0];
        UpdateCurrentFavorite();
        _initialized = true;
        await Task.WhenAll(Panes.Select(pane => pane.InitializeAsync()));
        ApplyAdditionalSettings(settings);
        if (!HasStatus)
        {
            ReportStatus("Ready");
        }
    }

    /// <summary>
    /// Lets derived view models restore state that the base workspace does not own.
    /// </summary>
    protected virtual void ApplyAdditionalSettings(AppSettings settings)
    {
    }

    protected virtual void CaptureAdditionalSettings(AppSettings settings)
    {
    }

    public async Task SaveAsync()
    {
        var settings = new AppSettings
        {
            Layout = Layout,
            Theme = ThemeMode,
            ShowHidden = ShowHidden,
            ConfirmDelete = _confirmDelete,
            Favorites = Favorites.Select(item => item.Favorite).ToList(),
            Panes = Panes.Select(pane => pane.ToSettings()).ToList()
        };
        CaptureAdditionalSettings(settings);

        try
        {
            await _settings.SaveAsync(settings);
        }
        catch (Exception ex)
        {
            ReportError($"Settings could not be saved: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<DirectoryTreeItemViewModel>> LoadDirectoryChildrenAsync(string path)
    {
        try
        {
            var listing = await _fileSystem.ListAsync(path, ShowHidden);
            return listing.Entries
                .Where(entry => entry.IsDirectory)
                .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(entry => new DirectoryTreeItemViewModel(this, entry.Name, entry.FullPath))
                .ToArray();
        }
        catch (Exception ex)
        {
            ReportError($"Could not load folders under '{path}': {ex.Message}");
            return [];
        }
    }

    public void OpenFavorite(FavoriteItemViewModel favorite)
    {
        _ = ActivePane.SelectedTab.NavigateAsync(favorite.Path);
    }

    public void RemoveFavorite(FavoriteItemViewModel favorite)
    {
        Favorites.Remove(favorite);
        ReportStatus($"Removed favorite '{favorite.Name}'.");
    }

    public void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(ActiveSelectionSummary));
        OnPropertyChanged(nameof(CurrentLocation));
        UpdateCurrentFavorite();
    }

    /// <summary>
    /// Marks the favorite that matches the active folder, so switching folders
    /// moves the highlight instead of leaving every favorite looking idle.
    /// </summary>
    private void UpdateCurrentFavorite()
    {
        var current = ActivePane.SelectedTab.CurrentPath;
        foreach (var favorite in Favorites)
        {
            favorite.IsCurrent = IsSamePath(favorite.Path, current);
        }
    }

    private static bool IsSamePath(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                PathComparison);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left, right, PathComparison);
        }
    }

    public void ReportStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        IsStatusError = isError;
        HasStatus = true;
    }

    public void ReportError(string message) => ReportStatus(message, true);

    public async Task NewFolderForPaneAsync(FilePaneViewModel pane)
    {
        var name = await GetValidNameAsync("New Folder", "Folder name", "New Folder");
        if (name is null)
        {
            return;
        }

        var path = pane.SelectedTab.CurrentPath;
        await RunOperationAsync(
            $"Creating folder '{name}'",
            (_, _, token) => _operations.CreateDirectoryAsync(path, name, token),
            [path]);
    }

    public async Task NewFileForPaneAsync(FilePaneViewModel pane)
    {
        var name = await GetValidNameAsync("New File", "File name", "New Text File.txt");
        if (name is null)
        {
            return;
        }

        var path = pane.SelectedTab.CurrentPath;
        await RunOperationAsync(
            $"Creating file '{name}'",
            (_, _, token) => _operations.CreateFileAsync(path, name, token),
            [path]);
    }

    public async Task RenameForPaneAsync(FilePaneViewModel pane)
    {
        var selected = pane.SelectedTab.SelectedItems;
        if (selected.Count != 1)
        {
            ReportStatus("Select exactly one item to rename.");
            return;
        }

        var item = selected[0];
        var name = await GetValidNameAsync("Rename", $"New name for '{item.Name}'", item.Name);
        if (name is null || string.Equals(name, item.Name, StringComparison.Ordinal))
        {
            return;
        }

        await RunOperationAsync(
            $"Renaming '{item.Name}'",
            (_, _, token) => _operations.RenameAsync(item.FullPath, name, token),
            [pane.SelectedTab.CurrentPath]);
    }

    /// <summary>Comparison used by the Git row menus: a committed snapshot against the working file.</summary>
    private async Task CompareFilesAsync(string leftPath, string rightPath)
    {
        try
        {
            var result = await _comparisons.CompareAsync(leftPath, rightPath);
            await _dialogs.ShowComparisonAsync(result);
        }
        catch (Exception ex)
        {
            ReportError($"Files could not be compared: {ex.Message}");
        }
    }

    public async Task CompareForPaneAsync(FilePaneViewModel source)
    {
        var selected = source.SelectedTab.SelectedItems;
        if (selected.Any(item => item.IsDirectory) || selected.Count is 0 or > 2)
        {
            ReportStatus("Select two files in this pane, or one file in each of two visible panes.");
            return;
        }

        string leftPath;
        string rightPath;
        if (selected.Count == 2)
        {
            leftPath = selected[0].FullPath;
            rightPath = selected[1].FullPath;
        }
        else
        {
            var otherSelection = VisiblePanes
                .Where(pane => pane != source)
                .Select(pane => pane.SelectedTab.SelectedItems)
                .FirstOrDefault(items => items.Count == 1 && !items[0].IsDirectory);
            if (otherSelection is null)
            {
                ReportStatus("Select one file in another visible pane to complete the comparison.");
                return;
            }

            leftPath = selected[0].FullPath;
            rightPath = otherSelection[0].FullPath;
        }

        try
        {
            var result = await _comparisons.CompareAsync(leftPath, rightPath);
            await _dialogs.ShowComparisonAsync(result);
        }
        catch (Exception ex)
        {
            ReportError($"Files could not be compared: {ex.Message}");
        }
    }

    public async Task OpenContainingFolderForPaneAsync(FilePaneViewModel source)
    {
        var selected = source.SelectedTab.SelectedItems;
        if (selected.Count != 1 || selected[0].IsDirectory)
        {
            ReportStatus("Select exactly one file to open its containing folder.");
            return;
        }

        var item = selected[0];
        var parent = _fileSystem.GetParentPath(item.FullPath);
        if (string.IsNullOrWhiteSpace(parent))
        {
            ReportError($"No containing folder was found for '{item.FullPath}'.");
            return;
        }

        if (await source.OpenInNewTabAsync(parent, item.FullPath))
        {
            ReportStatus($"Opened '{parent}' in a new tab.");
        }
    }

    public async Task DeleteForPaneAsync(FilePaneViewModel pane, bool permanent)
    {
        var paths = pane.SelectedTab.SelectedPaths;
        if (paths.Count == 0)
        {
            ReportStatus("Select one or more items to delete.");
            return;
        }

        if (permanent || _confirmDelete)
        {
            var title = permanent ? "Permanently Delete" : "Move to Recycle Bin";
            var message = permanent
                ? $"Permanently delete {paths.Count} selected item(s)? This cannot be undone."
                : $"Move {paths.Count} selected item(s) to the Recycle Bin?";
            if (!await _dialogs.ConfirmAsync(title, message, permanent ? "Delete Permanently" : "Move to Recycle Bin"))
            {
                return;
            }
        }

        var refreshPaths = ParentPaths(paths).Append(pane.SelectedTab.CurrentPath).Distinct().ToArray();
        await RunOperationAsync(
            permanent ? $"Permanently deleting {paths.Count} item(s)" : $"Moving {paths.Count} item(s) to Recycle Bin",
            (_, progress, token) => _operations.DeleteAsync(paths, permanent, progress, token),
            refreshPaths);
    }

    public async Task CopyToOtherForPaneAsync(FilePaneViewModel source, bool move)
    {
        var paths = source.SelectedTab.SelectedPaths;
        if (paths.Count == 0)
        {
            ReportStatus("Select one or more items first.");
            return;
        }

        var targets = Panes
            .Where(pane => pane != source)
            .Select(pane => new PaneTarget(pane.Id, pane.Title, pane.SelectedTab.CurrentPath))
            .ToArray();
        var target = await _dialogs.SelectTargetAsync(targets);
        if (target is null)
        {
            return;
        }

        var refreshPaths = ParentPaths(paths).Append(target.CurrentPath).Distinct().ToArray();
        await RunOperationAsync(
            $"{(move ? "Moving" : "Copying")} {paths.Count} item(s) to {target.Title}",
            (resolver, progress, token) => move
                ? _operations.MoveAsync(paths, target.CurrentPath, resolver, progress, token)
                : _operations.CopyAsync(paths, target.CurrentPath, resolver, progress, token),
            refreshPaths);
    }

    public void SetClipboard(FilePaneViewModel pane, bool cut)
    {
        var paths = pane.SelectedTab.SelectedPaths;
        if (paths.Count == 0)
        {
            ReportStatus("Select one or more items to copy or cut.");
            return;
        }

        _clipboard = new ClipboardPayload(paths, cut);
        ReportStatus($"{paths.Count} item(s) {(cut ? "cut" : "copied")}. Select a destination and press Ctrl+V.");
    }

    public async Task PasteForPaneAsync(FilePaneViewModel destination)
    {
        if (_clipboard is null || _clipboard.Paths.Count == 0)
        {
            ReportStatus("The PolyPane clipboard is empty. Use Ctrl+C or Ctrl+X first.");
            return;
        }

        var payload = _clipboard;
        var targetPath = destination.SelectedTab.CurrentPath;
        if (payload.IsCut && payload.Paths.All(path =>
                string.Equals(_fileSystem.GetParentPath(path), targetPath, PathComparison)))
        {
            ReportStatus("The cut items are already in this folder.");
            return;
        }

        var refreshPaths = ParentPaths(payload.Paths).Append(targetPath).Distinct().ToArray();
        var result = await RunOperationAsync(
            $"{(payload.IsCut ? "Moving" : "Copying")} {payload.Paths.Count} item(s) to {destination.Title}",
            (resolver, progress, token) => payload.IsCut
                ? _operations.MoveAsync(payload.Paths, targetPath, resolver, progress, token)
                : _operations.CopyAsync(payload.Paths, targetPath, resolver, progress, token),
            refreshPaths);

        if (payload.IsCut && result is { Cancelled: false } && result.Errors.Count == 0)
        {
            _clipboard = null;
        }
    }

    public async Task ImportFilesAsync(FilePaneViewModel destination, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var targetPath = destination.SelectedTab.CurrentPath;
        await RunOperationAsync(
            $"Copying {paths.Count} dropped item(s) to {destination.Title}",
            (resolver, progress, token) => _operations.CopyAsync(paths, targetPath, resolver, progress, token),
            [targetPath]);
    }

    internal async Task AcceptPaneDropAsync(FilePaneViewModel destination, PaneDragPayload payload, bool copy)
    {
        if (payload.Paths.Count == 0)
        {
            return;
        }

        var targetPath = destination.SelectedTab.CurrentPath;
        if (!copy && payload.SourcePaneId == destination.Id && payload.Paths.All(path =>
                string.Equals(_fileSystem.GetParentPath(path), targetPath, PathComparison)))
        {
            ReportStatus("Move cancelled because the source and destination folders are the same.");
            return;
        }

        var refreshPaths = ParentPaths(payload.Paths).Append(targetPath).Distinct().ToArray();
        await RunOperationAsync(
            $"{(copy ? "Copying" : "Moving")} {payload.Paths.Count} dragged item(s) to {destination.Title}",
            (resolver, progress, token) => copy
                ? _operations.CopyAsync(payload.Paths, targetPath, resolver, progress, token)
                : _operations.MoveAsync(payload.Paths, targetPath, resolver, progress, token),
            refreshPaths);
    }

    [RelayCommand]
    private Task NewFolderAsync() => NewFolderForPaneAsync(ActivePane);

    [RelayCommand]
    private Task NewFileAsync() => NewFileForPaneAsync(ActivePane);

    [RelayCommand]
    private Task RenameAsync() => RenameForPaneAsync(ActivePane);

    [RelayCommand]
    private Task DeleteAsync() => DeleteSelectionAsync(permanent: false);

    [RelayCommand]
    private Task PermanentDeleteAsync() => DeleteSelectionAsync(permanent: true);

    /// <summary>
    /// The toolbar and the Delete key act on what the window shows. A workspace that
    /// presents another view redirects the request, so the selection of a pane the
    /// user cannot see is never deleted by accident.
    /// </summary>
    protected virtual Task DeleteSelectionAsync(bool permanent) => DeleteForPaneAsync(ActivePane, permanent);

    [RelayCommand]
    private Task CopyToOtherAsync() => CopyToOtherForPaneAsync(ActivePane, false);

    [RelayCommand]
    private Task MoveToOtherAsync() => CopyToOtherForPaneAsync(ActivePane, true);

    [RelayCommand]
    private void CopySelection() => SetClipboard(ActivePane, false);

    [RelayCommand]
    private void CutSelection() => SetClipboard(ActivePane, true);

    [RelayCommand]
    private Task PasteAsync() => PasteForPaneAsync(ActivePane);

    [RelayCommand]
    private async Task RefreshAsync() => await ActivePane.SelectedTab.RefreshAsync();

    [RelayCommand]
    private async Task BackAsync() => await ActivePane.SelectedTab.GoBackAsync();

    [RelayCommand]
    private async Task ForwardAsync() => await ActivePane.SelectedTab.GoForwardAsync();

    [RelayCommand]
    private async Task UpAsync() => await ActivePane.SelectedTab.GoUpAsync();

    [RelayCommand]
    private async Task NewTabAsync() => await ActivePane.NewTabCommand.ExecuteAsync(null);

    [RelayCommand]
    private void CloseTab() => ActivePane.CloseSelectedTabCommand.Execute(null);

    [RelayCommand]
    private void SetLayout(string? value)
    {
        if (int.TryParse(value, out var layout))
        {
            Layout = layout;
        }
    }

    [RelayCommand]
    private void ToggleTheme() => ThemeMode = _themeMode switch
    {
        "Light" => "Dark",
        "Dark" => "System",
        _ => "Light"
    };

    private void ApplyThemeMode()
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = _themeMode switch
            {
                "Dark" => ThemeVariant.Dark,
                "Light" => ThemeVariant.Light,
                _ => ThemeVariant.Default
            };
        }
    }

    private static string NormalizeThemeMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => "Light",
        "dark" => "Dark",
        _ => "System"
    };

    [RelayCommand]
    private void AddFavorite()
    {
        var path = ActivePane.SelectedTab.CurrentPath;
        if (Favorites.Any(item => string.Equals(item.Path, path, PathComparison)))
        {
            ReportStatus("This folder is already in Favorites.");
            return;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = path;
        }

        Favorites.Add(new FavoriteItemViewModel(this, new FavoriteItem(name, path)));
        UpdateCurrentFavorite();
        ReportStatus($"Added '{name}' to Favorites.");
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        await RunOperationAsync(
            $"Undo: {_operations.UndoDescription ?? "last operation"}",
            (_, progress, token) => _operations.UndoAsync(progress, token),
            refreshAll: true);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    [RelayCommand]
    private async Task RedoAsync()
    {
        await RunOperationAsync(
            $"Redo: {_operations.RedoDescription ?? "last operation"}",
            (_, progress, token) => _operations.RedoAsync(progress, token),
            refreshAll: true);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    [RelayCommand]
    private void DismissStatus() => HasStatus = false;

    private async Task<string?> GetValidNameAsync(string title, string prompt, string initialValue)
    {
        var name = await _dialogs.ShowInputAsync(title, prompt, initialValue);
        if (name is null)
        {
            return null;
        }

        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
        {
            ReportError("Enter a valid file or folder name without path separators.");
            return null;
        }

        return name;
    }

    private async Task<OperationResult?> RunOperationAsync(
        string description,
        Func<IConflictResolver, IProgress<OperationProgress>, CancellationToken, Task<OperationResult>> operation,
        IReadOnlyList<string>? refreshPaths = null,
        bool refreshAll = false)
    {
        if (TaskCenter.IsRunning)
        {
            ReportStatus("Another file operation is still running. Wait for it to finish or cancel it first.");
            return null;
        }

        TaskCenter.Begin(description);
        var resolver = new DialogConflictResolver(_dialogs);
        try
        {
            var result = await Task.Run(
                async () => await operation(resolver, TaskCenter.Progress!, TaskCenter.Token).ConfigureAwait(false),
                TaskCenter.Token);
            TaskCenter.Complete(result);
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));

            var summary = result.Message ?? (result.Cancelled
                ? "Operation cancelled."
                : $"{result.Succeeded} succeeded, {result.Skipped} skipped, {result.Errors.Count} error(s).");
            ReportStatus(result.Errors.Count > 0
                ? $"{summary} First error: {result.Errors[0].Message}"
                : summary, result.Errors.Count > 0);

            if (refreshAll)
            {
                await RefreshAllTabsAsync();
            }
            else if (refreshPaths is not null)
            {
                await RefreshForPathsAsync(refreshPaths);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            TaskCenter.Fail("Operation cancelled.");
            ReportStatus("Operation cancelled.");
            return null;
        }
        catch (Exception ex)
        {
            TaskCenter.Fail(ex.Message);
            ReportError($"{description} failed: {ex.Message}");
            return null;
        }
    }

    private async Task RefreshForPathsAsync(IReadOnlyList<string> paths)
    {
        var affected = new HashSet<string>(paths.Where(path => !string.IsNullOrWhiteSpace(path)), PathComparer);
        var tabs = Panes.SelectMany(pane => pane.Tabs)
            .Where(tab => affected.Contains(tab.CurrentPath))
            .ToArray();
        await Task.WhenAll(tabs.Select(tab => tab.RefreshAsync()));
    }

    private async Task RefreshAllTabsAsync()
    {
        await Task.WhenAll(Panes.SelectMany(pane => pane.Tabs).Select(tab => tab.RefreshAsync()));
    }

    private IReadOnlyList<string> ParentPaths(IEnumerable<string> paths)
    {
        var parents = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                var parent = _fileSystem.GetParentPath(path);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    parents.Add(parent);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                ReportError($"Could not determine the parent folder for '{path}': {ex.Message}");
            }
        }

        return parents;
    }

    private void UpdateVisiblePanes()
    {
        VisiblePanes.Clear();
        foreach (var pane in Panes.Take(Layout))
        {
            VisiblePanes.Add(pane);
        }

        if (!VisiblePanes.Contains(ActivePane))
        {
            ActivePane = VisiblePanes[0];
        }
    }

    private void BuildDirectoryTree()
    {
        DirectoryRoots.Clear();
        DirectoryRoots.Add(new DirectoryTreeItemViewModel(this, "Home", HomePath));
        try
        {
            foreach (var drive in Directory.GetLogicalDrives().OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!string.Equals(_fileSystem.GetFullPath(drive), _fileSystem.GetFullPath(HomePath), PathComparison))
                {
                    DirectoryRoots.Add(new DirectoryTreeItemViewModel(this, drive, drive));
                }
            }
        }
        catch (Exception ex)
        {
            ReportError($"Drives could not be enumerated: {ex.Message}");
        }
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}

internal sealed class DialogConflictResolver : IConflictResolver
{
    private readonly IWorkspaceDialogService _dialogs;
    private ConflictDecision? _applyToAll;

    public DialogConflictResolver(IWorkspaceDialogService dialogs)
    {
        _dialogs = dialogs;
    }

    public async ValueTask<ConflictDecision> ResolveAsync(FileConflict conflict, CancellationToken cancellationToken = default)
    {
        if (_applyToAll is not null)
        {
            return _applyToAll;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new ConflictDecision(ConflictAction.Cancel);
        }

        var dialogTask = await Dispatcher.UIThread.InvokeAsync<Task<ConflictDecision>>(() => _dialogs.ShowConflictAsync(conflict));
        var decision = await dialogTask;
        if (decision.ApplyToAll)
        {
            _applyToAll = decision;
        }

        return decision;
    }
}
