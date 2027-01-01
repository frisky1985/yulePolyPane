using System.Diagnostics;
using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>Raw result of one <c>git</c> invocation. Callers decide which exit codes are faults.</summary>
public sealed record GitExecResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;

    /// <summary>The text worth showing a person: stderr first, because that is where git explains itself.</summary>
    public string Message => string.IsNullOrWhiteSpace(Error) ? Output.Trim() : Error.Trim();
}

/// <summary>How one path stands against HEAD, using the same letters <c>git status</c> prints.</summary>
public sealed record GitFileState(string Path, string Code, bool IsTracked, bool IsStaged)
{
    /// <summary>One-letter badge for a tree row: new, modified, deleted, renamed, conflicted.</summary>
    public string Badge => Code.Trim() switch
    {
        "??" => "?",
        "A" or "AM" or "AD" => "A",
        "M" or "MM" or "MD" => "M",
        "D" or "DM" => "D",
        "R" or "RM" => "R",
        "C" or "CM" => "C",
        "UU" or "AA" or "DD" or "AU" or "UA" or "DU" or "UD" => "!",
        _ => "·"
    };

    public string Describe => Code.Trim() switch
    {
        "??" => "Untracked",
        "A" or "AM" or "AD" => "Added",
        "M" or "MM" or "MD" => "Modified",
        "D" or "DM" => "Deleted",
        "R" or "RM" => "Renamed",
        "UU" or "AA" or "DD" or "AU" or "UA" or "DU" or "UD" => "Conflicted",
        _ => "Changed"
    };
}

/// <summary>One commit that touched a path.</summary>
public sealed record GitHistoryEntry(string Commit, string Author, string Date, string Subject);

/// <summary>
/// Everything the UI needs about the working tree in one snapshot. Read once, render many rows.
/// </summary>
public sealed record GitStatusSnapshot(
    string RepositoryRoot,
    string Branch,
    int Ahead,
    int Behind,
    IReadOnlyList<GitFileState> Files)
{
    private readonly Dictionary<string, GitFileState> _byPath =
        Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);

    public bool Detached => Branch.Length == 0;

    public string BranchText => Detached ? "(detached)" : Branch;

    public string TrackText => (Ahead, Behind) switch
    {
        (0, 0) => string.Empty,
        ( > 0, 0) => $" ↑{Ahead}",
        (0, > 0) => $" ↓{Behind}",
        _ => $" ↑{Ahead} ↓{Behind}"
    };

    public string Summary => Files.Count == 0
        ? $"{BranchText} · clean"
        : $"{BranchText}{TrackText} · {Files.Count} changed";

    public GitFileState? Find(string fullPath)
    {
        if (_byPath.TryGetValue(fullPath, out var direct))
        {
            return direct;
        }

        // The snapshot stores absolute paths; a caller holding a path with a different casing or a
        // trailing separator still means the same file.
        var trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return _byPath.GetValueOrDefault(trimmed);
    }

    public string BadgeFor(string fullPath) => Find(fullPath)?.Badge ?? string.Empty;
}

/// <summary>
/// Git operations behind the row menus, implemented by driving the <c>git</c> executable.
///
/// Why the CLI and not a library: the repository already verifies baselines through
/// <see cref="GitCliRevisionSource"/>, the maintainer's machine already has git configured (aliases,
/// hooks, credential helper, SSH agent), and a second implementation of git's semantics would drift
/// from the one the hooks run. Nothing here stores credentials: authentication is whatever git
/// itself resolves.
///
/// Every method takes the repository root and returns a result instead of throwing for expected
/// failures, because a rejected commit is a normal answer that has to reach the status bar.
/// </summary>
public sealed class GitClient
{
    private readonly string _executable;

    public GitClient(string executable = "git") => _executable = executable;

    /// <summary>The repository that contains <paramref name="path"/>, or null when there is none.</summary>
    public async Task<string?> DiscoverRootAsync(string path, CancellationToken cancellationToken = default) =>
        (await ProbeAsync(path, cancellationToken).ConfigureAwait(false)).Root;

