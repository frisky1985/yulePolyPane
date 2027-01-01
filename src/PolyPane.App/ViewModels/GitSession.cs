using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

/// <summary>
/// The Git operations a row menu can offer, shared by the Files pane and the Processes tree so both
/// places behave the same and one implementation has to be kept honest.
///
/// The session holds the last status snapshot; it does not watch the repository. Every action
/// re-reads the status afterwards, which is cheap (one <c>git status</c>) and never shows a stale
/// badge next to a file that was just committed.
/// </summary>
public sealed partial class GitSession : ObservableObject
{
    private readonly GitClient _client;
    private readonly Func<string, string, string, Task<bool>> _confirm;
    private readonly Func<string, string, string, Task<string?>> _prompt;
    private readonly Func<string, string, Task> _compare;
    private readonly Func<string, IReadOnlyList<GitHistoryEntry>, Task> _showHistory;
    private readonly Action<string> _report;
    private string _projectRoot = string.Empty;

    /// <summary>Root as written in the config (empty when discovery decides), needed to save one field.</summary>
    private string _configuredRoot = string.Empty;

    public GitSession(
        GitClient client,
        Func<string, string, string, Task<bool>> confirm,
        Func<string, string, string, Task<string?>> prompt,
        Func<string, string, Task> compare,
        Func<string, IReadOnlyList<GitHistoryEntry>, Task> showHistory,
        Action<string> report)
    {
        _client = client;
        _confirm = confirm;
        _prompt = prompt;
        _compare = compare;
        _showHistory = showHistory;
        _report = report;
    }

    /// <summary>Last repository root found, so the status can be refreshed without a folder argument.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepository))]
    private string _repositoryRoot = string.Empty;

    [ObservableProperty]
    private GitStatusSnapshot? _status;

    [ObservableProperty]
    private string _statusText = "No Git repository yet.";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _checkTraceBeforeCommit = true;

    /// <summary>False when the <c>git</c> executable itself could not be started.</summary>
    [ObservableProperty]
    private bool _gitAvailable = true;

    /// <summary>What git answered when discovery failed, so a refusal is not silent.</summary>
    [ObservableProperty]
    private string _diagnosticText = string.Empty;

