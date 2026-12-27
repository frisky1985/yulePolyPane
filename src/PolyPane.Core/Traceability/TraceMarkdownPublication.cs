using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace PolyPane.Core.Traceability;

public enum TraceMarkdownBlockKind
{
    Heading,
    Paragraph,
    List,
    Table,
    Code,
    Quote,
    Image
}

public sealed record TracePublicationImage
{
    public required string Reference { get; init; }
    public required string AltText { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public byte[] Content { get; init; } = [];
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public bool HasContent => Content.Length > 0;
}

public sealed record TraceMarkdownBlock
{
    public required TraceMarkdownBlockKind Kind { get; init; }
    public string Text { get; init; } = string.Empty;
    public int Level { get; init; }
    public string Language { get; init; } = string.Empty;
    public bool Ordered { get; init; }
    public IReadOnlyList<string> Items { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
    public bool HasHeader { get; init; }
    public TracePublicationImage? Image { get; init; }
}

public static class TraceMarkdownPublication
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .Build();

    public static IReadOnlyList<TraceMarkdownBlock> Parse(
        string markdown,
        string relativePath,
        string projectRoot)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var document = Markdown.Parse(markdown, Pipeline);
        var blocks = new List<TraceMarkdownBlock>();
        AddBlocks(document, relativePath, projectRoot, blocks);
        return blocks;
    }

    internal static TracePublicationImage LoadImage(
        string reference,
        string altText,
        string relativePath,
        string projectRoot)
    {
        var url = reference.Trim();
        var alt = string.IsNullOrWhiteSpace(altText) ? "Figure" : altText.Trim();
        if (url.Length == 0 ||
            (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
             (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) ||
            string.IsNullOrWhiteSpace(projectRoot))
        {
            return new TracePublicationImage { Reference = url, AltText = alt };
        }

        var clean = url.Split('#')[0].Split('?')[0];
        var sourceDirectory = Path.GetDirectoryName(relativePath.Replace('/', Path.DirectorySeparatorChar)) ?? string.Empty;
        var root = Path.GetFullPath(projectRoot);
        var fullPath = Path.GetFullPath(Path.Combine(root, sourceDirectory, clean));
        if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !File.Exists(fullPath))
        {
            return new TracePublicationImage { Reference = url, AltText = alt };
        }

        var mediaType = Path.GetExtension(fullPath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => string.Empty
        };
        if (mediaType.Length == 0)
        {
            return new TracePublicationImage { Reference = url, AltText = alt };
        }

        var bytes = File.ReadAllBytes(fullPath);
        var (width, height) = ReadImageSize(bytes, mediaType);
        return new TracePublicationImage
        {
            Reference = Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/'),
            AltText = alt,
            MediaType = mediaType,
            Content = bytes,
            PixelWidth = width,
            PixelHeight = height
        };
    }

