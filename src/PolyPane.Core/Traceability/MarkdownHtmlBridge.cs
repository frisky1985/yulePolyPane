using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Inline-level bridge between the Markdown stored in a prose block and the HTML
/// the WebView editor shows. Only the inline subset the editor can produce is
/// modelled - emphasis, strike, code, links, images and hard breaks - so a save
/// can never invent block structure the Markdown source does not already have.
/// </summary>
public static class MarkdownHtmlBridge
{
    private const string StrongKind = "strong";
    private const string EmphasisKind = "em";
    private const string StrikeKind = "strike";
    private const string CodeKind = "code";

    private static readonly char[] EscapableMarkers = ['\\', '`', '*', '_', '~', '[', ']', '#', '-', '+', '!'];

    /// <summary>
    /// Renders one block body as HTML. <paramref name="resolveImage"/> may return a
    /// replacement source (for example an inline data URI) while the original path
    /// is kept on <c>data-src</c> so a save still writes the file path.
    /// </summary>
    public static string ToHtml(string? markdown, Func<string, string?>? resolveImage = null) =>
        SerializeHtml(ParseMarkdown(markdown ?? string.Empty), resolveImage);

    /// <summary>Turns the HTML sent back by the editor into inline Markdown.</summary>
    public static string ToMarkdown(string? html) => SerializeMarkdown(ParseHtml(html ?? string.Empty)).Trim();

    public static string EscapeHtml(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length + 8);
        foreach (var value in text)
        {
            switch (value)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                default:
                    builder.Append(value);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>Escapes the characters Markdown would otherwise read as inline syntax.</summary>
    public static string EscapeMarkdownText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length + 8);
        for (var index = 0; index < text.Length; index++)
        {
            var value = text[index];
            switch (value)
            {
                case '\\':
                case '`':
                case '*':
                case '~':
                    builder.Append('\\').Append(value);
                    break;
                case '_':
                    // Intraword underscores are literal in CommonMark; escaping them
                    // would turn every identifier into an escaped one.
                    var intraword = index > 0 &&
                                    index + 1 < text.Length &&
                                    char.IsLetterOrDigit(text[index - 1]) &&
                                    char.IsLetterOrDigit(text[index + 1]);
                    if (!intraword)
                    {
                        builder.Append('\\');
                    }

                    builder.Append(value);
                    break;
                default:
                    builder.Append(value);
                    break;
            }
        }