    private static bool IsMissingGit(string message) =>
        message.Contains("not available", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("cannot find the file", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extra gate run before a commit lands, supplied by the trace explorer: returning a message
    /// blocks the commit. The Files pane has no graph, so it leaves this null.
    /// </summary>
    public Func<CancellationToken, Task<string?>>? BeforeCommit { get; set; }

    /// <summary>
    /// Raised after every successful refresh, so row menus can rebuild their enable states. One
    /// subscriber (the explorer) keeps this from turning into a leak per row.
    /// </summary>
    public event EventHandler? StatusChanged;

    public bool HasRepository => RepositoryRoot.Length > 0;

    public bool HasChanges => Status is { Files.Count: > 0 };

    /// <summary>True when the path has uncommitted work, i.e. the menu items that need it can run.</summary>
    public bool IsChanged(string fullPath) => Status?.Find(fullPath) is not null;

    public string BadgeFor(string fullPath) => Status?.BadgeFor(fullPath) ?? string.Empty;

    /// <summary>Re-reads the repository containing <paramref name="projectRoot"/> and its status.</summary>
    public async Task<bool> RefreshAsync(string projectRoot, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
        {
            _projectRoot = string.Empty;
            RepositoryRoot = string.Empty;
            Status = null;
            StatusText = "No folder to look for a repository in.";
            return false;
        }

        _projectRoot = Path.GetFullPath(projectRoot);
        GitRepositoryConfig config;
        try
        {
            config = await GitRepositoryConfigStore.LoadAsync(_projectRoot, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException)
        {
            config = new GitRepositoryConfig();
            _report($"The Git config could not be read: {exception.Message}");
        }

        CheckTraceBeforeCommit = config.CheckTraceBeforeCommit;
        _configuredRoot = config.RepositoryRoot;

        // An explicit root in the config wins over discovery: monorepos and worktrees are exactly the
        // cases where "the nearest .git above this folder" is the wrong answer.
        var root = config.ResolveRoot(_projectRoot);
        if (root is null)
        {
            var probe = await _client.ProbeAsync(_projectRoot, cancellationToken).ConfigureAwait(false);
            root = probe.Root;
            DiagnosticText = probe.Error;
        }
        else
        {
            DiagnosticText = string.Empty;
        }

        if (root is null)
        {
            RepositoryRoot = string.Empty;
            Status = null;
            GitAvailable = !IsMissingGit(DiagnosticText);
            // "not a git repository" is a normal state, not something to shout in red; every other
            // refusal (dubious ownership, permissions) is worth showing verbatim.
            if (DiagnosticText.Contains("not a git repository", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticText = string.Empty;
            }

            StatusText = GitAvailable
                ? "This folder is not inside a Git repository."
                : "Git was not found. Install Git, or put git.exe on PATH.";
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        RepositoryRoot = root;
        var status = await _client.GetStatusAsync(root, cancellationToken).ConfigureAwait(false);
        Status = status;
        GitAvailable = status is not null;
        StatusText = status is null
            ? $"The repository status could not be read. {DiagnosticText}".Trim()
            : status.Summary;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return status is not null;
    }

    [RelayCommand]
    private async Task RefreshStatusAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await RefreshAsync(_projectRoot).ConfigureAwait(true);
            _report(StatusText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Runs <c>git init</c> in the open folder. Without this the Git entries stay hidden for every
    /// project that is not a repository yet, which reads as "the feature is missing".
    /// </summary>
    [RelayCommand]
    public async Task InitializeRepositoryAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(_projectRoot))
        {
            return;
        }

        if (!await _confirm(
                "Initialize Git repository",
                $"Create a Git repository in {_projectRoot}? Existing files are not touched and nothing is committed.",
                "Initialize").ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _client.InitializeAsync(_projectRoot).ConfigureAwait(true);
            if (!result.Ok)
            {
                DiagnosticText = result.Message;
                _report($"git init failed: {result.Message}");
                return;
            }

            await RefreshAsync(_projectRoot).ConfigureAwait(true);
            _report(HasRepository
                ? $"Repository initialized · {StatusText}"
                : $"git init succeeded, but no repository was found: {DiagnosticText}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Commits the given paths, or the whole working tree when the list is empty. The message comes
    /// from the person, never from a template: a commit message that wrote itself is worse than none.
    /// </summary>
    public async Task CommitAsync(IReadOnlyList<string> fullPaths)
    {
        if (IsBusy)
        {
            return;
        }

        if (!HasRepository)
        {
            _report("Open a folder inside a Git repository first.");
            return;
        }

        var scope = fullPaths.Count == 0
            ? "every change in the working tree"
            : fullPaths.Count == 1
                ? Path.GetFileName(fullPaths[0])
                : $"{fullPaths.Count} selected files";
        var message = await _prompt(
            "Commit",
            $"Commit message for {scope}:",
            string.Empty).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(message))
        {
            _report("Commit cancelled: no message.");
            return;
        }

        IsBusy = true;
        try
        {
            if (CheckTraceBeforeCommit && BeforeCommit is { } gate && await gate(CancellationToken.None)
                    .ConfigureAwait(true) is { } blocked)
            {
                _report(blocked);
                return;
            }

            var result = await _client.CommitAsync(RepositoryRoot, fullPaths, message.Trim())
                .ConfigureAwait(true);
            _report(result.Ok
                ? $"Committed {scope}."
                : $"Commit refused: {result.Message}");
            await RefreshAsync(_projectRoot).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Throws away uncommitted edits. Asks first, because git cannot bring them back.</summary>
    public async Task DiscardAsync(IReadOnlyList<string> fullPaths)
    {
        if (IsBusy || !HasRepository || fullPaths.Count == 0)
        {
            if (fullPaths.Count == 0)
            {
                _report("Select a file with uncommitted changes first.");
            }

            return;
        }

        var names = string.Join(Environment.NewLine, fullPaths.Select(Path.GetFileName));
        if (!await _confirm(
                "Discard changes",
                $"Throw away the uncommitted changes to:{Environment.NewLine}{names}{Environment.NewLine}{Environment.NewLine}The committed version comes back and the edits are gone for good.",
                "Discard")
            .ConfigureAwait(true))
        {
            _report("Discard cancelled.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _client.DiscardAsync(RepositoryRoot, fullPaths).ConfigureAwait(true);
            _report(result.Ok
                ? $"Discarded changes in {fullPaths.Count} file(s)."
                : $"Discard failed: {result.Message}");
            await RefreshAsync(_projectRoot).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Stops tracking one file, leaving it on disk. Also confirmed, because it changes the index.</summary>
    public async Task RemoveFromIndexAsync(string fullPath)
    {
        if (IsBusy || !HasRepository)
        {
            return;
        }

        if (!await _confirm(
                "Remove from Git",
                $"Stop tracking {Path.GetFileName(fullPath)}?{Environment.NewLine}{Environment.NewLine}The file stays on disk; only the Git index changes, and the next commit records the removal.",
                "Remove from Git")
            .ConfigureAwait(true))
        {
            _report("Remove from Git cancelled.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _client.RemoveFromIndexAsync(RepositoryRoot, fullPath).ConfigureAwait(true);
            _report(result.Ok
                ? $"Removed {Path.GetFileName(fullPath)} from the Git index; the file is still on disk."
                : $"Remove from Git failed: {result.Message}");
            await RefreshAsync(_projectRoot).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Opens the committed version next to the working copy in the comparison window.</summary>
    public async Task CompareWithHeadAsync(string fullPath)
    {
        if (!HasRepository)
        {
            _report("Open a folder inside a Git repository first.");
            return;
        }

        var head = await _client.GetHeadContentAsync(RepositoryRoot, fullPath).ConfigureAwait(true);
        if (!head.Ok)
        {
            _report($"{Path.GetFileName(fullPath)} has no committed version to compare against yet.");
            return;
        }

        var temporary = Path.Combine(
            Path.GetTempPath(),
            $"polypane-head-{Guid.NewGuid():N}{Path.GetExtension(fullPath)}");
        try
        {
            await File.WriteAllTextAsync(temporary, head.Output).ConfigureAwait(true);
            await _compare(temporary, fullPath).ConfigureAwait(true);
        }
        catch (IOException exception)
        {
            _report($"The comparison could not be prepared: {exception.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public async Task ShowHistoryAsync(string fullPath)
    {
        if (!HasRepository)
        {
            return;
        }

        var entries = await _client.GetHistoryAsync(RepositoryRoot, fullPath).ConfigureAwait(true);
        await _showHistory(fullPath, entries).ConfigureAwait(true);
    }

    /// <summary>Persists the repository binding and the pre-commit check for this project.</summary>
    public Task BindRepositoryAsync(string? repositoryRoot) => SaveConfigAsync(repositoryRoot);

    /// <summary>Persists only the pre-commit switch, keeping whatever root is already configured.</summary>
    public Task SaveCheckSettingAsync() => SaveConfigAsync(_configuredRoot.Length == 0 ? null : _configuredRoot);

    private async Task SaveConfigAsync(string? repositoryRoot)
    {
        if (_projectRoot.Length == 0)
        {
            _report("Open a project folder before saving Git settings.");
            return;
        }

        var config = new GitRepositoryConfig
        {
            CheckTraceBeforeCommit = CheckTraceBeforeCommit
        }.WithRoot(_projectRoot, repositoryRoot);

        foreach (var problem in config.Validate())
        {
            _report(problem);
            return;
        }

        try
        {
            await GitRepositoryConfigStore.SaveAsync(_projectRoot, config).ConfigureAwait(true);
            _configuredRoot = config.RepositoryRoot;
            await RefreshAsync(_projectRoot).ConfigureAwait(true);
            _report("Git settings saved to .polypane/trace/git.json.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _report($"The Git settings could not be saved: {exception.Message}");
        }
    }

    public string ProjectRoot => _projectRoot;

    public string ConfigPath => _projectRoot.Length == 0
        ? string.Empty
        : GitRepositoryConfigStore.GetConfigPath(_projectRoot);

    /// <summary>Paths a caller may act on without asking git again: changed files of the current snapshot.</summary>
    public IReadOnlyList<string> ChangedPaths => Status?.Files.Select(file => file.Path).ToList() ?? [];
}

/// <summary>Rows for the history window; built once when the window opens.</summary>
public sealed class GitHistoryRowViewModel
{
    public GitHistoryRowViewModel(GitHistoryEntry entry)
    {
        Commit = entry.Commit;
        Author = entry.Author;
        Date = entry.Date;
        Subject = entry.Subject;
    }

    public string Commit { get; }
    public string Author { get; }
    public string Date { get; }
    public string Subject { get; }
}

public sealed partial class GitHistoryDialogViewModel : ObservableObject
{
    public GitHistoryDialogViewModel(string path, IReadOnlyList<GitHistoryEntry> entries)
    {
        Path = path;
        Rows = [.. entries.Select(entry => new GitHistoryRowViewModel(entry))];
        Summary = entries.Count == 0
            ? "No commits touch this file yet."
            : $"{entries.Count} commit(s) touch this file.";
    }

    public string Path { get; }
    public string Summary { get; }
    public ObservableCollection<GitHistoryRowViewModel> Rows { get; }
    public bool HasRows => Rows.Count > 0;
}
