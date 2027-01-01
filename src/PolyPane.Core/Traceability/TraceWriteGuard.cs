using System.Security.Cryptography;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Optimistic concurrency for the files PolyPane edits. There is no lock that can stop an outside
/// editor, so the write is guarded instead: the bytes must still be the ones that were read, or the
/// write is refused rather than silently winning the race.
/// </summary>
public static class TraceWriteGuard
{
    public static string HashBytes(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string HashFile(string path) =>
        File.Exists(path) ? HashBytes(File.ReadAllBytes(path)) : string.Empty;

    /// <summary>An empty expectation means the caller has nothing to protect.</summary>
    public static bool StillMatches(string path, string expectedHash) =>
        string.IsNullOrEmpty(expectedHash) ||
        string.Equals(HashFile(path), expectedHash, StringComparison.Ordinal);
}
