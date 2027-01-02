using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

/// <summary>
/// Task 3.4: the elicitation session panel. It closes with the identifiers confirmed here so the
/// explorer can rescan and select the new requirement (task 3.5), or with null when nothing was
/// confirmed.
/// </summary>
public sealed partial class RequirementSessionDialog : Window
{
    public RequirementSessionDialog()
    {
        InitializeComponent();
    }

    public RequirementSessionDialog(RequirementSessionViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        var viewModel = (RequirementSessionViewModel)DataContext!;
        // Reading the AI configuration and the saved sessions happens on open, not on a button.
        _ = viewModel.InitializeAsync();
        NoteBox.Focus();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(CreateOutcome());

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(CreateOutcome());
            e.Handled = true;
        }
    }

    private void OnNoteKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        var viewModel = (RequirementSessionViewModel)DataContext!;
        if (viewModel.SendCommand.CanExecute(null))
        {
            viewModel.SendCommand.Execute(null);
        }

        e.Handled = true;
    }

    private RequirementSessionOutcome CreateOutcome() =>
        ((RequirementSessionViewModel)DataContext!).CreateOutcome();
}
