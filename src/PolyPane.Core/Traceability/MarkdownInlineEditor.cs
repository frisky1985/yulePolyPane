namespace PolyPane.Core.Traceability;

/// <summary>Inline styles the block editor can toggle on a selection.</summary>
public enum MarkdownInlineStyle
{
    Bold,
    Italic,
    Strikethrough,
    Code
}

/// <summary>
/// The text after an inline edit plus the selection the editor should restore,
/// so typing continues where the user expects instead of at the end.
/// </summary>
public readonly record struct MarkdownSelection(string Text, int SelectionStart, int SelectionLength);

/// <summary>
/// Selection-aware Markdown inline formatting for the in-place block editor.
/// Pure string functions: the caller keeps the document in Markdown, so every
/// toolbar action is still an ordinary, diff-able source edit.
/// </summary>
public static class MarkdownInlineEditor
{
    public static string Markers(MarkdownInlineStyle style) => style switch
    {
        MarkdownInlineStyle.Bold => "**",
        MarkdownInlineStyle.Italic => "*",
        MarkdownInlineStyle.Strikethrough => "~~",
        MarkdownInlineStyle.Code => "`",
        _ => string.Empty
    };

    /// <summary>
    /// Wraps the selection in the style markers, or removes them when the
    /// selection is already styled. An empty selection expands to the word under
    /// the caret; with no word either, an empty marker pair is inserted.
    /// </summary>
    public static MarkdownSelection Toggle(
        string? text,
        int selectionStart,
        int selectionLength,
        MarkdownInlineStyle style)
    {
        var source = text ?? string.Empty;
        var (start, length) = Clamp(source, selectionStart, selectionLength);
        var marker = Markers(style);
        if (marker.Length == 0)
        {
            return new MarkdownSelection(source, start, length);
        }

        if (length == 0)
        {
            (start, length) = ExpandWord(source, start);
        }

        if (length == 0)
        {
            var pair = source[..start] + marker + marker + source[start..];
            return new MarkdownSelection(pair, start + marker.Length, 0);
        }

        var end = start + length;

        // The selection sits inside existing markers: **|text|** -> text.
        if (start >= marker.Length &&
            end + marker.Length <= source.Length &&
            Matches(source, start - marker.Length, marker) &&
            Matches(source, end, marker))
        {
            var unwrapped = source.Remove(end, marker.Length).Remove(start - marker.Length, marker.Length);
            return new MarkdownSelection(unwrapped, start - marker.Length, length);
        }

        // The selection includes the markers: |**text**| -> text.
        if (length >= marker.Length * 2 &&
            Matches(source, start, marker) &&
            Matches(source, end - marker.Length, marker) &&
            end - marker.Length > start + marker.Length)
        {
            var inner = source[(start + marker.Length)..(end - marker.Length)];
            var stripped = source.Remove(end - marker.Length, marker.Length).Remove(start, marker.Length);
            return new MarkdownSelection(stripped, start, inner.Length);
        }

        var wrapped = source[..start] + marker + source[start..end] + marker + source[end..];
        return new MarkdownSelection(wrapped, start + marker.Length, length);
    }

    /// <summary>True when the selection is already wrapped by the style markers.</summary>
    public static bool IsActive(
        string? text,
        int selectionStart,
        int selectionLength,
        MarkdownInlineStyle style)
    {
        var source = text ?? string.Empty;
        var (start, length) = Clamp(source, selectionStart, selectionLength);
        var marker = Markers(style);
        if (marker.Length == 0 || length == 0)
        {
            return false;
        }

        var end = start + length;
        if (start >= marker.Length && end + marker.Length <= source.Length &&
            Matches(source, start - marker.Length, marker) && Matches(source, end, marker))
        {
            return true;
        }

        return length >= marker.Length * 2 &&
               Matches(source, start, marker) &&
               Matches(source, end - marker.Length, marker);
    }

    /// <summary>
    /// Turns the selection into a link and selects the URL, so the next keystroke
    /// replaces the placeholder instead of appending to the label.
    /// </summary>
    public static MarkdownSelection InsertLink(
        string? text,
        int selectionStart,
        int selectionLength,
        string url = "https://")
    {
        var source = text ?? string.Empty;
        var (start, length) = Clamp(source, selectionStart, selectionLength);
        var label = length == 0 ? "text" : source.Substring(start, length);
        var link = $"[{label}]({url})";
        var updated = source[..start] + link + source[(start + length)..];
        var labelStart = start + 1;
        return length == 0
            ? new MarkdownSelection(updated, labelStart, label.Length)
            : new MarkdownSelection(updated, start + label.Length + 3, url.Length);
    }

    /// <summary>
    /// Inserts an image reference and selects its path, which is the part the
    /// author has to fill in (the block editor has no image picker yet).
    /// </summary>
    public static MarkdownSelection InsertImage(
        string? text,
        int selectionStart,
        int selectionLength,
        string path = "image.png")
    {
        var source = text ?? string.Empty;
        var (start, length) = Clamp(source, selectionStart, selectionLength);
        var alt = length == 0 ? "alt" : source.Substring(start, length);
        var image = $"![{alt}]({path})";
        var updated = source[..start] + image + source[(start + length)..];
        return new MarkdownSelection(updated, start + alt.Length + 4, path.Length);
    }

    private static (int Start, int Length) Clamp(string source, int start, int length)
    {
        var clampedStart = Math.Clamp(start, 0, source.Length);
        var clampedLength = Math.Clamp(length, 0, source.Length - clampedStart);
        return (clampedStart, clampedLength);
    }

    private static (int Start, int Length) ExpandWord(string source, int caret)
    {
        if (source.Length == 0)
        {
            return (caret, 0);
        }

        var start = caret;
        while (start > 0 && IsWordChar(source[start - 1]))
        {
            start--;
        }

        var end = caret;
        while (end < source.Length && IsWordChar(source[end]))
        {
            end++;
        }

        return (start, end - start);
    }

    private static bool IsWordChar(char value) =>
        char.IsLetterOrDigit(value) || value is '_' or '\'';

    private static bool Matches(string source, int index, string marker) =>
        index >= 0 &&
        index + marker.Length <= source.Length &&
        source.AsSpan(index, marker.Length).SequenceEqual(marker);
}
