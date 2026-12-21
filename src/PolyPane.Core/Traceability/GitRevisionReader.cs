using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

internal static partial class GitRevisionReader
{
    public static string? TryGetHeadSha(string path)
    {
        var gitDirectory = FindGitDirectory(path);
        if (gitDirectory is null)
        {
            return null;
        }

        try
        {
            var headPath = Path.Combine(gitDirectory, "HEAD");
            if (!File.Exists(headPath))
            {
                return null;
            }

            var head = File.ReadAllText(headPath).Trim();
            var match = HeadReferenceRegex().Match(head);
            if (!match.Success)
            {
                return IsSha(head) ? head : null;
            }

            var reference = match.Groups["ref"].Value;
            var referencePath = Path.Combine(gitDirectory, reference.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(referencePath))
            {
                var sha = File.ReadAllText(referencePath).Trim();
                return IsSha(sha) ? sha : null;
            }

            var packedRefsPath = Path.Combine(gitDirectory, "packed-refs");
            if (!File.Exists(packedRefsPath))
            {
                return null;
            }

            foreach (var line in File.ReadLines(packedRefsPath))
            {
                if (line.StartsWith('#') || line.StartsWith('^'))
                {
                    continue;
                }

                var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && string.Equals(parts[1], reference, StringComparison.Ordinal))
                {
                    return IsSha(parts[0]) ? parts[0] : null;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string? FindGitDirectory(string path)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(path));
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            if (File.Exists(candidate))
            {
                try
                {
                    var content = File.ReadAllText(candidate).Trim();
                    var prefix = "gitdir:";
                    if (content.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var target = content[prefix.Length..].Trim();
                        return Path.GetFullPath(target, directory.FullName);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static bool IsSha(string value) => ShaRegex().IsMatch(value);

    [GeneratedRegex(@"^ref:\s*(?<ref>\S+)$")]
    private static partial Regex HeadReferenceRegex();

    [GeneratedRegex("^[0-9a-fA-F]{40,64}$")]
    private static partial Regex ShaRegex();
}
