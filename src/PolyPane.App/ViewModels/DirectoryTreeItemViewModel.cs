using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PolyPane.App.ViewModels;

public sealed class DirectoryTreeItemViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private bool _loaded;
    private bool _loading;
    private bool _isExpanded;

    public DirectoryTreeItemViewModel(WorkspaceViewModel workspace, string name, string fullPath, bool isPlaceholder = false)
    {
        _workspace = workspace;
        Name = name;
        FullPath = fullPath;
        IsPlaceholder = isPlaceholder;
        if (!isPlaceholder)
        {
            Children.Add(new DirectoryTreeItemViewModel(workspace, "Loading...", string.Empty, true));
        }
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsPlaceholder { get; }
    public ObservableCollection<DirectoryTreeItemViewModel> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value) && value && !_loaded && !IsPlaceholder)
            {
                _ = LoadChildrenAsync();
            }
        }
    }

    private async Task LoadChildrenAsync()
    {
        if (_loading || _loaded)
        {
            return;
        }

        _loading = true;
        try
        {
            var children = await _workspace.LoadDirectoryChildrenAsync(FullPath);
            Children.Clear();
            foreach (var child in children)
            {
                Children.Add(child);
            }

            _loaded = true;
        }
        finally
        {
            _loading = false;
        }
    }
}
