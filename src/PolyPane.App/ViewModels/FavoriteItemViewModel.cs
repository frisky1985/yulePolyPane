using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Models;

namespace PolyPane.App.ViewModels;

public sealed partial class FavoriteItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isCurrent;

    public FavoriteItemViewModel(WorkspaceViewModel workspace, FavoriteItem favorite)
    {
        Favorite = favorite;
        OpenCommand = new RelayCommand(() => workspace.OpenFavorite(this));
        RemoveCommand = new RelayCommand(() => workspace.RemoveFavorite(this));
    }

    public FavoriteItem Favorite { get; }
    public string Name => Favorite.Name;
    public string Path => Favorite.Path;
    public IRelayCommand OpenCommand { get; }
    public IRelayCommand RemoveCommand { get; }
}
