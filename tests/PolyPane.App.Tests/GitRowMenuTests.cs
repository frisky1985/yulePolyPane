using System.Diagnostics;
using System.Text;
using Avalonia.Headless.XUnit;
using PolyPane.App.ViewModels;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.App.Tests;

/// <summary>
/// The Git row menus, driven through the real git executable against a temp repository. These cover
/// the wiring the maintainer would otherwise check by hand: which rows get the block, what a commit
/// touches, and whether the trace gate can stop one.
/// </summary>
public sealed class GitRowMenuTests
{
    private const string Requirements = """
        ```polypane
        {"id":"STKH-001","kind":"StakeholderRequirement","title":"避障","processes":["SYS.1"]}
        ```
        """;

    private const string Document = """
        ```polypane-doc
        {"id":"DOC-SYS1-001","title":"Plan","version":"v1.0","status":"Draft","owner":"qa"}
        ```
        """;

    [AvaloniaFact]
    public async Task A_row_inside_a_repository_gets_the_git_block_and_the_other_rows_do_not()
    {
        using var temp = new TempDirectory();
        var repository = new TestRepository(temp.Root);
        repository.Write("requirements.md", Requirements);
        repository.Write(Path.Combine("documents", "sys.1", "DOC-SYS1-001.md"), Document);
        repository.Init();

        var session = CreateSession();
        var viewModel = CreateViewModel(temp.Root, session);
        await viewModel.ScanAsync(temp.Root);

        var document = viewModel.Groups.SelectMany(group => group.Documents).First();
        Assert.True(document.Menu!.HasGit);
        Assert.NotNull(document.Menu.Git);

        // Clean repository: the commit entry exists, discarding is pointless and stays disabled.
        Assert.False(document.Menu.Git!.CanDiscard);

        // Outside a repository the block must disappear instead of showing dead entries.
        using var loose = new TempDirectory();
        var looseSession = CreateSession();
        var looseViewModel = CreateViewModel(loose.Root, looseSession);
        await File.WriteAllTextAsync(Path.Combine(loose.Root, "requirements.md"), Requirements);
        await looseViewModel.ScanAsync(loose.Root);

        Assert.All(
            looseViewModel.Groups.SelectMany(group => group.Nodes),
            node => Assert.False(node.Menu!.HasGit));
    }

