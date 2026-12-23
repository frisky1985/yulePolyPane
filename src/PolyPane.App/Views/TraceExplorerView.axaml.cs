using System.ComponentModel;
using Avalonia.Controls;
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
