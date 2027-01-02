using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Evidence files are appended to, rewritten and merged by tools other than PolyPane. Git's default
/// three-way merge is line based, so two branches that each added an entry can be combined into a file
/// that parses but says something nobody wrote. Marking these paths as binary makes Git stop and ask.
/// </summary>
public static class TraceGitAttributes
{
    public const string Marker = "# PolyPane evidence: never let Git merge these line by line.";

    /// <summary>Paths that must never be auto-merged.</summary>
    public static IReadOnlyList<string> Entries { get; } =
    [
        ".polypane/trace/audit/** -text -diff merge=binary",
        ".polypane/trace/reqgen/** -text -diff merge=binary",
        ".polypane/trace/approvals/** -text -diff merge=binary",
        ".polypane/trace/anchors/** -text -diff merge=binary"
    ];

    /// <summary>
    /// Writes the rules into the project's <c>.gitattributes</c>. Nothing is created when the project
    /// has neither a <c>.git</c> folder nor an existing attributes file: that is not a Git repository
    /// PolyPane should be editing. Returns the path it wrote, or null when there was nothing to do.
    /// </summary>
    public static string? EnsureMergeGuard(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);
        var path = Path.Combine(root, ".gitattributes");
        var hasRepository = Directory.Exists(Path.Combine(root, ".git"));
        if (!File.Exists(path) && !hasRepository)
        {
            return null;
        }

        var existing = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        if (Covers(existing))
        {
            return null;
        }

        var builder = new StringBuilder(existing);
        if (existing.Length > 0 && !existing.EndsWith('\n'))
        {
            builder.Append('\n');
        }

        if (existing.Length > 0)
        {
            builder.Append('\n');
        }

        builder.Append(Marker).Append('\n');
        foreach (var entry in Entries)
        {
            builder.Append(entry).Append('\n');
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>True when every rule is already present and not commented out.</summary>
    public static bool Covers(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);
        return Entries.All(lines.Contains);
    }
}

/// <summary>
/// Optional project setting for how long a writer waits for the project lock. Raising it helps on slow
/// shared folders; the default stays short so a stuck writer is reported instead of hidden.
/// </summary>
public sealed record TraceProjectLockSettings
{
    public const int DefaultWaitMilliseconds = 1500;
    public const string FileName = "lock.json";

    public int WaitMilliseconds { get; init; } = DefaultWaitMilliseconds;

    public static TimeSpan Read(string projectRoot)
    {
        var path = Path.Combine(TraceProjectLock.DirectoryOf(projectRoot), FileName);
        if (!File.Exists(path))
        {
            return TimeSpan.FromMilliseconds(DefaultWaitMilliseconds);
        }

        try
        {
            var settings = JsonSerializer.Deserialize<TraceProjectLockSettings>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            var wait = settings?.WaitMilliseconds ?? DefaultWaitMilliseconds;
            return TimeSpan.FromMilliseconds(Math.Clamp(wait, 0, 120_000));
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken setting must not stop the write; fall back to the default and move on.
            return TimeSpan.FromMilliseconds(DefaultWaitMilliseconds);
        }
    }
}
