using System.ComponentModel;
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
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TraceExplorerViewModel.DocumentMarkdown):
            case nameof(TraceExplorerViewModel.IsRenderedDocument):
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
            this.FindControl<MarkdownDocumentView>("MarkdownDocument")?.Render(
                _viewModel.DocumentMarkdown,
                _viewModel.DocumentFocusLine,
                _viewModel.SelectReferenceTarget,
                _viewModel.ShowDocumentSource);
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
