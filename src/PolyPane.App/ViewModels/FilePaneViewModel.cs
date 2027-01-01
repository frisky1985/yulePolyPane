using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.App.Models;
using PolyPane.Core.Models;
using PolyPane.Core.Services;

namespace PolyPane.App.ViewModels;

public sealed partial class FilePaneViewModel : ObservableObject
{
    private readonly IFileSystemService _fileSystem;
    private readonly string _homePath;
    private TabViewModel _selectedTab;
    private TabViewModel? _observedTab;
    private bool _isActive;

    public FilePaneViewModel(WorkspaceViewModel workspace, IFileSystemService fileSystem, int id, string homePath)
    {
        Workspace = workspace;
        _fileSystem = fileSystem;
        _homePath = homePath;
        Id = id;
        Title = $"Pane {id}";
        _selectedTab = CreateTab(homePath);
        Tabs.Add(_selectedTab);
        ObserveTab(_selectedTab);

        // The window's session refreshes on its own schedule (scan, commit, refresh button); the pane
        // only mirrors the result, so the footer cannot keep a stale branch name.
        Workspace.Git.StatusChanged += OnGitStatusChanged;
    }

    public WorkspaceViewModel Workspace { get; }
    public int Id { get; }
    public string Title { get; }
    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public bool CanCloseSelectedTab => Tabs.Count > 1;

