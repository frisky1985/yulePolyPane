using System.Security.Cryptography;
using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Text helpers for editing a Markdown source in place. The file stays the only
/// source of truth: a draft is compared and written back byte-for-byte in the
/// newline style and byte-order mark the file already used.
/// </summary>
public static class TraceMarkdownDraft
{
    public const string LineFeed = "\n";
    public const string CarriageReturnLineFeed = "\r\n";

    public static string Normalize(string? text) =>
        (text ?? string.Empty)
        .Replace(CarriageReturnLineFeed, LineFeed, StringComparison.Ordinal)
        .Replace('\r', '\n');

    /// <summary>True when the draft differs from the file in any line.</summary>
    public static bool IsChanged(string? original, string? draft) =>
        !string.Equals(Normalize(original), Normalize(draft), StringComparison.Ordinal);

    public static string NewlineOf(string? text) =>
        text is not null && text.Contains(CarriageReturnLineFeed, StringComparison.Ordinal)
            ? CarriageReturnLineFeed
            : LineFeed;

    /// <summary>
    /// SHA-256 of the normalized text, used as the "has the file changed on disk"
    /// guard before a block edit is written back.
    /// </summary>
    public static string Fingerprint(string? text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(text))));

    /// <summary>Normalizes a draft and restores the file's newline style.</summary>
    public static string ApplyNewline(string? draft, string newline) =>
        newline == CarriageReturnLineFeed
            ? Normalize(draft).Replace(LineFeed, CarriageReturnLineFeed, StringComparison.Ordinal)
            : Normalize(draft);

    /// <summary>Lines for the read-only source view; a single trailing newline is dropped.</summary>
    public static IReadOnlyList<string> SplitLines(string? text)
    {
        var lines = Normalize(text).Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0)
        {
            return [.. lines[..^1]];
        }

        return lines;
    }
}
