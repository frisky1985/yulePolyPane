using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class AiSettingsDialog : Window
{
    public AiSettingsDialog()
    {
        InitializeComponent();
    }

    public AiSettingsDialog(AiSettingsDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        var viewModel = (AiSettingsDialogViewModel)DataContext!;

        // A project without a provider starts on the picker; one that already has an endpoint
        // starts on the key, which is the only field the catalogue leaves to the user.
        TextBox target = viewModel.IsProviderChosen ? ApiKeyBox : ProviderFilterBox;
        target.Focus();
        target.SelectAll();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Save();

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
            Save();
            e.Handled = true;
        }
    }

    /// <summary>Closes with the draft only when the view model accepts the input.</summary>
    private void Save()
    {
        var viewModel = (AiSettingsDialogViewModel)DataContext!;
        if (viewModel.TryCreateDraft() is { } draft)
        {
            Close(draft);
        }
    }
}