    private static void AddBlocks(
        IEnumerable<Block> source,
        string relativePath,
        string projectRoot,
        List<TraceMarkdownBlock> target)
    {
        foreach (var block in source)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    target.Add(new TraceMarkdownBlock
                    {
                        Kind = TraceMarkdownBlockKind.Heading,
                        Level = heading.Level,
                        Text = InlineText(heading.Inline)
                    });
                    break;
                case ParagraphBlock paragraph:
                    AddParagraph(paragraph, relativePath, projectRoot, target);
                    break;
                case ListBlock list:
                    target.Add(new TraceMarkdownBlock
                    {
                        Kind = TraceMarkdownBlockKind.List,
                        Ordered = list.IsOrdered,
                        Items = list.Select(item => FlattenBlocks(((ListItemBlock)item).ToList())).ToList()
                    });
                    break;
                case Table table:
                    AddTable(table, target);
                    break;
                case FencedCodeBlock fenced when IsManagedBlock(fenced.Info):
                    break;
                case FencedCodeBlock fenced:
                    target.Add(CodeBlock(fenced.Lines.ToString(), fenced.Info ?? string.Empty));
                    break;
                case CodeBlock code:
                    target.Add(CodeBlock(code.Lines.ToString(), string.Empty));
                    break;
                case QuoteBlock quote:
                    target.Add(new TraceMarkdownBlock
                    {
                        Kind = TraceMarkdownBlockKind.Quote,
                        Text = FlattenBlocks(quote.ToList())
                    });
                    break;
            }
        }
    }

    private static void AddParagraph(
        ParagraphBlock paragraph,
        string relativePath,
        string projectRoot,
        List<TraceMarkdownBlock> target)
    {
        var text = InlineText(paragraph.Inline);
        if (text.Length > 0)
        {
            target.Add(new TraceMarkdownBlock
            {
                Kind = TraceMarkdownBlockKind.Paragraph,
                Text = text
            });
        }

        if (paragraph.Inline is null)
        {
            return;
        }

        foreach (var image in EnumerateInlines(paragraph.Inline).OfType<LinkInline>().Where(link => link.IsImage))
        {
            target.Add(new TraceMarkdownBlock
            {
                Kind = TraceMarkdownBlockKind.Image,
                Image = LoadImage(image.Url ?? string.Empty, InlineText(image.FirstChild), relativePath, projectRoot)
            });
        }
    }

    private static void AddTable(Table table, List<TraceMarkdownBlock> target)
    {
        var rows = table
            .OfType<TableRow>()
            .Select(row => (IReadOnlyList<string>)row
                .OfType<TableCell>()
                .Select(cell => FlattenBlocks(cell.ToList()))
                .ToList())
            .ToList();
        target.Add(new TraceMarkdownBlock
        {
            Kind = TraceMarkdownBlockKind.Table,
            Rows = rows,
            HasHeader = table.OfType<TableRow>().FirstOrDefault()?.IsHeader ?? false
        });
    }

    private static TraceMarkdownBlock CodeBlock(string text, string language) => new()
    {
        Kind = TraceMarkdownBlockKind.Code,
        Text = text.TrimEnd('\r', '\n'),
        Language = language
    };

    private static bool IsManagedBlock(string? info) =>
        string.Equals(info?.Trim(), "polypane", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(info?.Trim(), "polypane-doc", StringComparison.OrdinalIgnoreCase);

    private static string FlattenBlocks(IEnumerable<Block> blocks)
    {
        var parts = new List<string>();
        foreach (var block in blocks)
        {
            var text = block switch
            {
                HeadingBlock heading => InlineText(heading.Inline),
                ParagraphBlock paragraph => InlineText(paragraph.Inline),
                ListBlock list => string.Join("; ", list.Select(item => FlattenBlocks(((ListItemBlock)item).ToList()))),
                QuoteBlock quote => FlattenBlocks(quote.ToList()),
                CodeBlock code => code.Lines.ToString().Trim(),
                _ => string.Empty
            };
            if (text.Length > 0)
            {
                parts.Add(text);
            }
        }

        return string.Join(" / ", parts);
    }

    private static string InlineText(Inline? inline)
    {
        if (inline is null)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        AppendInline(text, inline);
        return text.ToString().Trim();
    }

    private static void AppendInline(StringBuilder text, Inline? inline)
    {
        for (var current = inline; current is not null; current = current.NextSibling)
        {
            switch (current)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
                case HtmlInline html:
                    text.Append(html.Tag);
                    break;
                case HtmlEntityInline entity:
                    text.Append(entity.Transcoded.ToString());
                    break;
                case LineBreakInline:
                    text.Append(' ');
                    break;
                case LinkInline { IsImage: true }:
                    break;
                case AutolinkInline autolink:
                    text.Append(autolink.Url);
                    break;
                case ContainerInline container:
                    AppendInline(text, container.FirstChild);
                    break;
            }
        }
    }

    private static IEnumerable<Inline> EnumerateInlines(Inline? inline)
    {
        for (var current = inline; current is not null; current = current.NextSibling)
        {
            yield return current;
            if (current is ContainerInline container)
            {
                foreach (var child in EnumerateInlines(container.FirstChild))
                {
                    yield return child;
                }
            }
        }
    }

    private static (int Width, int Height) ReadImageSize(byte[] bytes, string mediaType)
    {
        if (mediaType == "image/png" && bytes.Length >= 24)
        {
            return (ReadBigEndian(bytes, 16), ReadBigEndian(bytes, 20));
        }

        if (mediaType == "image/jpeg")
        {
            var index = 2;
            while (index + 9 < bytes.Length)
            {
                if (bytes[index] != 0xFF)
                {
                    index++;
                    continue;
                }

                var marker = bytes[index + 1];
                if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
                {
                    return (
                        (bytes[index + 7] << 8) | bytes[index + 8],
                        (bytes[index + 5] << 8) | bytes[index + 6]);
                }

                var length = (bytes[index + 2] << 8) | bytes[index + 3];
                index += Math.Max(2, length + 2);
            }
        }

        return (0, 0);
    }

    private static int ReadBigEndian(byte[] bytes, int offset) =>
        (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
}