        return builder.ToString();
    }

    private static bool IsEscapable(char value) => Array.IndexOf(EscapableMarkers, value) >= 0;

    /// <summary>Underscores inside a word are literal in CommonMark, so they never open emphasis.</summary>
    private static bool CanStartEmphasis(string text, int index, char marker) =>
        marker != '_' ||
        index == 0 ||
        !char.IsLetterOrDigit(text[index - 1]);

    private static List<Node> ParseMarkdown(string text)
    {
        var nodes = new List<Node>();
        var buffer = new StringBuilder();
        var index = 0;

        void Flush()
        {
            if (buffer.Length == 0)
            {
                return;
            }

            nodes.Add(new TextNode(buffer.ToString()));
            buffer.Clear();
        }

        while (index < text.Length)
        {
            var current = text[index];

            if (current == '\\' && index + 1 < text.Length && IsEscapable(text[index + 1]))
            {
                buffer.Append(text[index + 1]);
                index += 2;
                continue;
            }

            if (current == '`')
            {
                var close = text.IndexOf('`', index + 1);
                if (close > index + 1)
                {
                    Flush();
                    nodes.Add(new SpanNode(CodeKind, [new TextNode(text[(index + 1)..close])]));
                    index = close + 1;
                    continue;
                }
            }

            if (current == '!' &&
                index + 1 < text.Length &&
                text[index + 1] == '[' &&
                TryParseImage(text, index, out var image, out var imageEnd))
            {
                Flush();
                nodes.Add(image);
                index = imageEnd;
                continue;
            }

            if (current == '[' && TryParseLink(text, index, out var link, out var linkEnd))
            {
                Flush();
                nodes.Add(link);
                index = linkEnd;
                continue;
            }

            if (current == '*' &&
                index + 1 < text.Length &&
                text[index + 1] == '*' &&
                TryParseSpan(text, index, "**", StrongKind, out var strong, out var strongEnd))
            {
                Flush();
                nodes.Add(strong);
                index = strongEnd;
                continue;
            }

            if (current == '~' &&
                index + 1 < text.Length &&
                text[index + 1] == '~' &&
                TryParseSpan(text, index, "~~", StrikeKind, out var strike, out var strikeEnd))
            {
                Flush();
                nodes.Add(strike);
                index = strikeEnd;
                continue;
            }

            if ((current == '*' || current == '_') &&
                CanStartEmphasis(text, index, current) &&
                TryParseSpan(text, index, current.ToString(), EmphasisKind, out var emphasis, out var emphasisEnd))
            {
                Flush();
                nodes.Add(emphasis);
                index = emphasisEnd;
                continue;
            }

            buffer.Append(current);
            index++;
        }

        Flush();
        return nodes;
    }

    private static bool TryParseSpan(
        string text,
        int index,
        string marker,
        string kind,
        out Node node,
        out int end)
    {
        node = null!;
        end = index;
        var contentStart = index + marker.Length;
        var close = FindClose(text, contentStart, marker);
        if (close <= contentStart)
        {
            return false;
        }

        var inner = text[contentStart..close];

        // "**bold *it***": the closing run of three asterisks belongs to the inner
        // italic first, so one asterisk moves inside before the strong closes.
        if (marker.Length == 2 &&
            close + 2 < text.Length &&
            text[close] == '*' &&
            text[close - 1] != '*' &&
            text[close + 1] == '*' &&
            text[close + 2] == '*' &&
            !inner.EndsWith('*'))
        {
            close++;
            end = close + marker.Length;
            node = new SpanNode(kind, ParseMarkdown(text[contentStart..close]));
            return true;
        }

        if (inner.Trim().Length == 0)
        {
            return false;
        }

        node = new SpanNode(kind, ParseMarkdown(inner));
        end = close + marker.Length;
        return true;
    }

    private static int FindClose(string text, int start, string marker)
    {
        var index = start;
        while (index < text.Length)
        {
            if (text[index] == '\\')
            {
                index += 2;
                continue;
            }

            if (string.CompareOrdinal(text, index, marker, 0, marker.Length) == 0)
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    private static bool TryParseImage(string text, int index, out Node node, out int end)
    {
        node = null!;
        end = index;
        var altClose = text.IndexOf(']', index + 2);
        if (altClose < 0 || altClose + 1 >= text.Length || text[altClose + 1] != '(')
        {
            return false;
        }

        var urlClose = text.IndexOf(')', altClose + 2);
        if (urlClose < 0)
        {
            return false;
        }

        node = new ImageNode(text[(index + 2)..altClose], text[(altClose + 2)..urlClose]);
        end = urlClose + 1;
        return true;
    }

    private static bool TryParseLink(string text, int index, out Node node, out int end)
    {
        node = null!;
        end = index;
        var labelClose = text.IndexOf(']', index + 1);
        if (labelClose < 0 || labelClose + 1 >= text.Length || text[labelClose + 1] != '(')
        {
            return false;
        }

        var urlClose = text.IndexOf(')', labelClose + 2);
        if (urlClose < 0)
        {
            return false;
        }

        node = new LinkNode(text[(labelClose + 2)..urlClose], ParseMarkdown(text[(index + 1)..labelClose]));
        end = urlClose + 1;
        return true;
    }

    private static List<Node> ParseHtml(string html)
    {
        var root = new List<Node>();
        var stack = new Stack<OpenTag>();
        var current = root;
        var buffer = new StringBuilder();
        var index = 0;

        void FlushText()
        {
            if (buffer.Length == 0)
            {
                return;
            }

            current.Add(new TextNode(DecodeHtml(buffer.ToString())));
            buffer.Clear();
        }

        void Open(string name, string attributes, bool selfClosing)
        {
            switch (name)
            {
                case "br":
                    current.Add(new BreakNode());
                    return;
                case "img":
                    current.Add(new ImageNode(
                        Attribute(attributes, "alt") ?? string.Empty,
                        Attribute(attributes, "data-src") ?? Attribute(attributes, "src") ?? string.Empty));
                    return;
            }

            if (selfClosing)
            {
                return;
            }

            var kind = name switch
            {
                "b" or "strong" => StrongKind,
                "i" or "em" => EmphasisKind,
                "s" or "strike" or "del" => StrikeKind,
                "code" => CodeKind,
                _ => null
            };
            var url = name == "a" ? Attribute(attributes, "href") : null;
            var children = new List<Node>();
            stack.Push(new OpenTag(name, kind, url, children, current));
            current = children;
        }

        void Close(string name)
        {
            if (stack.Count == 0)
            {
                return;
            }

            var open = stack.Pop();
            current = open.Parent;
            if (open.Kind is not null)
            {
                open.Parent.Add(new SpanNode(open.Kind, open.Children));
                return;
            }

            if (open.Name == "a")
            {
                open.Parent.Add(new LinkNode(open.Url ?? string.Empty, open.Children));
                return;
            }

            // Any other container is transparent: its children keep the parent's level,
            // so <div>, <p> and <span> from the browser never become Markdown syntax.
            open.Parent.AddRange(open.Children);
        }

        while (index < html.Length)
        {
            var value = html[index];
            if (value != '<')
            {
                buffer.Append(value);
                index++;
                continue;
            }

            if (string.CompareOrdinal(html, index, "<!--", 0, 4) == 0)
            {
                var commentEnd = html.IndexOf("-->", index, StringComparison.Ordinal);
                FlushText();
                index = commentEnd < 0 ? html.Length : commentEnd + 3;
                continue;
            }

            var tagEnd = FindTagEnd(html, index);
            if (tagEnd < 0)
            {
                buffer.Append(value);
                index++;
                continue;
            }

            var tag = html[(index + 1)..tagEnd];
            FlushText();
            index = tagEnd + 1;
            if (tag.Length == 0)
            {
                continue;
            }

            if (tag[0] == '/')
            {
                Close(NormalizeTag(tag[1..]));
                continue;
            }

            var selfClosing = tag.EndsWith("/", StringComparison.Ordinal);
            var body = selfClosing ? tag[..^1] : tag;
            var nameEnd = body.IndexOfAny([' ', '\t', '\r', '\n']);
            Open(
                NormalizeTag(nameEnd < 0 ? body : body[..nameEnd]),
                nameEnd < 0 ? string.Empty : body[(nameEnd + 1)..],
                selfClosing);
        }

        FlushText();

        // Tags the browser left open still contribute their text instead of vanishing.
        while (stack.Count > 0)
        {
            Close(stack.Peek().Name);
        }

        return root;
    }

    private static int FindTagEnd(string html, int start)
    {
        char quote = '\0';
        for (var index = start + 1; index < html.Length; index++)
        {
            var value = html[index];
            if (quote != '\0')
            {
                if (value == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (value is '"' or '\'')
            {
                quote = value;
                continue;
            }

            if (value == '>')
            {
                return index;
            }
        }

        return -1;
    }

    private static string NormalizeTag(string tag)
    {
        var builder = new StringBuilder(tag.Length);
        foreach (var value in tag.Trim())
        {
            if (char.IsWhiteSpace(value))
            {
                break;
            }

            builder.Append(char.ToLowerInvariant(value));
        }

        return builder.ToString();
    }

    private static string? Attribute(string attributes, string name)
    {
        var index = 0;
        while (index < attributes.Length)
        {
            while (index < attributes.Length && char.IsWhiteSpace(attributes[index]))
            {
                index++;
            }

            var nameStart = index;
            while (index < attributes.Length &&
                   !char.IsWhiteSpace(attributes[index]) &&
                   attributes[index] != '=')
            {
                index++;
            }

            var attributeName = attributes[nameStart..index];
            while (index < attributes.Length && char.IsWhiteSpace(attributes[index]))
            {
                index++;
            }

            string? value = null;
            if (index < attributes.Length && attributes[index] == '=')
            {
                index++;
                while (index < attributes.Length && char.IsWhiteSpace(attributes[index]))
                {
                    index++;
                }

                if (index < attributes.Length && (attributes[index] == '"' || attributes[index] == '\''))
                {
                    var quote = attributes[index];
                    var valueStart = index + 1;
                    var valueEnd = attributes.IndexOf(quote, valueStart);
                    if (valueEnd < 0)
                    {
                        valueEnd = attributes.Length;
                    }

                    value = attributes[valueStart..valueEnd];
                    index = Math.Min(valueEnd + 1, attributes.Length);
                }
                else
                {
                    var valueStart = index;
                    while (index < attributes.Length && !char.IsWhiteSpace(attributes[index]))
                    {
                        index++;
                    }

                    value = attributes[valueStart..index];
                }
            }

            if (string.Equals(attributeName, name, StringComparison.OrdinalIgnoreCase))
            {
                return value is null ? string.Empty : DecodeHtml(value);
            }
        }

        return null;
    }

    private static string DecodeHtml(string text)
    {
        if (text.IndexOf('&') < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var value = text[index];
            if (value != '&')
            {
                builder.Append(value);
                index++;
                continue;
            }

            var end = text.IndexOf(';', index + 1);
            if (end < 0 || end - index > 10)
            {
                builder.Append(value);
                index++;
                continue;
            }

            var entity = text[(index + 1)..end];
            switch (entity)
            {
                case "amp":
                    builder.Append('&');
                    break;
                case "lt":
                    builder.Append('<');
                    break;
                case "gt":
                    builder.Append('>');
                    break;
                case "quot":
                    builder.Append('"');
                    break;
                case "apos":
                    builder.Append('\'');
                    break;
                case "nbsp":
                    builder.Append(' ');
                    break;
                default:
                    if (entity.Length > 1 && entity[0] == '#')
                    {
                        var decoded = entity[1] == 'x' || entity[1] == 'X'
                            ? TryParseCodePoint(entity[2..], 16)
                            : TryParseCodePoint(entity[1..], 10);
                        builder.Append(decoded ?? ('&' + entity + ';'));
                    }
                    else
                    {
                        builder.Append('&').Append(entity).Append(';');
                    }

                    break;
            }

            index = end + 1;
        }

        return builder.ToString();
    }

    private static string? TryParseCodePoint(string digits, int numberBase)
    {
        if (!int.TryParse(
                digits,
                numberBase == 16 ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var codePoint) ||
            codePoint <= 0 ||
            codePoint > 0xFFFF)
        {
            return null;
        }

        return ((char)codePoint).ToString();
    }

    private static string SerializeHtml(IReadOnlyList<Node> nodes, Func<string, string?>? resolveImage)
    {
        var builder = new StringBuilder();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextNode text:
                    builder.Append(EscapeHtml(text.Value));
                    break;
                case SpanNode { Kind: StrongKind } strong:
                    builder.Append("<strong>").Append(SerializeHtml(strong.Children, resolveImage)).Append("</strong>");
                    break;
                case SpanNode { Kind: EmphasisKind } emphasis:
                    builder.Append("<em>").Append(SerializeHtml(emphasis.Children, resolveImage)).Append("</em>");
                    break;
                case SpanNode { Kind: StrikeKind } strike:
                    builder.Append("<s>").Append(SerializeHtml(strike.Children, resolveImage)).Append("</s>");
                    break;
                case SpanNode { Kind: CodeKind } code:
                    builder.Append("<code>").Append(EscapeHtml(PlainText(code.Children))).Append("</code>");
                    break;
                case LinkNode link:
                    builder
                        .Append("<a href=\"").Append(EscapeHtml(link.Url)).Append("\">")
                        .Append(SerializeHtml(link.Children, resolveImage))
                        .Append("</a>");
                    break;
                case ImageNode image:
                    var resolved = resolveImage?.Invoke(image.Source);
                    builder.Append("<img");
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        builder
                            .Append(" data-src=\"").Append(EscapeHtml(image.Source))
                            .Append("\" src=\"").Append(EscapeHtml(resolved)).Append('"');
                    }
                    else
                    {
                        builder.Append(" src=\"").Append(EscapeHtml(image.Source)).Append('"');
                    }

                    builder.Append(" alt=\"").Append(EscapeHtml(image.Alt)).Append("\">");
                    break;
                case BreakNode:
                    builder.Append("<br>");
                    break;
            }
        }

        return builder.ToString();
    }

    private static string SerializeMarkdown(IReadOnlyList<Node> nodes)
    {
        var builder = new StringBuilder();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextNode text:
                    builder.Append(EscapeMarkdownText(text.Value));
                    break;
                case SpanNode { Kind: StrongKind } strong:
                    builder.Append("**").Append(SerializeMarkdown(strong.Children)).Append("**");
                    break;
                case SpanNode { Kind: EmphasisKind } emphasis:
                    builder.Append('*').Append(SerializeMarkdown(emphasis.Children)).Append('*');
                    break;
                case SpanNode { Kind: StrikeKind } strike:
                    builder.Append("~~").Append(SerializeMarkdown(strike.Children)).Append("~~");
                    break;
                case SpanNode { Kind: CodeKind } code:
                    builder.Append('`').Append(PlainText(code.Children).Replace("`", "'")).Append('`');
                    break;
                case LinkNode link:
                    builder
                        .Append('[').Append(SerializeMarkdown(link.Children)).Append("](")
                        .Append(link.Url).Append(')');
                    break;
                case ImageNode image:
                    builder
                        .Append("![").Append(image.Alt.Replace("]", " ")).Append("](")
                        .Append(image.Source.Replace(")", "%29")).Append(')');
                    break;
                case BreakNode:
                    builder.Append('\n');
                    break;
            }
        }

        return builder.ToString();
    }

    private static string PlainText(IReadOnlyList<Node> nodes)
    {
        var builder = new StringBuilder();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextNode text:
                    builder.Append(text.Value);
                    break;
                case SpanNode span:
                    builder.Append(PlainText(span.Children));
                    break;
                case LinkNode link:
                    builder.Append(PlainText(link.Children));
                    break;
                case ImageNode image:
                    builder.Append(image.Alt);
                    break;
                case BreakNode:
                    builder.Append(' ');
                    break;
            }
        }

        return builder.ToString();
    }

    private abstract record Node;

    private sealed record TextNode(string Value) : Node;

    private sealed record SpanNode(string Kind, IReadOnlyList<Node> Children) : Node;

    private sealed record LinkNode(string Url, IReadOnlyList<Node> Children) : Node;

    private sealed record ImageNode(string Alt, string Source) : Node;

    private sealed record BreakNode : Node;

    private sealed record OpenTag(
        string Name,
        string? Kind,
        string? Url,
        List<Node> Children,
        List<Node> Parent);
}
