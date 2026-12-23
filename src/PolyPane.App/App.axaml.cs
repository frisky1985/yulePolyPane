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
            var startupPath = desktop.Args?.FirstOrDefault(argument => !string.IsNullOrWhiteSpace(argument));
            desktop.MainWindow = new MainWindow(startupPath);
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static MainWindowViewModel CreateDefaultViewModel(out WindowDialogService dialogs)
    {
        var fileSystem = new FileSystemService();
        var operations = new FileOperationService(fileSystem, new PlatformTrashService());
        var comparisons = new FileComparisonService();
        var settings = new JsonSettingsService(ResolveSettingsDirectory());
        dialogs = new WindowDialogService();
        return new MainWindowViewModel(fileSystem, operations, comparisons, settings, dialogs);
    }

    /// <summary>
    /// Prefers the portable Data folder next to the executable and falls back to the
    /// user profile when that location is read-only (USB stick, Program Files).
    /// </summary>
    private static string ResolveSettingsDirectory()
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "Data");
        if (IsWritable(portable))
        {
            return portable;
        }

        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData
                 })
        {
            var root = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var fallback = Path.Combine(root, "PolyPane");
            if (IsWritable(fallback))
            {
                return fallback;
            }
        }

        return portable;
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}");
            using (File.Create(probe))
            {
            }

            File.Delete(probe);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
