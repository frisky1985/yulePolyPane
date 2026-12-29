using Markdig;
using Markdig.Syntax;

namespace PolyPane.Core.Traceability;

/// <summary>
/// A prose block that the rendered document can edit in place. Offsets refer to
/// the normalized (LF) Markdown, so replacing the range leaves every other byte
/// of the file untouched.
/// </summary>
public sealed record MarkdownBlock(int Start, int Length, int StartLine, string Kind, string Text);

/// <summary>One line of a block-level diff shown before a block edit is saved.</summary>
public sealed record MarkdownDiffLine(MarkdownDiffLineKind Kind, string Text)
{
    public string Prefix => Kind switch
    {
        MarkdownDiffLineKind.Added => "+",
        MarkdownDiffLineKind.Removed => "-",
        _ => " "
    };
}

public enum MarkdownDiffLineKind
{
    Context,
    Added,
    Removed
}

/// <summary>One ATX heading, used by the module outline.</summary>
public sealed record MarkdownHeading(int Line, int Level, string Text);

/// <summary>
/// Maps rendered prose blocks back to their exact source range and replaces only
/// that range. Editing never rewrites fences, tables, attributes or neighbouring
/// blocks, and a block whose text already changed is rejected instead of guessed.
/// </summary>
public static class MarkdownBlockEditor
{
    private const int MaxDiffLines = 400;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .Build();

    /// <summary>Editable prose blocks of the document, in source order.</summary>
    public static IReadOnlyList<MarkdownBlock> ReadBlocks(string? markdown)
    {
        var text = TraceMarkdownDraft.Normalize(markdown);
        if (text.Length == 0)
        {
            return [];
        }

        var document = Markdig.Markdown.Parse(text, Pipeline);
        var blocks = new List<MarkdownBlock>();
        Collect(document, text, "paragraph", blocks);
        return blocks;
    }

    /// <summary>Top-level ATX headings in source order, without the marker characters.</summary>
    public static IReadOnlyList<MarkdownHeading> ReadHeadings(string? markdown)
    {
        var text = TraceMarkdownDraft.Normalize(markdown);
        if (text.Length == 0)
        {
            return [];
        }

        var document = Markdig.Markdown.Parse(text, Pipeline);
        return
        [
            .. document
                .OfType<HeadingBlock>()
                .Where(heading => IsAtxHeading(text, heading))
                .Select(heading => new MarkdownHeading(
                    heading.Line + 1,
                    heading.Level,
                    HeadingText(text, heading)))
                .Where(heading => heading.Text.Length > 0)
        ];
    }

    private static string HeadingText(string source, HeadingBlock heading)
    {
        var span = heading.Span;
        if (span.Start < 0 || span.End < span.Start || span.End >= source.Length)
        {
            return string.Empty;
        }

        return source
            .Substring(span.Start, span.End - span.Start + 1)
            .TrimStart('#')
            .Trim()
            .TrimEnd('#')
            .Trim();
    }

    /// <summary>
    /// Replaces exactly one block. The block text must still match the source,
    /// otherwise the caller has a stale rendering and has to reload first.
    /// </summary>
    public static string ReplaceBlock(string markdown, MarkdownBlock block, string? text)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(block);

        var source = TraceMarkdownDraft.Normalize(markdown);
        if (block.Start < 0 || block.Length <= 0 || block.Start + block.Length > source.Length)
        {
            throw new InvalidOperationException("The block no longer matches the document; reload it first.");
        }

        if (!string.Equals(source.Substring(block.Start, block.Length), block.Text, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The block changed since it was rendered; reload the document.");
        }

        var replacement = TraceMarkdownDraft.Normalize(text);
        if (string.IsNullOrWhiteSpace(replacement))
        {
            throw new InvalidOperationException("An edited block cannot be empty.");
        }

        return string.Concat(
            source.AsSpan(0, block.Start),
            replacement,
            source.AsSpan(block.Start + block.Length));
    }

    /// <summary>Line diff used by the inline editor preview.</summary>
    public static IReadOnlyList<MarkdownDiffLine> Diff(string? original, string? updated)
    {
        var left = TraceMarkdownDraft.SplitLines(original);
        var right = TraceMarkdownDraft.SplitLines(updated);
        if (left.Count > MaxDiffLines || right.Count > MaxDiffLines)
        {
            return [.. left.Select(line => new MarkdownDiffLine(MarkdownDiffLineKind.Removed, line)),
                .. right.Select(line => new MarkdownDiffLine(MarkdownDiffLineKind.Added, line))];
        }

        var length = new int[left.Count + 1, right.Count + 1];
        for (var i = left.Count - 1; i >= 0; i--)
        {
            for (var j = right.Count - 1; j >= 0; j--)
            {
                length[i, j] = string.Equals(left[i], right[j], StringComparison.Ordinal)
                    ? length[i + 1, j + 1] + 1
                    : Math.Max(length[i + 1, j], length[i, j + 1]);
            }
        }

        var diff = new List<MarkdownDiffLine>();
        var x = 0;
        var y = 0;
        while (x < left.Count && y < right.Count)
        {
            if (string.Equals(left[x], right[y], StringComparison.Ordinal))
            {
                diff.Add(new MarkdownDiffLine(MarkdownDiffLineKind.Context, left[x]));
                x++;
                y++;
            }
            else if (length[x + 1, y] >= length[x, y + 1])
            {
                diff.Add(new MarkdownDiffLine(MarkdownDiffLineKind.Removed, left[x]));
                x++;
            }
            else
            {
                diff.Add(new MarkdownDiffLine(MarkdownDiffLineKind.Added, right[y]));
                y++;
            }
        }

        while (x < left.Count)
        {
            diff.Add(new MarkdownDiffLine(MarkdownDiffLineKind.Removed, left[x++]));
        }

        while (y < right.Count)
        {
            diff.Add(new MarkdownDiffLine(MarkdownDiffLineKind.Added, right[y++]));
        }

        return diff;
    }

    private static void Collect(ContainerBlock container, string source, string kind, List<MarkdownBlock> blocks)
    {
        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock heading when IsAtxHeading(source, heading):
                    Add(source, heading, "heading", blocks);
                    break;
                case ParagraphBlock paragraph:
                    Add(source, paragraph, kind, blocks);
                    break;
                case ListBlock list:
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        Collect(item, source, "list", blocks);
                    }

                    break;
                case QuoteBlock quote:
                    Collect(quote, source, "quote", blocks);
                    break;
            }
        }
    }

    /// <summary>Setext headings hide their underline in the span; editing them is unsafe.</summary>
    private static bool IsAtxHeading(string source, HeadingBlock heading) =>
        heading.Span.Start >= 0 &&
        heading.Span.Start < source.Length &&
        source[heading.Span.Start] == '#';

    private static void Add(string source, LeafBlock block, string kind, List<MarkdownBlock> blocks)
    {
        var span = block.Span;
        if (span.Start < 0 || span.End < span.Start || span.End >= source.Length)
        {
            return;
        }

        var text = source.Substring(span.Start, span.End - span.Start + 1);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        blocks.Add(new MarkdownBlock(span.Start, text.Length, block.Line + 1, kind, text));
    }
}
