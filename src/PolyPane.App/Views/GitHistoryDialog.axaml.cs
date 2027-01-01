using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PolyPane.App.Views;

public sealed partial class GitHistoryDialog : Window
{
    public GitHistoryDialog()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
