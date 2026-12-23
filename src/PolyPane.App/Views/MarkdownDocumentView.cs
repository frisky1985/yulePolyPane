using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using PolyPane.Core.Traceability;

namespace PolyPane.App.Views;

/// <summary>
/// Renders Markdown into native Avalonia controls. References rewritten by
/// <see cref="TraceMarkdownRewriter"/> become clickable chips, and polypane JSON
/// blocks collapse into a single "show source" row so prose stays readable.
/// </summary>
public sealed class MarkdownDocumentView : StackPanel
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .Build();

    private readonly Dictionary<string, IBrush?> _brushes = new(StringComparer.Ordinal);
    private readonly List<BlockEntry> _entries = [];
    private string _lastMarkdown = string.Empty;

    public MarkdownDocumentView()
    {
        Spacing = 0;
        Margin = new Thickness(0);
    }

    /// <summary>The block that contains the focused source line, used for scrolling.</summary>
    public Control? FocusTarget { get; private set; }

    public void Render(string markdown, int focusLine, Action<string> selectReference, Action<int> showSource)
    {
        // Moving between nodes of the same file must not rebuild the visual tree;
        // only the focus band moves, so the document neither flickers nor reparses.
        if (_entries.Count > 0 && string.Equals(markdown, _lastMarkdown, StringComparison.Ordinal))
        {
            SetFocus(focusLine);
            return;
        }

        Children.Clear();
        _entries.Clear();
        FocusTarget = null;
        _lastMarkdown = markdown;
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return;
        }

        var document = Markdig.Markdown.Parse(TraceMarkdownRewriter.Rewrite(markdown), Pipeline);
        AddBlocks(this, document, selectReference, showSource, indent: 0);
        SetFocus(focusLine);
    }

    private void AddBlocks(
        Panel target,
        IEnumerable<Block> blocks,
        Action<string> selectReference,
        Action<int> showSource,
        int indent)
    {
        foreach (var block in blocks)
        {
            AddBlock(target, block, selectReference, showSource, indent);
        }
    }

    private void AddBlock(
        Panel target,
        Block block,
        Action<string> selectReference,
        Action<int> showSource,
        int indent)
    {
        Control? control = block switch
        {
            HeadingBlock heading => CreateHeading(heading),
            ParagraphBlock paragraph => CreateParagraph(paragraph, selectReference),
            ListBlock list => CreateList(list, selectReference, showSource, indent),
            QuoteBlock quote => CreateQuote(quote, selectReference, showSource, indent),
            FencedCodeBlock fenced when IsPolypane(fenced) => CreatePolypaneRow(fenced, showSource),
            FencedCodeBlock fenced => CreateCodeBlock(fenced.Lines.ToString()),
            CodeBlock code => CreateCodeBlock(code.Lines.ToString()),
            Table table => CreateTable(table, selectReference),
            ThematicBreakBlock => CreateRule(),
            _ => null
        };

        if (control is null)
        {
            return;
        }

        if (!ReferenceEquals(target, this))
        {
            target.Children.Add(control);
            return;
        }

        // Only top-level blocks get a focus band; nested blocks follow their parent.
        var host = CreateHost(control);
        _entries.Add(new BlockEntry(host, block.Line + 1));
        Children.Add(host);
    }

    private static bool IsPolypane(FencedCodeBlock block) =>
        string.Equals(block.Info, "polypane", StringComparison.OrdinalIgnoreCase);

    private Control CreateHeading(HeadingBlock heading)
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
            FontSize = heading.Level switch { 1 => 17, 2 => 14, _ => 12 },
            Margin = new Thickness(0, heading.Level == 1 ? 2 : 10, 0, 3)
        };
        AppendInlines(text.Inlines!, heading.Inline);
        return text;
    }

    private Control CreateParagraph(ParagraphBlock paragraph, Action<string> selectReference)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 4) };
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = Brush("OnSurfaceBrush") ?? Brushes.Black
        };
        AppendInlines(text.Inlines!, paragraph.Inline);
        panel.Children.Add(text);

        var links = CollectReferences(paragraph.Inline);
        if (links.Count > 0)
        {
            var chips = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            foreach (var link in links)
            {
                chips.Children.Add(CreateReferenceChip(link, selectReference));
            }

            panel.Children.Add(chips);
        }

        return panel;
    }

    private Control CreateList(
        ListBlock list,
        Action<string> selectReference,
        Action<int> showSource,
        int indent)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(indent * 12, 2, 0, 4) };
        var number = 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            foreach (var child in item)
            {
                if (child is ParagraphBlock paragraph)
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                    var bullet = new TextBlock
                    {
                        Text = list.IsOrdered ? $"{number}." : "\u2022",
                        FontSize = 12,
                        Margin = new Thickness(0, 0, 6, 0),
                        Foreground = Brush("MutedTextBrush") ?? Brushes.Gray
                    };
                    Grid.SetColumn(bullet, 0);
                    var content = CreateParagraph(paragraph, selectReference);
                    content.Margin = new Thickness(0);
                    Grid.SetColumn(content, 1);
                    row.Children.Add(bullet);
                    row.Children.Add(content);
                    panel.Children.Add(row);
                }
                else
                {
                    AddBlock(panel, child, selectReference, showSource, indent + 1);
                }
            }

            number++;
        }

        return panel;
    }

    private Control CreateQuote(
        QuoteBlock quote,
        Action<string> selectReference,
        Action<int> showSource,
        int indent)
    {
        var quoted = new StackPanel { Spacing = 0 };
        AddBlocks(quoted, quote, selectReference, showSource, indent);
        return new Border
        {
            BorderThickness = new Thickness(2, 0, 0, 0),
            BorderBrush = Brush("BorderBrush"),
            Padding = new Thickness(8, 2, 0, 2),
            Margin = new Thickness(indent * 12, 3, 0, 3),
            Child = quoted
        };
    }

    private Control CreateRule() => new Border
    {
        Height = 1,
        Background = Brush("BorderBrush"),
        Margin = new Thickness(0, 8, 0, 8)
    };

    private Control CreateTable(Table table, Action<string> selectReference)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
        if (columns == 0)
        {
            return new Panel();
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("*", columns))) };
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var column = 0; column < row.Count; column++)
            {
                if (row[column] is not TableCell cell)
                {
                    continue;
                }

                var content = new StackPanel { Spacing = 1 };
                foreach (var block in cell)
                {
                    if (block is ParagraphBlock paragraph)
                    {
                        content.Children.Add(CreateParagraph(paragraph, selectReference));
                    }
                }

                var wrapper = new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = Brush("BorderBrush"),
                    Padding = new Thickness(4, 3),
                    Child = content
                };

                if (row.IsHeader)
                {
                    wrapper.Background = Brush("SurfaceAltBrush");
                }

                Grid.SetRow(wrapper, rowIndex);
                Grid.SetColumn(wrapper, column);
                grid.Children.Add(wrapper);
            }
        }

        return new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("BorderBrush"),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 4, 0, 6),
            Child = grid
        };
    }

    private Control CreateCodeBlock(string text)
    {
        return new Border
        {
            Background = Brush("SurfaceAltBrush"),
            BorderBrush = Brush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 6),
            Margin = new Thickness(0, 3, 0, 5),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            }
        };
    }

    private Control CreatePolypaneRow(FencedCodeBlock block, Action<int> showSource)
    {
        var summary = Summarize(block.Lines.ToString());
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = $"polypane block \u00b7 {summary} \u00b7 show source",
                FontSize = 10,
                Foreground = Brush("AccentBrush") ?? Brushes.SteelBlue
            },
            Background = Brush("AccentMutedBrush") ?? Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        button.Click += (_, _) => showSource(block.Line);
        return button;
    }

    private static string Summarize(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            var id = root.TryGetProperty("id", out var idValue) ? idValue.GetString() : null;
            var links = root.TryGetProperty("links", out var linksValue) &&
                        linksValue.ValueKind == System.Text.Json.JsonValueKind.Array
                ? linksValue.GetArrayLength()
                : 0;
            if (string.IsNullOrWhiteSpace(id))
            {
                return $"{links} link(s)";
            }

            var kind = root.TryGetProperty("kind", out var kindValue) ? kindValue.GetString() : null;
            return string.IsNullOrWhiteSpace(kind)
                ? $"{id} \u00b7 {links} link(s)"
                : $"{id} \u00b7 {kind} \u00b7 {links} link(s)";
        }
        catch (System.Text.Json.JsonException)
        {
            return "unreadable payload";
        }
    }

    private void AppendInlines(InlineCollection target, ContainerInline? container)
    {
        if (container is null)
        {
            return;
        }

        foreach (var inline in container)
        {
            AddInline(target, inline);
        }
    }

    private void AddInline(InlineCollection target, Markdig.Syntax.Inlines.Inline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                target.Add(new Run(literal.Content.ToString()));
                break;

            case CodeInline code:
                target.Add(new Run(code.Content)
                {
                    FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace")
                });
                break;

            case LineBreakInline:
                target.Add(new LineBreak());
                break;

            case EmphasisInline emphasis:
                Span span = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                foreach (var child in emphasis)
                {
                    AddInline(span.Inlines!, child);
                }

                target.Add(span);
                break;

            case LinkInline link:
                AppendLinkText(target, link);
                break;

            case ContainerInline container:
                foreach (var child in container)
                {
                    AddInline(target, child);
                }

                break;
        }
    }

    private void AppendLinkText(InlineCollection target, LinkInline link)
    {
        // Avalonia drops inline text when a Run sets Foreground/TextDecorations here,
        // so links stay plain in prose and become clickable chips below the paragraph.
        var text = GetInlineText(link);
        target.Add(new Run(text.Length == 0 ? link.Url ?? "?" : text));
    }

    private static string GetInlineText(ContainerInline container)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var child in container)
        {
            switch (child)
            {
                case LiteralInline literal:
                    builder.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    builder.Append(code.Content);
                    break;
                case ContainerInline nested:
                    builder.Append(GetInlineText(nested));
                    break;
            }
        }

        return builder.ToString();
    }

    private static List<(string Text, string Target)> CollectReferences(ContainerInline? container)
    {
        var results = new List<(string, string)>();
        if (container is null)
        {
            return results;
        }

        foreach (var inline in container)
        {
            switch (inline)
            {
                case LinkInline link when TraceMarkdownRewriter.TryGetReferenceTarget(link.Url, out var target):
                    results.Add((GetInlineText(link), target));
                    break;
                case ContainerInline nested:
                    results.AddRange(CollectReferences(nested));
                    break;
            }
        }

        return results;
    }

    private Control CreateReferenceChip((string Text, string Target) link, Action<string> selectReference)
    {
        var label = link.Text.Length == 0 || string.Equals(link.Text, link.Target, StringComparison.OrdinalIgnoreCase)
            ? link.Target
            : $"{link.Target} \u00b7 {link.Text}";
        var button = new Button
        {
            Content = new TextBlock { Text = $"\u2192 {label}", FontSize = 10 },
            Background = Brush("AccentMutedBrush") ?? Brushes.Transparent,
            Foreground = Brush("AccentBrush") ?? Brushes.SteelBlue,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 2),
            Margin = new Thickness(0, 0, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        button.Click += (_, _) => selectReference(link.Target);
        return button;
    }

    private Border CreateHost(Control content) => new()
    {
        BorderThickness = new Thickness(2, 0, 0, 0),
        BorderBrush = Brushes.Transparent,
        Background = Brushes.Transparent,
        Padding = new Thickness(6, 0, 0, 0),
        Margin = new Thickness(-8, 0, 0, 0),
        Child = content
    };

    /// <summary>
    /// Highlights the block that owns <paramref name="line"/> so the rendered view
    /// shows where the selected node sits, exactly like the source view does.
    /// </summary>
    private void SetFocus(int line)
    {
        BlockEntry? target = null;
        foreach (var entry in _entries)
        {
            if (entry.StartLine > line)
            {
                break;
            }

            target = entry;
        }

        var accent = Brush("AccentBrush") ?? Brushes.SteelBlue;
        var muted = Brush("AccentMutedBrush") ?? Brushes.Transparent;
        foreach (var entry in _entries)
        {
            var on = ReferenceEquals(entry, target);
            entry.Host.BorderBrush = on ? accent : Brushes.Transparent;
            entry.Host.Background = on ? muted : Brushes.Transparent;
        }

        FocusTarget = target?.Host;
    }

    private sealed class BlockEntry(Border host, int startLine)
    {
        public Border Host { get; } = host;

        public int StartLine { get; } = startLine;
    }

    private IBrush? Brush(string key)
    {
        if (_brushes.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var brush = Avalonia.Controls.ResourceNodeExtensions.TryFindResource(this, key, out var value)
            ? value as IBrush
            : null;
        _brushes[key] = brush;
        return brush;
    }
}
