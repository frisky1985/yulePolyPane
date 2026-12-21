using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class InputDialog : Window
{
    public InputDialog()
    {
        InitializeComponent();
    }

    public InputDialog(InputDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ValueBox.Focus();
        ValueBox.SelectAll();
    }

    private void OnAcceptClick(object? sender, RoutedEventArgs e) => Accept();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Accept();
            e.Handled = true;
        }
    }

    private void Accept() => Close(((InputDialogViewModel)DataContext!).Value);
}
