using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Project-level Git binding: which repository the row menus act on, and whether a commit is
/// allowed to land while the trace baseline disagrees with the working tree.
///
/// Deliberately no remote URL and no credentials: PolyPane runs the maintainer's own <c>git</c>,
/// so authentication stays where it already is (credential helper, SSH agent). Writing a token here
/// would put a secret inside the project folder and make the tool responsible for it.
/// </summary>
public sealed record GitRepositoryConfig
{
    /// <summary>
    /// Repository root, relative to the project when it sits inside it, otherwise absolute. Empty
    /// means "detect from the scanned folder", which is what almost every project wants.
    /// </summary>
    public string RepositoryRoot { get; init; } = string.Empty;

    /// <summary>
    /// Refuse a commit when the trace gate reports a broken chain. On by default: the whole point of
    /// keeping the graph next to the code is that a commit cannot quietly contradict it.
    /// </summary>
    public bool CheckTraceBeforeCommit { get; init; } = true;

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (RepositoryRoot.Length > 0 && !Path.IsPathRooted(RepositoryRoot) &&
            RepositoryRoot.Contains("..", StringComparison.Ordinal))
        {
            problems.Add($"The repository root '{RepositoryRoot}' must not climb out of the project.");
        }

        return problems;
    }

    /// <summary>Absolute repository root for this project, or null when nothing is configured.</summary>
    public string? ResolveRoot(string projectRoot) => RepositoryRoot.Length == 0
        ? null
        : Path.IsPathRooted(RepositoryRoot)
            ? Path.GetFullPath(RepositoryRoot)
            : Path.GetFullPath(Path.Combine(projectRoot, RepositoryRoot));

    /// <summary>Stores the root relative to the project when possible, so the config survives a move.</summary>
    public GitRepositoryConfig WithRoot(string projectRoot, string? repositoryRoot)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return this with { RepositoryRoot = string.Empty };
        }

        var absolute = Path.GetFullPath(repositoryRoot);
        var relative = Path.GetRelativePath(Path.GetFullPath(projectRoot), absolute);
        var inside = !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
        return this with { RepositoryRoot = inside ? relative.Replace('\\', '/') : absolute };
    }
}

public static class GitRepositoryConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string GetConfigPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        "git.json");

    /// <summary>A missing file is not an error: every project starts with the default settings.</summary>
    public static async Task<GitRepositoryConfig> LoadAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var path = GetConfigPath(projectRoot);
        if (!File.Exists(path))
        {
            return new GitRepositoryConfig();
        }

        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<GitRepositoryConfig>(json, SerializerOptions)
               ?? throw new JsonException("The Git config contains null instead of an object.");
    }

    public static async Task SaveAsync(
        string projectRoot,
        GitRepositoryConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var path = GetConfigPath(projectRoot);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"git.json.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(config, SerializerOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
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
