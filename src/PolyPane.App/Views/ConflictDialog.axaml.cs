using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PolyPane.App.ViewModels;
using PolyPane.Core.Models;

namespace PolyPane.App.Views;

public sealed partial class ConflictDialog : Window
{
    public ConflictDialog()
    {
        InitializeComponent();
    }

    public ConflictDialog(ConflictDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private ConflictDialogViewModel ViewModel => (ConflictDialogViewModel)DataContext!;

    private void OnSkipClick(object? sender, RoutedEventArgs e) => Choose(ConflictAction.Skip);
    private void OnOverwriteClick(object? sender, RoutedEventArgs e) => Choose(ConflictAction.Overwrite);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(new ConflictDecision(ConflictAction.Cancel));
    private void OnRenameClick(object? sender, RoutedEventArgs e) => Choose(ConflictAction.Rename);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(new ConflictDecision(ConflictAction.Cancel));
            e.Handled = true;
        }
    }

    private void Choose(ConflictAction action)
    {
        if (action == ConflictAction.Rename)
        {
            var name = ViewModel.NewName.Trim();
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
            {
                ViewModel.ValidationMessage = "Enter a valid name without path separators.";
                return;
            }

            Close(new ConflictDecision(action, name, ViewModel.ApplyToAll));
            return;
        }

        Close(new ConflictDecision(action, null, ViewModel.ApplyToAll));
    }
}