    [AvaloniaFact]
    public async Task A_folder_without_a_repository_says_so_and_can_become_one()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);

        var session = CreateSession();
        var viewModel = CreateViewModel(temp.Root, session);
        await viewModel.ScanAsync(temp.Root);

        // Silence here is what looked like "the Git feature is missing" on the maintainer's machine.
        Assert.False(session.HasRepository);
        Assert.Contains("not inside a Git repository", session.StatusText);
        Assert.True(viewModel.GitNeedsRepository);

        // "fatal: not a git repository" is a normal empty state, so it must not be shown as an error.
        Assert.False(viewModel.GitDiagnosticVisible);

        await session.InitializeRepositoryAsync();

        Assert.True(session.HasRepository);
        Assert.Equal(Path.GetFullPath(temp.Root), Path.GetFullPath(session.RepositoryRoot));
        Assert.False(viewModel.GitNeedsRepository);
    }

    [AvaloniaFact]
    public async Task Committing_one_row_leaves_the_rest_of_the_working_tree_alone()
    {
        using var temp = new TempDirectory();
        var repository = new TestRepository(temp.Root);
        repository.Write("requirements.md", Requirements);
        repository.Write(Path.Combine("documents", "sys.1", "DOC-SYS1-001.md"), Document);
        repository.Init();

        var reported = new List<string>();
        var session = CreateSession(reported: reported);
        var viewModel = CreateViewModel(temp.Root, session);
        await viewModel.ScanAsync(temp.Root);

        // Both files are dirty; only the document row is committed.
        File.AppendAllText(Path.Combine(temp.Root, "requirements.md"), "\nEdited by hand.\n");
        var documentPath = Path.Combine(temp.Root, "documents", "sys.1", "DOC-SYS1-001.md");
        File.AppendAllText(documentPath, "\nEdited by hand.\n");
        await session.RefreshAsync(temp.Root);

        var document = viewModel.Groups.SelectMany(group => group.Documents).First();
        Assert.True(document.Menu!.Git!.CanDiscard);
        await document.Menu.Git.CommitCommand.ExecuteAsync(null);

        Assert.Contains(reported, message => message.StartsWith("Committed", StringComparison.Ordinal));
        Assert.Contains("Edited by hand", repository.ShowHead("documents/sys.1/DOC-SYS1-001.md"));
        Assert.DoesNotContain("Edited by hand", repository.ShowHead("requirements.md"));

        // The requirements file is still dirty, so its own row must still offer a discard.
        var node = viewModel.Groups.SelectMany(group => group.Nodes).First();
        Assert.NotNull(node.Menu!.Git);
    }

    [AvaloniaFact]
    public async Task The_trace_gate_stops_a_commit_while_the_graph_has_gaps()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "requirements.md"),
            """
            ```polypane
            {"id":"SYS2-001","kind":"SystemRequirement","title":"防夹力","links":["SYS9-001 refines"]}
            ```
            """);
        var repository = new TestRepository(temp.Root);
        repository.Init();

        var reported = new List<string>();
        var session = CreateSession(reported: reported);
        var viewModel = CreateViewModel(temp.Root, session);
        await viewModel.ScanAsync(temp.Root);

        session.CheckTraceBeforeCommit = true;
        session.BeforeCommit = viewModel.CheckTraceGateAsync;

        File.AppendAllText(Path.Combine(temp.Root, "requirements.md"), "\nEdited by hand.\n");
        await session.CommitAsync([]);

        Assert.Contains(reported, message => message.Contains("trace gate", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, repository.CommitCount());
    }

    [AvaloniaFact]
    public async Task A_clean_graph_passes_the_trace_gate()
    {
        using var temp = new TempDirectory();

        // The demo project is the repository's own idea of a complete SYS.1 to SWE.6 chain.
        foreach (var (name, contents) in DemoTraceProject.CreateFiles())
        {
            var path = Path.Combine(temp.Root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, contents);
        }

        var repository = new TestRepository(temp.Root);
        repository.Init();

        var session = CreateSession();
        var viewModel = CreateViewModel(temp.Root, session);
        await viewModel.ScanAsync(temp.Root);

        var blocked = await viewModel.CheckTraceGateAsync(CancellationToken.None);
        Assert.True(blocked is null, blocked);
        Assert.True(viewModel.HasGitSession);
        Assert.Contains(temp.Root, viewModel.GitRepositoryText, StringComparison.OrdinalIgnoreCase);
    }

    private static TraceExplorerViewModel CreateViewModel(string root, GitSession session) => new(
        () => root,
        _ => Task.CompletedTask,
        _ => { },
        git: session);

    private static GitSession CreateSession(
        List<string>? reported = null,
        string message = "feat(trace): commit from the row menu") => new(
        new GitClient(),
        (_, _, _) => Task.FromResult(true),
        (_, _, _) => Task.FromResult<string?>(message),
        (_, _) => Task.CompletedTask,
        (_, _) => Task.CompletedTask,
        text => reported?.Add(text));

    /// <summary>Temp repository with its own identity so the machine's global config never leaks in.</summary>
    private sealed class TestRepository
    {
        private readonly string _root;
        private readonly string _configPath;

        public TestRepository(string root)
        {
            _root = root;
            _configPath = Path.Combine(Path.GetTempPath(), $"polypane-gitconfig-{Guid.NewGuid():N}");
            File.WriteAllText(_configPath, string.Empty);
        }

        public void Init()
        {
            Run("init", "-b", "main");
            Run("config", "user.name", "PolyPane Test");
            Run("config", "user.email", "test@polypane.local");
            Run("add", "--all");
            Run("commit", "-m", "chore: initial");
        }

        public void Write(string relativePath, string contents)
        {
            var path = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }

        public string ShowHead(string relativePath) =>
            Run("show", $"HEAD:{relativePath}").Replace("\r\n", "\n", StringComparison.Ordinal);

        public int CommitCount()
        {
            var text = Run("rev-list", "--count", "HEAD").Trim();
            return int.Parse(text);
        }

        private string Run(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                WorkingDirectory = _root
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            startInfo.Environment["GIT_CONFIG_GLOBAL"] = _configPath;
            startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";

            using var process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("git could not be started");
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error.Trim()}");
            }

            return output;
        }
    }
}
