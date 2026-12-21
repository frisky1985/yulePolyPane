using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private bool _allowClose;
    private bool _saving;

    public MainWindow() : this(App.CreateDefaultViewModel(out var dialogs))
    {
        dialogs.Owner = this;
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.FocusAddressRequested += OnFocusAddressRequested;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble, true);
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        await _viewModel.InitializeAsync();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (control && e.Key == Key.L)
        {
            Execute(_viewModel.FocusAddressCommand);
            e.Handled = true;
            return;
        }

        if (e.Source is TextBox && (e.Key is Key.C or Key.X or Key.V or Key.Delete or Key.F2))
        {
            return;
        }

        if (control && !alt)
        {
            switch (e.Key)
            {
                case Key.T:
                    Execute(_viewModel.NewTabCommand);
                    break;
                case Key.W:
                    Execute(_viewModel.CloseTabCommand);
                    break;
                case Key.D1:
                    Execute(_viewModel.SetLayoutCommand, "1");
                    break;
                case Key.D2:
                    Execute(_viewModel.SetLayoutCommand, "2");
                    break;
                case Key.D4:
                    Execute(_viewModel.SetLayoutCommand, "4");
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

        if (alt && e.Key is Key.Left or Key.Right)
        {
            Execute(e.Key == Key.Left ? _viewModel.BackCommand : _viewModel.ForwardCommand);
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
            case Key.Delete:
                Execute(shift ? _viewModel.PermanentDeleteCommand : _viewModel.DeleteCommand);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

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
        await _viewModel.SaveAsync();
        _allowClose = true;
        Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.FocusAddressRequested -= OnFocusAddressRequested;
        RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
    }

    private void OnFocusAddressRequested(object? sender, EventArgs e) => FocusActiveAddress();

    private void FocusActiveAddress()
    {
        var pane = this.GetVisualDescendants()
            .OfType<FilePaneView>()
            .FirstOrDefault(view => ReferenceEquals(view.DataContext, _viewModel.ActivePane));
        pane?.FocusAddress();
    }

    private static void Execute(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
    }
}
