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
        MatrixBodyScroll.SizeChanged += (_, _) => SyncMatrixViewport();
    }

    private VModelViewModel? ViewModel => DataContext as VModelViewModel;

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateViewport(e.NewSize.Width);

    private void OnVViewportSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateViewport(e.NewSize.Width);

    private void UpdateViewport(double width)
    {
        if (width > 0)
        {
            ViewModel?.SetViewport(width);
        }
    }

    private void OnVModelWheel(object? sender, PointerWheelEventArgs e)
    {
        if (ViewModel is not { } viewModel ||
            !e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
            e.Delta.Y == 0)
        {
            return;
        }

        viewModel.SetVModelZoom(viewModel.VModelZoom + (e.Delta.Y > 0 ? 0.1 : -0.1));
        e.Handled = true;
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

    private void OnGraphViewportSizeChanged(object? sender, SizeChangedEventArgs e) =>
        ViewModel?.SetGraphViewport(e.NewSize.Width);

    private void OnGraphNodePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: TraceKnowledgeNodeViewModel node })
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

    /// <summary>
    /// Keeps the frozen item column and the process header aligned with the body,
    /// so horizontal scrolling only moves the process cells.
    /// </summary>
    private void OnMatrixBodyScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer body)
        {
            return;
        }

        MatrixHeaderScroll.Offset = new Vector(body.Offset.X, 0);
        MatrixItemScroll.Offset = new Vector(0, body.Offset.Y);
        SyncMatrixViewport();
    }

    /// <summary>Hands the visible band to the matrix so it only realises those rows.</summary>
    private void SyncMatrixViewport() =>
        ViewModel?.TraceMatrix.SetViewport(MatrixBodyScroll.Offset.Y, MatrixBodyScroll.Viewport.Height);

    private void OnMatrixItemWheel(object? sender, PointerWheelEventArgs e)
    {
        var body = MatrixBodyScroll;
        body.Offset = new Vector(body.Offset.X, Math.Max(0, body.Offset.Y - (e.Delta.Y * 40)));
        e.Handled = true;
    }

    private bool _panning;
    private Point _panOrigin;
}
