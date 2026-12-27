using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PolyPane.App.Views;
using Xunit;

namespace PolyPane.App.Tests;

public sealed class HelpAboutDialogTests
{
    [AvaloniaFact]
    public void Main_toolbar_groups_help_and_about_under_one_menu()
    {
        var window = new MainWindow();

        var button = window.FindControl<Button>("HelpAboutButton");
        Assert.NotNull(button);
        var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
        Assert.Equal(3, flyout.Items.OfType<MenuItem>().Count());
        Assert.NotNull(window.FindControl<MenuItem>("UserGuideMenuItem"));
        Assert.NotNull(window.FindControl<MenuItem>("ShortcutsMenuItem"));
        Assert.NotNull(window.FindControl<MenuItem>("AboutMenuItem"));
    }

    [AvaloniaFact]
    public void Help_dialog_opens_only_the_requested_section()
    {
        var guide = new HelpAboutDialog(HelpAboutSection.Guide);
        Assert.True(guide.FindControl<StackPanel>("GuidePanel")!.IsVisible);
        Assert.False(guide.FindControl<StackPanel>("ShortcutsPanel")!.IsVisible);
        Assert.False(guide.FindControl<StackPanel>("AboutPanel")!.IsVisible);
        Assert.Equal("User guide", guide.FindControl<TextBlock>("DialogTitleText")!.Text);

        var shortcuts = new HelpAboutDialog(HelpAboutSection.Shortcuts);
        Assert.False(shortcuts.FindControl<StackPanel>("GuidePanel")!.IsVisible);
        Assert.True(shortcuts.FindControl<StackPanel>("ShortcutsPanel")!.IsVisible);
        Assert.False(shortcuts.FindControl<StackPanel>("AboutPanel")!.IsVisible);
        Assert.Equal("Keyboard shortcuts", shortcuts.FindControl<TextBlock>("DialogTitleText")!.Text);

        var about = new HelpAboutDialog(HelpAboutSection.About);
        Assert.False(about.FindControl<StackPanel>("GuidePanel")!.IsVisible);
        Assert.False(about.FindControl<StackPanel>("ShortcutsPanel")!.IsVisible);
        Assert.True(about.FindControl<StackPanel>("AboutPanel")!.IsVisible);
        Assert.Equal("About PolyPane", about.FindControl<TextBlock>("DialogTitleText")!.Text);
    }

    [AvaloniaFact]
    public void About_dialog_uses_the_assembly_version()
    {
        var dialog = new HelpAboutDialog(HelpAboutSection.About);
        var expected = typeof(HelpAboutDialog).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];

        Assert.Equal($"v{expected}", dialog.FindControl<TextBlock>("VersionText")!.Text);
        Assert.Equal(expected, dialog.FindControl<TextBlock>("ReleaseText")!.Text);
        Assert.Equal("About PolyPane - PolyPane", dialog.Title);
    }

    [AvaloniaFact]
    public void Opening_help_dialog_focuses_the_close_button()
    {
        var dialog = new HelpAboutDialog(HelpAboutSection.Guide);

        dialog.Show();

        Assert.True(dialog.FindControl<Button>("CloseDialogButton")!.IsFocused);
    }

    [AvaloniaFact]
    public void Escape_closes_the_help_dialog()
    {
        var dialog = new HelpAboutDialog(HelpAboutSection.Guide);
        dialog.Show();

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.False(dialog.IsVisible);
    }
}
