using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class TraceExplorerView : UserControl
{
    private TraceExplorerViewModel? _viewModel;

    public TraceExplorerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => ApplySplitRatio();
        this.FindControl<GridSplitter>("TraceColumnSplitter")!.DragCompleted += OnSplitDragCompleted;
    }

    /// <summary>Puts the persisted column share back on the two star columns.</summary>
    private void ApplySplitRatio()
    {
        if (this.FindControl<Grid>("TraceSplitGrid") is not { } grid || grid.ColumnDefinitions.Count < 3)
        {
            return;
        }

        var ratio = _viewModel?.SplitRatio ?? 0.38;
        grid.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
        grid.ColumnDefinitions[2].Width = new GridLength(1 - ratio, GridUnitType.Star);
    }

    /// <summary>Writes the dragged column share back so the next start keeps it.</summary>
    private void OnSplitDragCompleted(object? sender, VectorEventArgs e)
    {
        if (this.FindControl<Grid>("TraceSplitGrid") is not { } grid || _viewModel is null)
        {
            return;
        }

        var columns = grid.ColumnDefinitions;
        var space = columns[0].ActualWidth + columns[2].ActualWidth;
        if (space <= 0)
        {
            return;
        }

        _viewModel.SplitRatio = columns[0].ActualWidth / space;
    }

    public void FocusCommandPalette() => Dispatcher.UIThread.Post(
        () => this.FindControl<TextBox>("CommandPaletteInput")?.Focus(),
        DispatcherPriority.Input);

    /// <summary>Keeps the keyboard-selected palette entry inside the visible list.</summary>
    private void ScrollCommandPaletteSelection()
    {
        if (_viewModel?.SelectedCommandPaletteItem is not { } item)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (this.FindControl<ItemsControl>("CommandPaletteList")?.ContainerFromItem(item) is Control container)
            {
                container.BringIntoView();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Enter/Up/Down/Esc work while the command palette is open.</summary>
    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsCommandPaletteOpen)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                _viewModel.CloseCommandPalette();
                e.Handled = true;
                break;
            case Key.Enter:
                _viewModel.ExecuteCommandPaletteItemCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down:
                _viewModel.MoveCommandPaletteSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                _viewModel.MoveCommandPaletteSelection(-1);
                e.Handled = true;
                break;
        }
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as TraceExplorerViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            RenderMarkdown();
            ApplySplitRatio();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TraceExplorerViewModel.DocumentMarkdown):
            case nameof(TraceExplorerViewModel.IsRenderedDocument):
            case nameof(TraceExplorerViewModel.IsRichDocument):
                RenderMarkdown();
                break;
            case nameof(TraceExplorerViewModel.DocumentFocusLine):
                // The rendered tree is reused for another node in the same file,
                // so the focus band has to be redrawn even without a new markdown.
                RenderMarkdown();
                break;
            case nameof(TraceExplorerViewModel.SelectedCommandPaletteItem):
                ScrollCommandPaletteSelection();
                break;
            case nameof(TraceExplorerViewModel.IsAuthoring):
                ScrollAuthoringIntoView();
                break;
        }
    }

    /// <summary>
    /// The authoring form is the first card in the right column; scrolling it into view is what
    /// makes the toolbar + Item / + Doc buttons visibly respond.
    /// </summary>
    private void ScrollAuthoringIntoView() => Dispatcher.UIThread.Post(
        () => this.FindControl<Border>("AuthoringPanel")?.BringIntoView(),
        DispatcherPriority.Loaded);

    /// <summary>Double-clicking a module title opens its inline rename box.</summary>
    private void OnModuleTitleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control { DataContext: DocumentModuleRowViewModel row })
        {
            _viewModel?.BeginModuleTitleEdit(row);
            e.Handled = true;
        }
    }

    private void RenderMarkdown()
    {
        if (_viewModel is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel.IsRichDocument)
            {
                this.FindControl<RichDocumentView>("RichDocument")?.Render(
                    _viewModel.DocumentMarkdown,
                    _viewModel.DocumentFocusLine,
                    _viewModel.DocumentDirectory,
                    _viewModel.SaveBlockAsync,
                    _viewModel.ImportBlockImageAsync,
                    _viewModel.ReportRichMessage);
                return;
            }

            this.FindControl<MarkdownDocumentView>("MarkdownDocument")?.Render(
                _viewModel.DocumentMarkdown,
                _viewModel.DocumentFocusLine,
                _viewModel.SelectReferenceTarget,
                _viewModel.ShowDocumentSource,
                _viewModel.SaveBlockAsync,
                _viewModel.DocumentDirectory,
                _viewModel.ImportBlockImageAsync);
            ScrollToFocus();
        }, DispatcherPriority.Loaded);
    }

    private void ScrollToFocus()
    {
        if (_viewModel is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel.IsRenderedDocument)
            {
                this.FindControl<MarkdownDocumentView>("MarkdownDocument")?.FocusTarget?.BringIntoView();
                return;
            }

            var index = _viewModel.DocumentFocusLine - 1;
            if (index < 0 || index >= _viewModel.DocumentLines.Count)
            {
                return;
            }

            this.FindControl<ListBox>("DocumentLineList")?.ScrollIntoView(_viewModel.DocumentLines[index]);
        }, DispatcherPriority.Loaded);
    }
}