    public TabViewModel SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value is null)
            {
                return;
            }

            if (SetProperty(ref _selectedTab, value))
            {
                ObserveTab(value);
                Activate();
                NotifyNavigationStateChanged();
                Workspace.NotifySelectionChanged();
                _ = RefreshGitStatusAsync();
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }

    internal void RestoreTabs(PaneSettings? settings)
    {
        foreach (var tab in Tabs)
        {
            tab.Dispose();
        }

        Tabs.Clear();
        var sortBy = settings?.SortBy is "Name" or "Size" or "Modified" or "Type" ? settings.SortBy : "Name";
        var descending = settings?.SortDescending ?? false;
        var restoredTabs = settings?.Tabs.Where(tab => !string.IsNullOrWhiteSpace(tab.Path)).ToArray() ?? [];
        if (restoredTabs.Length == 0)
        {
            restoredTabs = [new TabSettings { Path = _homePath }];
        }

        foreach (var tabSettings in restoredTabs)
        {
            Tabs.Add(CreateTab(tabSettings.Path, sortBy, descending));
        }

        var selectedIndex = Math.Clamp(settings?.SelectedTabIndex ?? 0, 0, Tabs.Count - 1);
        _selectedTab = Tabs[selectedIndex];
        ObserveTab(_selectedTab);
        OnPropertyChanged(nameof(SelectedTab));
        OnPropertyChanged(nameof(CanCloseSelectedTab));
    }

    internal async Task InitializeAsync()
    {
        foreach (var tab in Tabs)
        {
            if (!await tab.RefreshAsync() && !string.Equals(tab.CurrentPath, _homePath, StringComparison.Ordinal))
            {
                await tab.NavigateAsync(_homePath, false);
            }
        }
    }

    public PaneSettings ToSettings() => new()
    {
        Tabs = Tabs.Select(tab => tab.ToSettings()).ToList(),
        SelectedTabIndex = Math.Max(0, Tabs.IndexOf(SelectedTab)),
        SortBy = SelectedTab.SortBy,
        SortDescending = SelectedTab.SortDescending
    };

    internal PaneDragPayload CreateDragPayload() => new(Id, SelectedTab.SelectedPaths);

    public void NotifyNavigationStateChanged()
    {
        BackCommand.NotifyCanExecuteChanged();
        ForwardCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Activate() => Workspace.ActivePane = this;

    [RelayCommand]
    private async Task NewTabAsync()
    {
        var tab = CreateTab(SelectedTab.CurrentPath);
        Tabs.Add(tab);
        SelectedTab = tab;
        OnPropertyChanged(nameof(CanCloseSelectedTab));
        CloseSelectedTabCommand.NotifyCanExecuteChanged();
        await tab.NavigateAsync(tab.CurrentPath, false);
    }

    internal async Task<bool> OpenInNewTabAsync(string path, string selectPath)
    {
        var tab = CreateTab(path);
        Tabs.Add(tab);
        SelectedTab = tab;
        OnPropertyChanged(nameof(CanCloseSelectedTab));
        CloseSelectedTabCommand.NotifyCanExecuteChanged();
        if (!await tab.NavigateAsync(path, false))
        {
            return false;
        }

        var item = tab.Items.FirstOrDefault(candidate => string.Equals(
            candidate.FullPath,
            selectPath,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (item is not null)
        {
            tab.SetSelection([item], notifyView: true);
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(CanCloseTab))]
    private void CloseSelectedTab() => CloseTab(SelectedTab);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private async Task BackAsync()
    {
        if (SelectedTab is not null)
        {
            await SelectedTab.GoBackAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private async Task ForwardAsync()
    {
        if (SelectedTab is not null)
        {
            await SelectedTab.GoForwardAsync();
        }
    }

    [RelayCommand]
    private async Task UpAsync() => await SelectedTab.GoUpAsync();

    [RelayCommand]
    private async Task RefreshAsync() => await SelectedTab.RefreshAsync();

    [RelayCommand]
    private async Task NavigateFromAddressAsync() => await SelectedTab.NavigateFromAddressAsync();

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedTab.SelectedItems.Count == 1)
        {
            await SelectedTab.OpenAsync(SelectedTab.SelectedItems[0]);
        }
    }

    [RelayCommand]
    private Task CompareFilesAsync() => Workspace.CompareForPaneAsync(this);

    [RelayCommand]
    private Task OpenContainingFolderAsync() => Workspace.OpenContainingFolderForPaneAsync(this);

    [RelayCommand]
    private Task NewFolderAsync() => Workspace.NewFolderForPaneAsync(this);

    [RelayCommand]
    private Task NewFileAsync() => Workspace.NewFileForPaneAsync(this);

    [RelayCommand]
    private Task RenameAsync() => Workspace.RenameForPaneAsync(this);

    [RelayCommand]
    private Task CopyToOtherAsync() => Workspace.CopyToOtherForPaneAsync(this, false);

    [RelayCommand]
    private Task MoveToOtherAsync() => Workspace.CopyToOtherForPaneAsync(this, true);

    [RelayCommand]
    private Task DeleteAsync() => Workspace.DeleteForPaneAsync(this, false);

    [RelayCommand]
    private Task PermanentDeleteAsync() => Workspace.DeleteForPaneAsync(this, true);

    [RelayCommand]
    private void CopySelection() => Workspace.SetClipboard(this, false);

    [RelayCommand]
    private void CutSelection() => Workspace.SetClipboard(this, true);

    [RelayCommand]
    private Task PasteAsync() => Workspace.PasteForPaneAsync(this);

    [RelayCommand]
    private Task SortAsync(string? column)
    {
        SelectedTab.SetSort(column);
        return Task.CompletedTask;
    }

    /// <summary>The window owns one session; the pane only decides which paths a command applies to.</summary>
    public GitSession Git => Workspace.Git;

    /// <summary>
    /// False for a pane browsing outside the project's repository: showing "main · 2 changed" next to
    /// /root would claim that folder is dirty.
    /// </summary>
    public bool IsInsideRepository =>
        Git.HasRepository &&
        PolyPane.Core.Traceability.GitClient.RelativePath(
            Git.RepositoryRoot,
            SelectedTab.CurrentPath) is not null;

    public string GitStatusText => IsInsideRepository ? Git.StatusText : string.Empty;

    public bool HasGitRepository => IsInsideRepository;

    /// <summary>
    /// Says "No Git repository" instead of staying empty, so a missing Git entry is explained rather
    /// than looking like a button that failed to load.
    /// </summary>
    public string GitFooterText => IsInsideRepository ? Git.StatusText : "No Git repository";

    public bool HasGitFooter => true;

    /// <summary>Git menu entries act on the selection, the same way Rename and Delete already do.</summary>
    private IReadOnlyList<string> GitTargets => SelectedTab.SelectedItems
        .Where(item => !item.IsDirectory)
        .Select(item => item.FullPath)
        .ToArray();

    public async Task RefreshGitStatusAsync()
    {
        await Git.RefreshAsync(SelectedTab.CurrentPath);
        OnPropertyChanged(nameof(GitStatusText));
        OnPropertyChanged(nameof(GitFooterText));
        OnPropertyChanged(nameof(HasGitRepository));
        OnPropertyChanged(nameof(IsInsideRepository));
    }

    [RelayCommand]
    private async Task RefreshGitAsync() => await RefreshGitStatusAsync();

    [RelayCommand]
    private async Task CommitSelectionToGitAsync()
    {
        await Git.CommitAsync(GitTargets);
        await RefreshGitStatusAsync();
    }

    [RelayCommand]
    private async Task DiscardSelectionChangesAsync()
    {
        await Git.DiscardAsync(GitTargets.Where(Git.IsChanged).ToArray());
        await RefreshGitStatusAsync();
    }

    [RelayCommand]
    private async Task RemoveSelectionFromGitAsync()
    {
        // One path at a time keeps the confirmation honest about which file is being untracked.
        foreach (var path in GitTargets)
        {
            await Git.RemoveFromIndexAsync(path);
        }

        await RefreshGitStatusAsync();
    }

    [RelayCommand]
    private async Task CompareSelectionWithHeadAsync()
    {
        if (GitTargets.Count == 1)
        {
            await Git.CompareWithHeadAsync(GitTargets[0]);
            return;
        }

        Workspace.ReportStatus("Select exactly one file to compare with its committed version.");
    }

    [RelayCommand]
    private async Task ShowSelectionGitHistoryAsync()
    {
        if (GitTargets.Count == 1)
        {
            await Git.ShowHistoryAsync(GitTargets[0]);
            return;
        }

        Workspace.ReportStatus("Select exactly one file to see its Git history.");
    }

    public Task ImportFilesAsync(IReadOnlyList<string> paths) => Workspace.ImportFilesAsync(this, paths);

    internal Task AcceptPaneDropAsync(PaneDragPayload payload, bool copy) =>
        Workspace.AcceptPaneDropAsync(this, payload, copy);

    private bool CanCloseTab() => Tabs.Count > 1;
    private bool CanGoBack() => SelectedTab?.CanGoBack == true;
    private bool CanGoForward() => SelectedTab?.CanGoForward == true;

    private void CloseTab(TabViewModel tab)
    {
        if (Tabs.Count <= 1)
        {
            return;
        }

        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        Tabs.RemoveAt(index);
        tab.Dispose();
        if (SelectedTab == tab)
        {
            SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        }

        OnPropertyChanged(nameof(CanCloseSelectedTab));
        CloseSelectedTabCommand.NotifyCanExecuteChanged();
    }

    private TabViewModel CreateTab(string path, string? sortBy = null, bool? descending = null) =>
        new(this, _fileSystem, path, sortBy ?? SelectedTab?.SortBy ?? "Name", descending ?? SelectedTab?.SortDescending ?? false, CloseTab);

    /// <summary>
    /// Follows the tab's folder so the Git line in the footer describes where the pane is, without a
    /// timer and without running git on every keystroke.
    /// </summary>
    private void ObserveTab(TabViewModel tab)
    {
        if (_observedTab is not null)
        {
            _observedTab.PropertyChanged -= OnObservedTabPropertyChanged;
        }

        _observedTab = tab;
        tab.PropertyChanged += OnObservedTabPropertyChanged;
    }

    private void OnObservedTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.CurrentPath))
        {
            _ = RefreshGitStatusAsync();
        }
    }

    private void OnGitStatusChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(GitStatusText));
        OnPropertyChanged(nameof(GitFooterText));
        OnPropertyChanged(nameof(HasGitRepository));
        OnPropertyChanged(nameof(IsInsideRepository));
    }
}
