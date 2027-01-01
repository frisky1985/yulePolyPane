using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class MainWindow : Window
{
    private const double SplitterThickness = 4;
    private const double MinPaneWidth = 200;
    private const double MinPaneHeight = 140;

    /// <summary>The clipboard belongs to the window, so the view model gets it as a callback.</summary>
    private async Task CopyTextAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText(text));
            await clipboard.SetDataAsync(data);
        }
    }

    private readonly MainWindowViewModel _viewModel;
    private bool _allowClose;
    private bool _saving;
    private bool _paneLayoutReady;
    private int _appliedLayout;
    private string? _startupPath;

    public MainWindow() : this(App.CreateDefaultViewModel(out var dialogs), null)
    {
        dialogs.Owner = this;
    }

    public MainWindow(string? startupPath) : this(App.CreateDefaultViewModel(out var dialogs), startupPath)
    {
        dialogs.Owner = this;
    }

    public MainWindow(MainWindowViewModel viewModel, string? startupPath = null)
    {
        InitializeComponent();
        // The version belongs in the title: an acceptance run has to be able to say which build it is.
        Title = $"PolyPane {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "dev"}";
        _viewModel = viewModel;
        _startupPath = startupPath;
        DataContext = viewModel;
        viewModel.TraceExplorer.CopyText = CopyTextAsync;
        _appliedLayout = viewModel.Layout;
        ConfigurePaneLayout();
        _viewModel.FocusAddressRequested += OnFocusAddressRequested;
        _viewModel.FocusFilterRequested += OnFocusFilterRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble, true);
        AddHandler(KeyDownEvent, OnCommandPaletteKeyDown, RoutingStrategies.Tunnel);
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        await _viewModel.InitializeAsync();
        if (!string.IsNullOrWhiteSpace(_startupPath))
        {
            var startupPath = _startupPath;
            _startupPath = null;
            await _viewModel.OpenStartupPathAsync(startupPath);
        }

        ConfigurePaneLayout();
        _paneLayoutReady = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceViewModel.Layout))
        {
            return;
        }

        if (_paneLayoutReady)
        {
            CapturePaneRatios();
        }

        ConfigurePaneLayout();
    }

    /// <summary>
    /// Applies the current layout to the pane grid: which panes and splitters are
    /// visible, and how the restored ratios translate into grid lengths.
    /// </summary>
    private void ConfigurePaneLayout()
    {
        var layout = _viewModel.Layout;

        PaneView1.IsVisible = layout >= 2;
        PaneView2.IsVisible = layout == 4;
        PaneView3.IsVisible = layout == 4;
        PaneColumnSplitter.IsVisible = layout >= 2;
        PaneRowSplitter.IsVisible = layout == 4;

        var columns = PaneGrid.ColumnDefinitions;
        if (layout == 1)
        {
            columns[0].MinWidth = 0;
            columns[2].MinWidth = 0;
            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[1].Width = new GridLength(0);
            columns[2].Width = new GridLength(0);
        }
        else
        {
            var ratio = layout == 2 ? _viewModel.TwoPaneColumnRatio : _viewModel.FourPaneColumnRatio;
            columns[0].MinWidth = MinPaneWidth;
            columns[2].MinWidth = MinPaneWidth;
            columns[1].Width = new GridLength(SplitterThickness);
            columns[0].Width = new GridLength(ratio, GridUnitType.Star);
            columns[2].Width = new GridLength(1 - ratio, GridUnitType.Star);
        }

        var rows = PaneGrid.RowDefinitions;
        if (layout == 4)
        {
            var ratio = _viewModel.FourPaneRowRatio;
            rows[0].MinHeight = MinPaneHeight;
            rows[2].MinHeight = MinPaneHeight;
            rows[1].Height = new GridLength(SplitterThickness);
            rows[0].Height = new GridLength(ratio, GridUnitType.Star);
            rows[2].Height = new GridLength(1 - ratio, GridUnitType.Star);
        }
        else
        {
            rows[0].MinHeight = 0;
            rows[2].MinHeight = 0;
            rows[0].Height = new GridLength(1, GridUnitType.Star);
            rows[1].Height = new GridLength(0);
            rows[2].Height = new GridLength(0);
        }

        _appliedLayout = layout;
    }

    /// <summary>
    /// Reads the on-screen pane sizes back into the view model so the ratio of the
    /// layout that is currently visible survives layout switches and restarts.
    /// </summary>
    private void CapturePaneRatios()
    {
        var columns = PaneGrid.ColumnDefinitions;
        var columnSpace = columns[0].ActualWidth + columns[2].ActualWidth;
        if (_appliedLayout >= 2 && columnSpace > 0)
        {
            var ratio = columns[0].ActualWidth / columnSpace;
            if (_appliedLayout == 2)
            {
                _viewModel.TwoPaneColumnRatio = ratio;
            }
            else
            {
                _viewModel.FourPaneColumnRatio = ratio;
            }
        }

        var rows = PaneGrid.RowDefinitions;
        var rowSpace = rows[0].ActualHeight + rows[2].ActualHeight;
        if (_appliedLayout == 4 && rowSpace > 0)
        {
            _viewModel.FourPaneRowRatio = rows[0].ActualHeight / rowSpace;
        }
    }

    private void OnCommandPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_viewModel.IsProcessView || e.Key != Key.K || e.KeyModifiers != KeyModifiers.Control)
        {
            return;
        }

        if (_viewModel.TraceExplorer.IsCommandPaletteOpen)
        {
            _viewModel.TraceExplorer.CloseCommandPalette();
        }
        else
        {
            _viewModel.TraceExplorer.OpenCommandPalette();
            this.GetVisualDescendants().OfType<TraceExplorerView>().FirstOrDefault()?.FocusCommandPalette();
        }

        e.Handled = true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (control && !alt && e.Key == Key.L)
        {
            Execute(_viewModel.FocusAddressCommand);
            e.Handled = true;
            return;
        }

        if (control && !alt && e.Key == Key.F)
        {
            Execute(_viewModel.FocusFilterCommand);
            e.Handled = true;
            return;
        }

        if (control && !alt && shift && e.Key == Key.C)
        {
            _ = FindActivePaneView()?.CopySelectedPathsAsync();
            e.Handled = true;
            return;
        }

        if (e.Source is TextBox && (e.Key is Key.C or Key.X or Key.V or Key.Delete or Key.F2))
        {
            return;
        }

        if (control && !alt)
        {
            if (!shift && e.Key is Key.D1 or Key.D2 or Key.D4)
            {
                Execute(_viewModel.SetLayoutCommand, e.Key == Key.D1 ? "1" : e.Key == Key.D2 ? "2" : "4");
                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case Key.T:
                    Execute(_viewModel.NewTabCommand);
                    break;
                case Key.W:
                    Execute(_viewModel.CloseTabCommand);
                    break;
                case Key.C:
                    Execute(_viewModel.CopySelectionCommand);
                    break;
                case Key.X:
                    Execute(_viewModel.CutSelectionCommand);
                    break;
                case Key.V:
                    Execute(_viewModel.PasteCommand);
                    break;
                case Key.Z:
                    Execute(_viewModel.UndoCommand);
                    break;
                case Key.Y:
                    Execute(_viewModel.RedoCommand);
                    break;
                default:
                    return;
            }

            e.Handled = true;
            return;
        }

        if (alt && e.Key is Key.Left or Key.Right or Key.Up)
        {
            Execute(e.Key switch
            {
                Key.Left => _viewModel.BackCommand,
                Key.Right => _viewModel.ForwardCommand,
                _ => _viewModel.UpCommand
            });
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                Execute(_viewModel.RenameCommand);
                break;
            case Key.F5:
                Execute(_viewModel.RefreshCommand);
                break;
            case Key.F6:
                _viewModel.CyclePane(shift ? -1 : 1);
                FocusActiveFiles();
                break;
            case Key.Delete:
                Execute(shift ? _viewModel.PermanentDeleteCommand : _viewModel.DeleteCommand);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private async void OnUserGuideClick(object? sender, RoutedEventArgs e) =>
        await new HelpAboutDialog(HelpAboutSection.Guide).ShowDialog(this);

    private async void OnShortcutsClick(object? sender, RoutedEventArgs e) =>
        await new HelpAboutDialog(HelpAboutSection.Shortcuts).ShowDialog(this);

    private async void OnAboutClick(object? sender, RoutedEventArgs e) =>
        await new HelpAboutDialog(HelpAboutSection.About).ShowDialog(this);

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_saving)
        {
            return;
        }

        _saving = true;
        if (_paneLayoutReady)
        {
            CapturePaneRatios();
        }

        await _viewModel.SaveAsync();
        _allowClose = true;
        Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.FocusAddressRequested -= OnFocusAddressRequested;
        _viewModel.FocusFilterRequested -= OnFocusFilterRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        RemoveHandler(KeyDownEvent, OnCommandPaletteKeyDown);
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
    }

    private void OnFocusAddressRequested(object? sender, EventArgs e) => FocusActiveAddress();

    private void OnFocusFilterRequested(object? sender, EventArgs e) => FocusActiveFilter();

    private FilePaneView? FindActivePaneView() => this.GetVisualDescendants()
        .OfType<FilePaneView>()
        .FirstOrDefault(view => ReferenceEquals(view.DataContext, _viewModel.ActivePane));

    private void FocusActiveAddress() => FindActivePaneView()?.FocusAddress();

    private void FocusActiveFilter() => FindActivePaneView()?.FocusFilter();

    private void FocusActiveFiles() => FindActivePaneView()?.FocusFiles();

    private static void Execute(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
    }
}
