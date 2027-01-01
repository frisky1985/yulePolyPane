using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Traceability;

namespace PolyPane.UiShot;

/// <summary>
/// Drives the real application on a real (virtual) display so the Git screens can be photographed
/// with working layout. The headless test host cannot do this: every ScrollViewer there reports an
/// extent of zero, which hides exactly the list and panel areas these screenshots have to show.
/// </summary>
internal static class Program
{
    private const string ProjectRoot = "/tmp/uishot-project";
    private static readonly string Output = "/workspace/artifacts/screenshots";

    [STAThread]
    public static void Main(string[] args)
    {
        SeedProject();
        Directory.CreateDirectory(Output);
        var builder = AppBuilder.Configure<PolyPane.App.App>()
            .UsePlatformDetect()
            .WithInterFont();
        Dispatcher.UIThread.Post(async () => await CaptureAllAsync(), DispatcherPriority.Background);
        builder.StartWithClassicDesktopLifetime([ProjectRoot]);
    }

    private static async Task CaptureAllAsync()
    {
        try
        {
            var lifetime = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            var window = lifetime.MainWindow!;
            window.Width = 1400;
            window.Height = 860;
            await Task.Delay(2000);

            var viewModel = (MainWindowViewModel)window.DataContext!;

            // Files view first: the footer line and the context menu live here.
            viewModel.IsProcessView = false;
            await Task.Delay(800);
            await ShotAsync(window, "20-files-view.png");
            await File.WriteAllLinesAsync(
                Path.Combine(Output, "uishot-diagnostics.txt"),
                [
                    $"session.hasRepository={viewModel.Git.HasRepository}",
                    $"session.status={viewModel.Git.StatusText}",
                    $"session.root={viewModel.Git.RepositoryRoot}",
                    $"pane1.path={viewModel.Panes[0].SelectedTab.CurrentPath}",
                    $"pane1.hasRepository={viewModel.Panes[0].HasGitRepository}",
                    $"pane1.status={viewModel.Panes[0].GitStatusText}"
                ]);

            var filesGrid = window.GetVisualDescendants()
                .OfType<FilePaneView>()
                .Select(pane => pane.FindControl<DataGrid>("FileGrid"))
                .FirstOrDefault(grid => grid is not null);
            if (filesGrid?.ContextMenu is { } filesMenu)
            {
                filesMenu.Open(filesGrid);
                await Task.Delay(700);
                await ShotScreenAsync("21-files-context-menu.png");

                // Hovering is not available, so the Git submenu is opened through its own flag.
                var gitItem = filesMenu.GetLogicalDescendants()
                    .OfType<MenuItem>()
                    .FirstOrDefault(item => string.Equals(item.Header as string, "Git", StringComparison.Ordinal));
                if (gitItem is not null)
                {
                    gitItem.IsSubMenuOpen = true;
                    await Task.Delay(700);
                    await ShotScreenAsync("21b-files-git-submenu.png");
                    gitItem.IsSubMenuOpen = false;
                }

                filesMenu.Close();
                await Task.Delay(300);
            }

            // Trace view with every module expanded, so the rails and the documents can be compared.
            viewModel.IsProcessView = true;
            await viewModel.TraceExplorer.ScanAsync(ProjectRoot);
            foreach (var group in viewModel.TraceExplorer.Groups)
            {
                group.IsExpanded = true;
            }

            await Task.Delay(900);
            await ShotAsync(window, "22-processes-tree.png");

            var documentRow = window.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(button => button.DataContext is TraceDocumentRowViewModel { Id: "DOC-SYS1-002" });
            if (documentRow?.ContextFlyout is { } rowMenu)
            {
                rowMenu.ShowAt(documentRow);
                await Task.Delay(700);
                await ShotScreenAsync("23-row-git-menu.png");
                rowMenu.Hide();
                await Task.Delay(300);
            }

            // Repository card: open Connect and scroll the card into view for real.
            viewModel.TraceExplorer.IsConnectExpanded = true;
            await Task.Delay(400);
            if (FindCheckBox(window, "Block commits while the trace gate reports errors") is { } checkBox)
            {
                checkBox.BringIntoView();
                await Task.Delay(600);
            }

            var cardButtons = window.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(button => string.Equals(button.Content as string, "Commit all", StringComparison.Ordinal));
            cardButtons?.BringIntoView();
            await Task.Delay(700);
            await ShotAsync(window, "24-repository-card.png");

            // History window, filled the way the row menu fills it.
            var history = new GitHistoryDialog
            {
                DataContext = new GitHistoryDialogViewModel(
                    Path.Combine(ProjectRoot, "documents", "sys.1", "DOC-SYS1-002.md"),
                    [
                        new("ef29cfb", "PolyPane Dev", "2027-01-01", "feat(git): bind a repository and act on it from the row menus"),
                        new("1840862", "PolyPane Dev", "2026-12-31", "feat(trace): refuse to overwrite a file that changed after it was read"),
                        new("74834b1", "PolyPane Dev", "2026-12-30", "feat(trace): anchor the audit chain and gate projects in CI")
                    ]),
                Width = 760,
                Height = 520
            };
            history.Show();
            await Task.Delay(900);
            await ShotAsync(history, "25-git-history.png");
            history.Close();

            // The empty state: a folder that is not a repository. This is what looked like a missing
            // feature, so it has to say why and offer to create a repository.
            const string plainRoot = "/tmp/uishot-plain";
            SeedPlainProject(plainRoot);
            viewModel.IsProcessView = false;
            await viewModel.ActivePane.SelectedTab.NavigateAsync(plainRoot, false);
            await Task.Delay(700);
            await ShotAsync(window, "26-no-repository-footer.png");

            viewModel.IsProcessView = true;
            await viewModel.TraceExplorer.ScanAsync(plainRoot);
            viewModel.TraceExplorer.IsConnectExpanded = true;
            await Task.Delay(600);
            if (FindCheckBox(window, "Block commits while the trace gate reports errors") is { } plainCheckBox)
            {
                plainCheckBox.BringIntoView();
                await Task.Delay(700);
            }

            await ShotAsync(window, "27-no-repository-card.png");

            // Document delete through the real row menu. The confirm dialog is opened and confirmed
            // exactly the way a person would, so both the file removal and the row removal are
            // observed instead of inferred from a unit test.
            viewModel.IsProcessView = true;
            await viewModel.TraceExplorer.ScanAsync(ProjectRoot);
            foreach (var group in viewModel.TraceExplorer.Groups)
            {
                group.IsExpanded = true;
            }

            await Task.Delay(700);
            var doomed = viewModel.TraceExplorer.Groups
                .SelectMany(group => group.Documents)
                .First(row => row.Id == "DOC-SYS1-001");
            var doomedPath = doomed.SourcePath;
            var rowButtons = window.GetVisualDescendants()
                .OfType<Button>()
                .First(button => button.DataContext is TraceDocumentRowViewModel { Id: "DOC-SYS1-001" });
            var rowFlyout = (MenuFlyout)rowButtons.ContextFlyout!;
            rowFlyout.ShowAt(rowButtons);
            await Task.Delay(600);
            await ShotScreenAsync("28-doc-menu.png");

            var deleteItem = rowFlyout.Items
                .OfType<MenuItem>()
                .First(item => string.Equals(item.Header as string, "Delete document", StringComparison.Ordinal));
            var deleting = ((IAsyncRelayCommand)deleteItem.Command!).ExecuteAsync(null);
            await Task.Delay(1500);

            var confirmDialog = lifetime.Windows
                .FirstOrDefault(candidate => !ReferenceEquals(candidate, window) && candidate.IsVisible);
            if (confirmDialog is not null)
            {
                await ShotAsync(confirmDialog, "29-delete-confirm.png");
                confirmDialog.GetVisualDescendants()
                    .OfType<Button>()
                    .First(button => string.Equals(button.Content as string, "Delete document", StringComparison.Ordinal))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            await deleting;
            await Task.Delay(1000);
            await ShotAsync(window, "30-after-delete.png");
            await File.WriteAllLinesAsync(
                Path.Combine(Output, "delete-check.txt"),
                [
                    $"id={doomed.Id}",
                    $"path={doomedPath}",
                    $"confirmDialogSeen={confirmDialog is not null}",
                    $"fileExistsAfterDelete={File.Exists(doomedPath)}",
                    $"rowStillInTree={viewModel.TraceExplorer.Groups.SelectMany(g => g.Documents).Any(r => r.Id == doomed.Id)}",
                    $"status={viewModel.TraceExplorer.StatusText}"
                ]);
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(Path.Combine(Output, "uishot-error.txt"), exception.ToString());
        }
        finally
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
            {
                life.Shutdown();
            }
        }
    }

