using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PolyPane.App.ViewModels;
using PolyPane.Core.Traceability;

namespace PolyPane.App.Views;

/// <summary>
/// Task 3.3: the confirmation panel. It closes with the confirmation result, or with null when the
/// reviewer walked away without deciding — an undecided candidate never reaches the project.
/// </summary>
public sealed partial class RequirementReviewDialog : Window
{
    public RequirementReviewDialog()
    {
        InitializeComponent();
    }

    public RequirementReviewDialog(RequirementReviewViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.Decided += OnDecided;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // The reviewer has to read before accepting, so the panel opens on the text, not on the button.
        Focus();
    }

    private void OnDecided(object? sender, ReqGenConfirmResult result) => Close(result);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            // A multiline box would otherwise swallow the key while the reviewer is editing.
            Close(null);
            e.Handled = true;
        }
    }
}
