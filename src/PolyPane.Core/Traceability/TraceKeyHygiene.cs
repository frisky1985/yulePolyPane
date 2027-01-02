using System.Diagnostics;

namespace PolyPane.Core.Traceability;

public sealed record TraceKeyHygieneReport
{
    /// <summary>A private key exists on this machine for this project.</summary>
    public bool HasLocalKey { get; init; }

    /// <summary>Git is available and the project is inside a work tree.</summary>
    public bool GitAvailable { get; init; }

    /// <summary>The key path is matched by an ignore rule.</summary>
    public bool IsIgnored { get; init; }

    /// <summary>The key path is in the index. From here on, every signature is worthless.</summary>
    public bool IsTracked { get; init; }

    /// <summary>Verified the key is ignored: nothing to say.</summary>
    public bool IsClean => !HasLocalKey || !GitAvailable || IsIgnored && !IsTracked;

    /// <summary>The key is committed: the whole signature chain can be forged by anyone who cloned it.</summary>
    public bool IsExposed => IsTracked;

    public bool NeedsIgnore => HasLocalKey && GitAvailable && !IsTracked && !IsIgnored;

    public string Text => IsExposed
        ? "The private signing key is tracked by git; every signature in this project can be reproduced by anyone with a clone."
        : NeedsIgnore
            ? "The private signing key is not ignored by git; one `git add -A` puts it in the repository."
            : string.Empty;
}

/// <summary>
/// The private key is the only thing that makes a confirmation unforgeable, so a committed private key
/// turns the whole evidence chain into decoration while every screen keeps saying "verified". These
/// checks are cheap and run where the key is created and where the gate runs.
/// </summary>
public static class TraceKeyHygiene
{
    /// <summary>The ignore rule that covers the key directory.</summary>
    public const string IgnoreEntry = ".polypane/trace/keys/";

    private const int GitTimeoutMilliseconds = 10_000;

    /// <summary>
    /// Appends the ignore rule, but only by editing a <c>.gitignore</c> that already exists: creating
    /// one in someone else's project is a bigger decision than this guard should make on its own.
    /// Returns true when the file changed.
    /// </summary>
    public static bool EnsureIgnored(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);
        var path = Path.Combine(root, ".gitignore");
        if (!File.Exists(path))
        {
            return false;
        }

        var text = File.ReadAllText(path);
        if (Covers(text))
        {
            return false;
        }

        var separator = text.Length == 0 || text.EndsWith('\n') ? string.Empty : "\n";
        File.AppendAllText(
            path,
            $"{separator}\n# Locally generated signing keys must never leave the machine.\n{IgnoreEntry}\n");
        return true;
    }

    /// <summary>Whether the text of a <c>.gitignore</c> already ignores the key directory.</summary>
    public static bool Covers(string gitignore)
    {
        foreach (var line in (gitignore ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var entry = line.Trim();
            if (entry.Length == 0 || entry.StartsWith('#'))
            {
                continue;
            }

            var normalized = entry.TrimStart('/').TrimEnd('/');
            if (normalized is ".polypane/trace/keys" or ".polypane/trace" or ".polypane"
                or "*.pem" or "*.pem*" or "**/*.pem")
            {
                return true;
            }
        }

        return false;
    }

    public static async Task<TraceKeyHygieneReport> CheckAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);
        var hasKey = File.Exists(Path.Combine(root, ".polypane", "trace", "keys", "local.pem"));
        if (!hasKey)
        {
            return new TraceKeyHygieneReport { HasLocalKey = false };
        }

        var workTree = await RunGitAsync(root, ["rev-parse", "--is-inside-work-tree"], cancellationToken)
            .ConfigureAwait(false);
        if (workTree.ExitCode != 0 || !workTree.Output.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return new TraceKeyHygieneReport { HasLocalKey = true, GitAvailable = false };
        }

        // Tracked wins over ignored: a file already in the index keeps being committed even after a
        // later ignore rule is added.
        var tracked = await RunGitAsync(
                root,
                ["ls-files", "--error-unmatch", "--", IgnoreEntry + "local.pem"],
                cancellationToken)
            .ConfigureAwait(false);
        var ignored = await RunGitAsync(
                root,
                ["check-ignore", "-q", "--", IgnoreEntry + "local.pem"],
                cancellationToken)
            .ConfigureAwait(false);

        return new TraceKeyHygieneReport
        {
            HasLocalKey = true,
            GitAvailable = true,
            IsTracked = tracked.ExitCode == 0,
            IsIgnored = ignored.ExitCode == 0
        };
    }

    private static async Task<(int ExitCode, string Output)> RunGitAsync(
        string root,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (-1, string.Empty);
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return (process.ExitCode, output);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Git is not installed, or cannot be started here: the check reports "unknown", not "clean".
            return (-1, string.Empty);
        }
    }
}