    /// <summary>Renders the window's own visual tree, so the file does not depend on the WM.</summary>
    private static async Task ShotAsync(Window window, string name)
    {
        await Task.Delay(200);
        var size = new PixelSize(
            Math.Max(1, (int)Math.Round(window.Bounds.Width)),
            Math.Max(1, (int)Math.Round(window.Bounds.Height)));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(Output, name));
    }

    /// <summary>
    /// Full-screen capture, the only way to include a flyout or context menu: those live in their own
    /// popup window and are not part of the main window's visual tree.
    /// </summary>
    private static async Task ShotScreenAsync(string name)
    {
        var startInfo = new ProcessStartInfo("import")
        {
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("-window");
        startInfo.ArgumentList.Add("root");
        startInfo.ArgumentList.Add(Path.Combine(Output, name));
        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return;
        }

        await process.WaitForExitAsync();
        await Task.Delay(100);
    }

    private static T? Find<T>(Visual root) where T : Visual =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault();

    private static CheckBox? FindCheckBox(Visual root, string content) =>
        root.GetVisualDescendants()
            .OfType<CheckBox>()
            .FirstOrDefault(box => string.Equals(box.Content as string, content, StringComparison.Ordinal));

    private static void SeedPlainProject(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Directory.CreateDirectory(root);
        foreach (var (name, contents) in DemoTraceProject.CreateFiles())
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }
    }

    private static void SeedProject()
    {
        if (Directory.Exists(ProjectRoot))
        {
            Directory.Delete(ProjectRoot, recursive: true);
        }

        Directory.CreateDirectory(ProjectRoot);
        foreach (var (name, contents) in DemoTraceProject.CreateFiles())
        {
            var path = Path.Combine(ProjectRoot, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }

        var documents = Path.Combine(ProjectRoot, "documents", "sys.1");
        Directory.CreateDirectory(documents);
        File.WriteAllText(
            Path.Combine(documents, "DOC-SYS1-001.md"),
            """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"System plan","version":"1.0","status":"Draft","owner":"systems-lead"}
            ```
            """);
        File.WriteAllText(
            Path.Combine(documents, "DOC-SYS1-002.md"),
            """
            ```polypane-doc
            {"id":"DOC-SYS1-002","title":"Verification plan","version":"1.0","status":"Draft","owner":"qa"}
            ```
            """);

        var config = Path.Combine(Path.GetTempPath(), "uishot-gitconfig");
        File.WriteAllText(config, string.Empty);
        RunGit(config, "init", "-b", "main");
        RunGit(config, "config", "user.name", "PolyPane Dev");
        RunGit(config, "config", "user.email", "dev@polypane.local");
        RunGit(config, "add", "--all");
        RunGit(config, "commit", "-m", "chore: seed demo project");

        // One dirty file, so a badge and a "clean" row can be told apart.
        File.AppendAllText(
            Path.Combine(documents, "DOC-SYS1-002.md"),
            "\nOpen point: confirm the test rig against the customer bench.\n");
    }

    private static void RunGit(string config, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            WorkingDirectory = ProjectRoot
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["GIT_CONFIG_GLOBAL"] = config;
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException("git could not be started");
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error.Trim()}");
        }
    }
}
