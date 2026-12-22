using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PolyPane.App.Services;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Services;

namespace PolyPane.App;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static MainWindowViewModel CreateDefaultViewModel(out WindowDialogService dialogs)
    {
        var fileSystem = new FileSystemService();
        var operations = new FileOperationService(fileSystem, new PlatformTrashService());
        var comparisons = new FileComparisonService();
        var settings = new JsonSettingsService(Path.Combine(AppContext.BaseDirectory, "Data"));
        dialogs = new WindowDialogService();
        return new MainWindowViewModel(fileSystem, operations, comparisons, settings, dialogs);
    }
}
