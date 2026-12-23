using Avalonia;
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

    private void OnLinkWheel(object? sender, PointerWheelEventArgs e)
    {
        ViewModel?.ZoomLink(e.Delta.Y >= 0 ? 1.12 : 1 / 1.12);
        e.Handled = true;
    }

    private void OnLinkPanStart(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control || !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _panOrigin = e.GetPosition(control);
        _panning = true;
        e.Pointer.Capture(control);
    }

    private void OnLinkPanMove(object? sender, PointerEventArgs e)
    {
        if (!_panning || sender is not Control control)
        {
            return;
        }

        var position = e.GetPosition(control);
        ViewModel?.PanLink(position.X - _panOrigin.X, position.Y - _panOrigin.Y);
        _panOrigin = position;
    }

    private void OnLinkPanEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (!_panning)
        {
            return;
        }

        _panning = false;
        e.Pointer.Capture(null);
    }

    private bool _panning;
    private Point _panOrigin;
}
