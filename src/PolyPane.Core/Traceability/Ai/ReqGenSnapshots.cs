using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// The confirmed text, kept beside the record it belongs to.
///
/// The file name is derived from the <c>documentHash</c> the record already carries, so nothing in the
/// record has to change: a reader that knows the hash can find the snapshot, and a reader that does not
/// simply never looks. That is the whole reason this is a sidecar instead of a field — adding a field
/// would make older builds refuse to read records written by newer ones.
/// </summary>
public static class ReqGenSnapshots
{
    private const string Extension = ".md";
    private const int TokenLength = 16;

    /// <summary><c>.polypane/trace/reqgen/&lt;ID&gt;.&lt;hash16&gt;.md</c>.</summary>
    public static string PathOf(string projectRoot, string requirementId, string documentHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var id = TraceIdentity.Normalize(requirementId);
        var directory = Path.Combine(
            Path.GetFullPath(projectRoot),
            ".polypane",
            "trace",
            ReqGenStore.FolderName);
        return Path.Combine(directory, $"{id}.{Token(documentHash)}{Extension}");
    }

    public static string RelativePathOf(string projectRoot, string requirementId, string documentHash) =>
        Path.GetRelativePath(Path.GetFullPath(projectRoot), PathOf(projectRoot, requirementId, documentHash))
            .Replace('\\', '/');

    /// <summary>
    /// Writes the snapshot once per confirmed version. Returns the relative path, or empty when the
    /// hash is missing: an empty hash names no file and would collide with the next confirmation.
    /// </summary>
    public static string Save(string projectRoot, string requirementId, string documentHash, string markdown)
    {
        if (Token(documentHash).Length == 0 || markdown is null)
        {
            return string.Empty;
        }

        var path = PathOf(projectRoot, requirementId, documentHash);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                var bytes = ReqGenJson.Utf8.GetBytes(markdown);
                stream.Write(bytes, 0, bytes.Length);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another confirmation of the same version won the race; the content is identical.
            }
        }

        return RelativePathOf(projectRoot, requirementId, documentHash);
    }

    public static string? Read(string projectRoot, string requirementId, string documentHash)
    {
        var token = Token(documentHash);
        if (token.Length == 0)
        {
            return null;
        }

        var path = PathOf(projectRoot, requirementId, documentHash);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>
    /// What changed since the confirmed version. Null when no snapshot exists, which is the honest
    /// answer for records written before snapshots were kept — the caller falls back to the hash.
    /// </summary>
    public static TraceDocumentDiffResult? Compare(
        string projectRoot,
        string requirementId,
        string documentHash,
        string? currentMarkdown)
    {
        var snapshot = Read(projectRoot, requirementId, documentHash);
        if (snapshot is null)
        {
            return null;
        }

        return TraceDocumentDiff.Compare(
            RelativePathOf(projectRoot, requirementId, documentHash),
            snapshot,
            currentMarkdown ?? string.Empty);
    }

    /// <summary>A short, stable token: hashes carry a scheme prefix that has no place in a file name.</summary>
    internal static string Token(string documentHash)
    {
        var value = (documentHash ?? string.Empty).Trim();
        var separator = value.IndexOf(':');
        if (separator >= 0)
        {
            value = value[(separator + 1)..];
        }

        var builder = new StringBuilder(TokenLength);
        foreach (var character in value)
        {
            if (builder.Length == TokenLength)
            {
                break;
            }

            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.Length == TokenLength ? builder.ToString() : string.Empty;
    }
}
