using System.Diagnostics;
using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// Drives the real <c>git</c> executable. The row menus do exactly this at runtime, so the tests do
/// not stub git: a fake would keep passing while the command lines drifted.
/// </summary>
public sealed class GitClientTests
{
    private static readonly GitClient Client = new();

    [Fact]
    public async Task The_repository_root_is_found_from_a_nested_folder()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var nested = Path.GetDirectoryName(repo.Write("requirements/SYS1-001.md", "nested\n"))!;

        var root = await Client.DiscoverRootAsync(nested);

        Assert.NotNull(root);
        Assert.Equal(repo.Root, root!.TrimEnd(Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task A_folder_outside_a_repository_has_no_root()
    {
        using var temp = new TempDirectory();
        var outside = temp.CreateDirectory("loose");

        Assert.Null(await Client.DiscoverRootAsync(outside));
    }

    [Fact]
    public async Task Status_reports_the_branch_and_every_changed_path()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var requirements = repo.Write("requirements.md", "first\n");
        repo.CommitAll("initial");

        File.WriteAllText(requirements, "second\n");
        File.WriteAllText(repo.PathOf("notes.md"), "new file\n");

        var status = await Client.GetStatusAsync(repo.Root);

        Assert.NotNull(status);
        Assert.Equal("main", status!.Branch);
        Assert.Equal(2, status.Files.Count);
        Assert.Equal("M", status.BadgeFor(requirements));
        Assert.Equal("?", status.BadgeFor(repo.PathOf("notes.md")));
        Assert.Contains("2 changed", status.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Committing_one_path_leaves_the_other_work_uncommitted()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var first = repo.Write("first.md", "one\n");
        var second = repo.Write("second.md", "one\n");
        repo.CommitAll("initial");

        File.WriteAllText(first, "two\n");
        File.WriteAllText(second, "two\n");

        var result = await Client.CommitAsync(repo.Root, [first], "feat(trace): only the first");

        Assert.True(result.Ok, result.Message);
        Assert.Equal("two\n", repo.ShowHead("first.md"));

        // The unselected file must still be dirty, both on disk and in the snapshot.
        var status = await Client.GetStatusAsync(repo.Root);
        Assert.Equal("M", status!.BadgeFor(second));
        Assert.Null(status.Find(first));
    }

    [Fact]
    public async Task An_untracked_file_can_be_committed_by_path()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        repo.Write("readme.md", "root\n");
        repo.CommitAll("initial");

        var fresh = repo.Write("DOC-SYS1-001.md", "new document\n");
        var result = await Client.CommitAsync(repo.Root, [fresh], "docs(trace): add DOC-SYS1-001");

        Assert.True(result.Ok, result.Message);
        Assert.Equal("new document\n", repo.ShowHead("DOC-SYS1-001.md"));
    }

    [Fact]
    public async Task Discarding_changes_restores_the_committed_text()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var file = repo.Write("requirements.md", "committed\n");
        repo.CommitAll("initial");
        File.WriteAllText(file, "scratch\n");

        var result = await Client.DiscardAsync(repo.Root, [file]);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("committed\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Removing_from_the_index_keeps_the_file_on_disk()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var file = repo.Write("legacy.md", "old\n");
        repo.CommitAll("initial");

        var result = await Client.RemoveFromIndexAsync(repo.Root, file);

        Assert.True(result.Ok, result.Message);
        Assert.True(File.Exists(file));

        // git reports the same path twice here (staged deletion plus untracked). The snapshot keeps
        // one row per path, and the staged removal is the state the person just asked for.
        var status = await Client.GetStatusAsync(repo.Root);
        Assert.Single(status!.Files);
        Assert.Equal("D", status.BadgeFor(file));

        // Asking again must explain the state instead of surfacing raw git output.
        var second = await Client.RemoveFromIndexAsync(repo.Root, file);
        Assert.False(second.Ok);
        Assert.Contains("not tracked", second.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_head_version_is_available_only_for_a_tracked_file()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var tracked = repo.Write("requirements.md", "v1\n");
        repo.CommitAll("initial");
        File.WriteAllText(tracked, "v2\n");
        var untracked = repo.Write("draft.md", "draft\n");

        var committed = await Client.GetHeadContentAsync(repo.Root, tracked);
        var missing = await Client.GetHeadContentAsync(repo.Root, untracked);

        Assert.True(committed.Ok, committed.Message);
        Assert.Equal("v1\n", committed.Output.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.False(missing.Ok);
    }

    [Fact]
    public async Task History_lists_the_commits_that_touched_one_path()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        var file = repo.Write("requirements.md", "v1\n");
        repo.Write("other.md", "unrelated\n");
        repo.CommitAll("initial");
        File.WriteAllText(file, "v2\n");
        repo.CommitAll("feat(trace): change requirements");

        var history = await Client.GetHistoryAsync(repo.Root, file);

        // Newest first: the change just made, then the commit that first added the file.
        Assert.Equal("feat(trace): change requirements", history[0].Subject);
        Assert.Equal("PolyPane Test", history[0].Author);
        Assert.False(string.IsNullOrWhiteSpace(history[0].Commit));
        Assert.Equal(2, history.Count);

        // A file the second commit never touched has only its own history.
        Assert.Single(await Client.GetHistoryAsync(repo.Root, repo.PathOf("other.md")));
    }

    [Fact]
    public async Task An_empty_commit_message_is_refused_before_git_runs()
    {
        using var temp = new TempDirectory();
        var repo = new TestRepository(temp);
        repo.Init();
        repo.Write("requirements.md", "v1\n");
        repo.CommitAll("initial");
        File.WriteAllText(repo.PathOf("requirements.md"), "v2\n");

        var result = await Client.CommitAsync(repo.Root, [], "   ");

        Assert.False(result.Ok);
        Assert.Contains("empty", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_relative_path_inside_the_repository_is_normalised()
    {
        Assert.Equal("documents/sys.1/a.md", GitClient.RelativePath(
            "/repo",
            "/repo/documents/sys.1/a.md"));
        Assert.Null(GitClient.RelativePath("/repo", "/elsewhere/a.md"));
    }

    /// <summary>Temp repository with an isolated git identity, so the machine's config never leaks in.</summary>
    private sealed class TestRepository
    {
        private readonly TempDirectory _temp;

        public TestRepository(TempDirectory temp)
        {
            _temp = temp;
            Root = temp.CreateDirectory("repo");
            _temp.WriteFile("gitconfig", string.Empty);
        }

        public string Root { get; }

        public string PathOf(string relativePath) => Path.Combine(Root, relativePath);

        public string Write(string relativePath, string contents)
        {
            var path = PathOf(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
            return path;
        }

        public void Init()
        {
            Run("init", "-b", "main");

            // Identity goes into the repository's own config so the production <see cref="GitClient"/>
            // — which starts git without these overrides — can commit too.
            Run("config", "user.name", "PolyPane Test");
            Run("config", "user.email", "test@polypane.local");
            Run("add", "--all");
            Run("commit", "--allow-empty", "-m", "chore: empty root");
        }

        public void CommitAll(string message)
        {
            Run("add", "--all");
            Run("commit", "-m", message);
        }

        public string ShowHead(string relativePath) =>
            Run("show", $"HEAD:{relativePath}").Replace("\r\n", "\n", StringComparison.Ordinal);

        public string Run(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                WorkingDirectory = Root
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            // Keep the developer's global config (signing keys, hooks, autocrlf) out of the fixtures.
            startInfo.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_temp.Root, "gitconfig");
            startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            startInfo.Environment["GIT_AUTHOR_NAME"] = "PolyPane Test";
            startInfo.Environment["GIT_AUTHOR_EMAIL"] = "test@polypane.local";
            startInfo.Environment["GIT_COMMITTER_NAME"] = "PolyPane Test";
            startInfo.Environment["GIT_COMMITTER_EMAIL"] = "test@polypane.local";

            using var process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("git could not be started");
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"git {string.Join(' ', arguments)} failed: {error.Trim()}");
            }

            return output;
        }
    }
}

public sealed class GitRepositoryConfigTests
{
    [Fact]
    public async Task A_missing_config_file_loads_the_defaults()
    {
        using var temp = new TempDirectory();
        var config = await GitRepositoryConfigStore.LoadAsync(temp.Root);

        Assert.Equal(string.Empty, config.RepositoryRoot);
        Assert.True(config.CheckTraceBeforeCommit);
        Assert.Null(config.ResolveRoot(temp.Root));
    }

    [Fact]
    public async Task The_configured_root_round_trips_through_the_project_file()
    {
        using var temp = new TempDirectory();
        var project = temp.CreateDirectory("project");
        var repository = Path.Combine(project, "code", "repo");
        Directory.CreateDirectory(repository);

        var saved = new GitRepositoryConfig().WithRoot(project, repository);
        await GitRepositoryConfigStore.SaveAsync(project, saved with { CheckTraceBeforeCommit = false });

        var loaded = await GitRepositoryConfigStore.LoadAsync(project);

        Assert.Equal("code/repo", loaded.RepositoryRoot);
        Assert.False(loaded.CheckTraceBeforeCommit);
        Assert.Equal(
            Path.GetFullPath(repository).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(loaded.ResolveRoot(project)!).TrimEnd(Path.DirectorySeparatorChar));
        Assert.Contains(Path.Combine(".polypane", "trace", "git.json"), GitRepositoryConfigStore.GetConfigPath(project));
    }

    [Fact]
    public void A_root_outside_the_project_is_stored_as_an_absolute_path()
    {
        using var temp = new TempDirectory();
        var project = Path.Combine(temp.Root, "project");
        var outside = Path.Combine(temp.Root, "elsewhere");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(outside);

        var config = new GitRepositoryConfig().WithRoot(project, outside);

        Assert.True(Path.IsPathRooted(config.RepositoryRoot));
        Assert.Empty(config.Validate());
    }
}
