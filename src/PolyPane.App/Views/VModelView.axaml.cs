using Avalonia.Controls;
using Avalonia.Input;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public partial class VModelView : UserControl
{
    public VModelView()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateViewport(Bounds.Width);
    }

    private VModelViewModel? ViewModel => DataContext as VModelViewModel;

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateViewport(e.NewSize.Width);

    private void UpdateViewport(double width)
    {
        if (width > 0)
        {
            ViewModel?.SetViewport(width);
        }
    }

    private void OnStationPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: VModelStationViewModel station })
        {
            station.SelectCommand.Execute(null);
        }
    }

    private void OnStationPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: VModelStationViewModel station })
        {
            ViewModel?.HoverStation(station.Process);
        }
    }

    private void OnStationPointerExited(object? sender, PointerEventArgs e) =>
        ViewModel?.HoverStation(null);

    private void OnLinkNodePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: VModelLinkNodeViewModel node })
        {
            node.SelectCommand.Execute(null);
        }
    }

    private void OnLinkNodePointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: VModelLinkNodeViewModel node })
        {
            ViewModel?.HoverLinkNode(node.Id);
        }
    }

    private void OnLinkNodePointerExited(object? sender, PointerEventArgs e) =>
        ViewModel?.HoverLinkNode(null);
}
