using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class TargetDialog : Window
{
    public TargetDialog()
    {
        InitializeComponent();
    }

    private TargetDialogViewModel ViewModel => (TargetDialogViewModel)DataContext!;

    private void OnAcceptClick(object? sender, RoutedEventArgs e) => Accept();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
    private void OnDoubleTapped(object? sender, TappedEventArgs e) => Accept();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private void Accept()
    {
        if (ViewModel.SelectedTarget is not null)
        {
            Close(ViewModel.SelectedTarget);
        }
    }
}