    /// <summary>
    /// Discovery that keeps git's own wording. A refusal is then something the window can show
    /// ("dubious ownership", "not a git repository") instead of an empty panel with no explanation.
    /// </summary>
    public async Task<(string? Root, string Error)> ProbeAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (null, "No folder was given.");
        }

        var start = File.Exists(path) ? Path.GetDirectoryName(path) : path;
        if (string.IsNullOrWhiteSpace(start) || !Directory.Exists(start))
        {
            return (null, $"'{path}' does not exist.");
        }

        var result = await RunAsync(
            start,
            ["rev-parse", "--show-toplevel"],
            cancellationToken).ConfigureAwait(false);
        var root = result.Output.Trim();
        if (result.Ok && root.Length > 0)
        {
            return (Path.GetFullPath(root), string.Empty);
        }

        return (null, result.Message);
    }

    /// <summary>Creates a repository in <paramref name="folder"/>. Only the explicit UI action calls this.</summary>
    public async Task<GitExecResult> InitializeAsync(
        string folder,
        CancellationToken cancellationToken = default) =>
        await RunAsync(folder, ["init"], cancellationToken).ConfigureAwait(false);

    public async Task<GitStatusSnapshot?> GetStatusAsync(
        string repositoryRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        // core.quotePath=false keeps non-ASCII file names readable: the output is shown to people,
        // not parsed by something that expects C-style escaping.
        var result = await RunAsync(
            repositoryRoot,
            ["-c", "core.quotePath=false", "status", "--porcelain=v1", "--branch"],
            cancellationToken).ConfigureAwait(false);
        if (!result.Ok)
        {
            return null;
        }

        return ParseStatus(repositoryRoot, result.Output);
    }

    /// <summary>
    /// The committed text of a path. Returns a failed result for untracked files, which have no
    /// HEAD version to compare against — the caller turns that into an explanation, not an error.
    /// </summary>
    public async Task<GitExecResult> GetHeadContentAsync(
        string repositoryRoot,
        string fullPath,
        CancellationToken cancellationToken = default)
    {
        var relative = RelativePath(repositoryRoot, fullPath);
        if (relative is null)
        {
            return new GitExecResult(1, string.Empty, "The path is outside the repository.");
        }

        return await RunAsync(
            repositoryRoot,
            ["show", $"HEAD:{relative}"],
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GitHistoryEntry>> GetHistoryAsync(
        string repositoryRoot,
        string fullPath,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var relative = RelativePath(repositoryRoot, fullPath);
        if (relative is null)
        {
            return [];
        }

        // Unit separators keep the fields apart without depending on the configured date format.
        var result = await RunAsync(
            repositoryRoot,
            [
                "-c", "core.quotePath=false",
                "log",
                $"-n{Math.Clamp(limit, 1, 200)}",
                "--date=short",
                "--pretty=format:%h\u001f%an\u001f%ad\u001f%s",
                "--",
                relative
            ],
            cancellationToken).ConfigureAwait(false);
        if (!result.Ok || result.Output.Length == 0)
        {
            return [];
        }

        return ParseHistory(result.Output);
    }

    /// <summary>
    /// Commits exactly the given paths. Pass an empty list to commit the whole working tree.
    /// Paths are added first so a selected file that is still untracked is committed instead of
    /// silently skipped; the explicit paths on <c>commit</c> keep unselected staged work uncommitted.
    /// </summary>
    public async Task<GitExecResult> CommitAsync(
        string repositoryRoot,
        IReadOnlyList<string> fullPaths,
        string message,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message))
        {
            return new GitExecResult(1, string.Empty, "The commit message is empty.");
        }

        if (fullPaths.Count == 0)
        {
            var stageAll = await RunAsync(
                repositoryRoot,
                ["add", "--all"],
                cancellationToken).ConfigureAwait(false);
            if (!stageAll.Ok)
            {
                return stageAll;
            }

            return await RunAsync(
                repositoryRoot,
                ["commit", "-m", message],
                cancellationToken).ConfigureAwait(false);
        }

        var relatives = new List<string>();
        foreach (var path in fullPaths)
        {
            var relative = RelativePath(repositoryRoot, path);
            if (relative is null)
            {
                return new GitExecResult(1, string.Empty, $"'{path}' is outside the repository.");
            }

            relatives.Add(relative);
        }

        var add = await RunAsync(
            repositoryRoot,
            ["add", "--", .. relatives],
            cancellationToken).ConfigureAwait(false);
        if (!add.Ok)
        {
            return add;
        }

        return await RunAsync(
            repositoryRoot,
            ["commit", "-m", message, "--", .. relatives],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Throws away uncommitted edits, restoring the committed version. Not undoable.</summary>
    public async Task<GitExecResult> DiscardAsync(
        string repositoryRoot,
        IReadOnlyList<string> fullPaths,
        CancellationToken cancellationToken = default)
    {
        var relatives = new List<string>();
        foreach (var path in fullPaths)
        {
            if (RelativePath(repositoryRoot, path) is not { } relative)
            {
                return new GitExecResult(1, string.Empty, $"'{path}' is outside the repository.");
            }

            relatives.Add(relative);
        }

        return await RunAsync(
            repositoryRoot,
            ["restore", "--worktree", "--", .. relatives],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops tracking a path but leaves the file on disk.</summary>
    public async Task<GitExecResult> RemoveFromIndexAsync(
        string repositoryRoot,
        string fullPath,
        CancellationToken cancellationToken = default)
    {
        if (RelativePath(repositoryRoot, fullPath) is not { } relative)
        {
            return new GitExecResult(1, string.Empty, "The path is outside the repository.");
        }

        // A path that is already untracked cannot be removed from the index, and saying so is clearer
        // than letting git answer with its own phrasing.
        var tracked = await RunAsync(
            repositoryRoot,
            ["ls-files", "--error-unmatch", "--", relative],
            cancellationToken).ConfigureAwait(false);
        if (!tracked.Ok)
        {
            return new GitExecResult(1, string.Empty, $"{Path.GetFileName(fullPath)} is not tracked by Git.");
        }

        return await RunAsync(
            repositoryRoot,
            ["rm", "--cached", "--", relative],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Repository-relative path with forward slashes, or null when it is outside the root.</summary>
    public static string? RelativePath(string repositoryRoot, string fullPath)
    {
        var root = Path.GetFullPath(repositoryRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var target = Path.GetFullPath(fullPath);
        var relative = Path.GetRelativePath(root, target);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return null;
        }

        return relative.Replace('\\', '/');
    }

    private static GitStatusSnapshot ParseStatus(string repositoryRoot, string output)
    {
        var branch = string.Empty;
        var ahead = 0;
        var behind = 0;
        var files = new List<GitFileState>();

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                (branch, ahead, behind) = ParseBranch(line[3..]);
                continue;
            }

            if (line.Length < 4)
            {
                continue;
            }

            var code = line[..2];
            var path = line[3..].Trim();

            // A rename prints "old -> new"; the row that matters is the file that exists now.
            var arrow = path.LastIndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0)
            {
                path = path[(arrow + 4)..];
            }

            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            {
                path = path[1..^1];
            }

            files.Add(new GitFileState(
                Path.GetFullPath(Path.Combine(repositoryRoot, path)),
                code,
                IsTracked: code != "??",
                IsStaged: code[0] is not (' ' or '?')));
        }

        // One path can appear twice: "git rm --cached" prints the staged deletion and the file as
        // untracked. The row menu keys on the path, so the list has to hold it once.
        var unique = new Dictionary<string, GitFileState>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (unique.TryGetValue(file.Path, out var existing) && existing.Code != "??")
            {
                continue;
            }

            unique[file.Path] = file;
        }

        var ordered = unique.Values.ToList();
        ordered.Sort((left, right) => string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase));
        return new GitStatusSnapshot(repositoryRoot, branch, ahead, behind, ordered);
    }

    private static (string Branch, int Ahead, int Behind) ParseBranch(string header)
    {
        // "main...origin/main [ahead 2, behind 1]", "main", "HEAD (no branch)"
        var name = header;
        var bracket = name.IndexOf('[', StringComparison.Ordinal);
        var track = string.Empty;
        if (bracket >= 0)
        {
            track = name[bracket..];
            name = name[..bracket];
        }

        var dots = name.IndexOf("...", StringComparison.Ordinal);
        if (dots >= 0)
        {
            name = name[..dots];
        }

        name = name.Trim();
        if (name.StartsWith("No commits yet on ", StringComparison.Ordinal))
        {
            name = name["No commits yet on ".Length..].Trim();
        }

        if (name.StartsWith("HEAD", StringComparison.Ordinal))
        {
            name = string.Empty;
        }

        var ahead = CountOf(track, "ahead ");
        var behind = CountOf(track, "behind ");
        return (name, ahead, behind);
    }

    private static int CountOf(string text, string marker)
    {
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return 0;
        }

        var start = index + marker.Length;
        var end = start;
        while (end < text.Length && char.IsDigit(text[end]))
        {
            end++;
        }

        return end > start && int.TryParse(text[start..end], out var value) ? value : 0;
    }

    private static IReadOnlyList<GitHistoryEntry> ParseHistory(string output)
    {
        var entries = new List<GitHistoryEntry>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('\u001f');
            if (parts.Length < 4)
            {
                continue;
            }

            entries.Add(new GitHistoryEntry(parts[0], parts[1], parts[2], parts[3]));
        }

        return entries;
    }

    private async Task<GitExecResult> RunAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(Path.GetFullPath(workingDirectory));
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Long diffs and status lists must not deadlock on a full pipe, so both streams are read
        // while the process runs.
        Process process;
        try
        {
            process = Process.Start(startInfo)
                      ?? throw new InvalidOperationException("The 'git' executable could not be started.");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            return new GitExecResult(127, string.Empty, $"Git is not available: {exception.Message}");
        }

        using (process)
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new GitExecResult(
                process.ExitCode,
                await outputTask.ConfigureAwait(false),
                await errorTask.ConfigureAwait(false));
        }
    }
}
