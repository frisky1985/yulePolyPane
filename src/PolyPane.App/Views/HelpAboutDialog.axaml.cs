using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PolyPane.App.Views;

public enum HelpAboutSection
{
    Guide,
    Shortcuts,
    About
}

public sealed partial class HelpAboutDialog : Window
{
    public HelpAboutDialog() : this(HelpAboutSection.Guide)
    {
    }

    public HelpAboutDialog(HelpAboutSection section)
    {
        InitializeComponent();
        Section = section;
        GuidePanel.IsVisible = section == HelpAboutSection.Guide;
        ShortcutsPanel.IsVisible = section == HelpAboutSection.Shortcuts;
        AboutPanel.IsVisible = section == HelpAboutSection.About;
        DialogEyebrowText.Text = section switch
        {
            HelpAboutSection.Guide => "GETTING STARTED",
            HelpAboutSection.Shortcuts => "REFERENCE",
            HelpAboutSection.About => "PRODUCT INFORMATION",
            _ => string.Empty
        };
        DialogTitleText.Text = section switch
        {
            HelpAboutSection.Guide => "User guide",
            HelpAboutSection.Shortcuts => "Keyboard shortcuts",
            HelpAboutSection.About => "About PolyPane",
            _ => string.Empty
        };
        Title = $"{DialogTitleText.Text} - PolyPane";
        var version = typeof(HelpAboutDialog).Assembly.GetName().Version?.ToString(3) ?? "Unknown";
        VersionText.Text = $"v{version}";
        ReleaseText.Text = version;
        RuntimeText.Text = $".NET {Environment.Version.Major} · Avalonia";
    }

    public HelpAboutSection Section { get; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        CloseDialogButton.Focus();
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
