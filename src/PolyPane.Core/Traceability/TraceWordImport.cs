using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PolyPane.Core.Traceability;

/// <summary>Kinds of facts a Word import could not carry over into Markdown.</summary>
public enum TraceImportChecklistCode
{
    UnmappedParagraph,
    LostNumbering,
    DuplicateIdentifier,
    MissingIdentifier,
    UnknownKind,
    UnknownStatus,
    UnknownVerification,
    UnknownResult,
    SkippedImage,
    SkippedEmptyParagraph,
    SkippedEmptyRow,
    UnsupportedTable,
    FlattenedMergedCells,
    SkippedMetadataRow,
    UnknownLinkTarget,
    UnmappedLinkRelation,
    ExportedCopy,

    /// <summary>Differences against the current graph; shown in the review list, not written to the checklist file.</summary>
    DiffAdded,
    DiffChanged,
    DiffMissing,
    DiffLinkAdded,
    DiffLinkRemoved
}

/// <summary>One review note produced by an import. The list is shown before anything is written.</summary>
public sealed record TraceImportChecklistEntry
{
    public required TraceImportChecklistCode Code { get; init; }
    public required string Message { get; init; }
    public string Location { get; init; } = string.Empty;
    public string? Identifier { get; init; }
}

/// <summary>An item recovered from a Word paragraph that started with an explicit identifier.</summary>
public sealed record TraceImportItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public string Body { get; init; } = string.Empty;

    /// <summary>Owner column, when the source carries one.</summary>
    public string Owner { get; init; } = string.Empty;

    /// <summary>Canonical status value, when the source carries one.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Canonical verification method, when the source carries one.</summary>
    public string Verification { get; init; } = string.Empty;

    /// <summary>Canonical test result, when the source carries one.</summary>
    public string Result { get; init; } = string.Empty;

    /// <summary>Relations resolved from the source's downstream or test-case columns.</summary>
    public IReadOnlyList<TraceLinkDeclaration> Links { get; init; } = [];
}

public sealed record TraceImportResult
{
    public required string SourceFileName { get; init; }
    public required string Markdown { get; init; }
    public IReadOnlyList<TraceImportItem> Items { get; init; } = [];
    public IReadOnlyList<TraceImportChecklistEntry> Checklist { get; init; } = [];

    public int ItemCount => Items.Count;
}

/// <summary>Explicit, configurable mapping rules for a Word import.</summary>
public sealed record TraceWordImportOptions
{
    public TraceNodeKind DefaultKind { get; init; } = TraceNodeKind.SystemRequirement;
    public IReadOnlyDictionary<string, TraceNodeKind>? PrefixKinds { get; init; }
    public IReadOnlyDictionary<string, int>? HeadingLevels { get; init; }
}

public sealed record TraceImportWriteResult(string Path, int ItemCount, bool Appended, string ChecklistPath);

/// <summary>Shared defaults for import targets.</summary>
public static class TraceImportPaths
{
    /// <summary>The default Markdown target for a source file, e.g. <c>imports/spec.md</c>.</summary>
    public static string SuggestedPath(string sourceFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFileName);
        var name = Path.GetFileNameWithoutExtension(sourceFileName).Trim();
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '/', '\\', '|', '?', '*' };
        var segment = new string(name.Select(character =>
            char.IsWhiteSpace(character) || invalid.Contains(character) ? '-' : character).ToArray()).Trim('-');
        return $"imports/{(segment.Length == 0 ? "import" : segment)}.md";
    }
}

/// <summary>
/// Converts a .docx into Markdown plus <c>polypane</c> declarations. The conversion
/// is one-way: the source file is only read, never modified or deleted.
/// </summary>
public static class TraceWordImporter
{
    public static TraceImportResult ConvertFile(string path, TraceWordImportOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        return Convert(stream, Path.GetFileName(path), options);
    }

    public static TraceImportResult Convert(
        Stream stream,
        string fileName,
        TraceWordImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var settings = new ImportSettings(options);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart?.Document?.Body
            ?? throw new InvalidOperationException($"'{fileName}' has no Word document body.");
        return new Converter(fileName, settings).Run(body);
    }

    private sealed record IdentifierMatch(string Id, string Title);

    private sealed class PendingItem
    {
        public required string Id { get; init; }
        public required string Title { get; init; }
        public required TraceNodeKind Kind { get; init; }
        public List<string> Body { get; } = [];
    }

    private sealed class ImportSettings
    {
        public ImportSettings(TraceWordImportOptions? options)
        {
            var source = options ?? new TraceWordImportOptions();
            DefaultKind = source.DefaultKind;
            PrefixKinds = new Dictionary<string, TraceNodeKind>(StringComparer.OrdinalIgnoreCase);
            if (source.PrefixKinds is not null)
            {
                foreach (var pair in source.PrefixKinds)
                {
                    PrefixKinds[pair.Key.Trim()] = pair.Value;
                }
            }

            HeadingLevels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (source.HeadingLevels is null)
            {
                HeadingLevels["Title"] = 1;
                for (var level = 1; level <= 6; level++)
                {
                    HeadingLevels[$"Heading{level}"] = level;
                }
            }
            else
            {
                foreach (var pair in source.HeadingLevels)
                {
                    HeadingLevels[pair.Key.Trim()] = Math.Clamp(pair.Value, 1, 6);
                }
            }
        }

        public TraceNodeKind DefaultKind { get; }
        public Dictionary<string, TraceNodeKind> PrefixKinds { get; }
        public Dictionary<string, int> HeadingLevels { get; }

        // A stable identifier such as SYSR-001, SWE1-002 or SYS-REQ-003 at the start of a paragraph.
        public static readonly Regex IdentifierPattern = new(
            @"^(?<id>[A-Z][A-Z0-9]*(?:[._-][A-Z0-9]+)*-\d{1,6})(?=$|[\s:.,;)\]])",
            RegexOptions.CultureInvariant);
    }

    private sealed class Converter
    {
        private readonly string _fileName;
        private readonly ImportSettings _settings;
        private readonly List<string> _blocks = [];
        private readonly List<TraceImportItem> _items = [];
        private readonly List<TraceImportChecklistEntry> _checklist = [];
        private readonly Dictionary<string, int> _seenIds = new(StringComparer.Ordinal);
        private PendingItem? _current;
        private int _skippedEmptyParagraphs;

        public Converter(string fileName, ImportSettings settings)
        {
            _fileName = fileName;
            _settings = settings;
        }

        public TraceImportResult Run(W.Body body)
        {
            var block = 0;
            foreach (var element in body.ChildElements)
            {
                block++;
                switch (element)
                {
                    case W.Paragraph paragraph:
                        AppendParagraph(paragraph, block);
                        break;
                    case W.Table table:
                        AppendTable(table, block);
                        break;
                    case W.SectionProperties:
                        break;
                    default:
                        _checklist.Add(new TraceImportChecklistEntry
                        {
                            Code = TraceImportChecklistCode.UnmappedParagraph,
                            Location = $"block {block}",
                            Message = $"A {Describe(element)} block was not imported; move its content into paragraphs or a table first."
                        });
                        break;
                }
            }

            CloseItem();
            if (_skippedEmptyParagraphs > 0)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.SkippedEmptyParagraph,
                    Location = "document",
                    Message = $"{_skippedEmptyParagraphs} empty paragraph(s) were skipped."
                });
            }

            return new TraceImportResult
            {
                SourceFileName = _fileName,
                Markdown = string.Join("\n\n", _blocks) + "\n",
                Items = _items,
                Checklist = _checklist
            };
        }

        private void AppendParagraph(W.Paragraph paragraph, int block)
        {
            var text = NormalizeText(paragraph.InnerText);
            var location = $"block {block}";
            var hasDrawing = paragraph.Descendants<W.Drawing>().Any() || paragraph.Descendants<W.Picture>().Any();
            if (hasDrawing)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.SkippedImage,
                    Location = location,
                    Message = "An image or drawing was not imported; add it to the Markdown manually if it carries requirements."
                });
            }

            if (text.Length == 0)
            {
                if (!hasDrawing)
                {
                    _skippedEmptyParagraphs++;
                }

                return;
            }

            if (paragraph.ParagraphProperties?.NumberingProperties is not null)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.LostNumbering,
                    Location = location,
                    Message = $"'{Snippet(text)}' uses automatic Word list numbering; the generated number is not preserved."
                });
            }

            var level = ResolveHeadingLevel(paragraph);
            if (MatchIdentifier(text) is { } match)
            {
                CloseItem();
                TryOpenItem(match.Id, match.Title, block);
                Emit(level > 0 ? $"{new string('#', level)} {text}" : text);
                return;
            }

            if (level > 0)
            {
                CloseItem();
                Emit($"{new string('#', level)} {text}");
                return;
            }

            if (_current is not null)
            {
                _current.Body.Add(text);
            }
            else
            {
                Emit(text);
            }
        }

        private void AppendTable(W.Table table, int block)
        {
            var location = $"block {block}";
            if (table.Descendants<W.Table>().Any() || HasMergedCells(table))
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.UnsupportedTable,
                    Location = location,
                    Message = "A table uses merged cells or nested tables and was not imported; convert it to a flat table first."
                });
                return;
            }

            var rows = table.Elements<W.TableRow>()
                .Select(row => row.Elements<W.TableCell>().Select(CellText).ToList())
                .ToList();
            if (rows.Count == 0 || rows[0].Count == 0)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.UnsupportedTable,
                    Location = location,
                    Message = "An empty table was skipped."
                });
                return;
            }

            var width = rows[0].Count;
            var lines = new List<string> { FormatRow(rows[0], width) };
            lines.Add($"| {string.Join(" | ", Enumerable.Repeat("---", width))} |");
            foreach (var row in rows.Skip(1))
            {
                lines.Add(FormatRow(row, width));
            }

            var markdown = string.Join("\n", lines);
            if (_current is not null)
            {
                _current.Body.Add(markdown);
            }
            else
            {
                Emit(markdown);
            }
        }

        private bool TryOpenItem(string id, string title, int block)
        {
            var key = TraceIdentity.CreateKey(id);
            if (_seenIds.TryGetValue(key, out var firstBlock))
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.DuplicateIdentifier,
                    Identifier = id,
                    Location = $"block {block}",
                    Message = $"'{id}' repeats the identifier first imported at block {firstBlock}; the paragraph stays as plain text."
                });
                return false;
            }

            _seenIds[key] = block;
            _current = new PendingItem
            {
                Id = id,
                Title = title,
                Kind = ResolveKind(id)
            };
            return true;
        }

        private void CloseItem()
        {
            if (_current is null)
            {
                return;
            }

            var body = string.Join("\n\n", _current.Body);
            if (body.Length > 0)
            {
                _blocks.Add(body);
            }

            var item = new TraceImportItem
            {
                Id = _current.Id,
                Title = _current.Title,
                Kind = _current.Kind,
                Body = body
            };
            _blocks.Add(TraceImportDeclaration.Render(item));
            _items.Add(item);
            _current = null;
        }

        private void Emit(string block)
        {
            if (block.Trim().Length > 0)
            {
                _blocks.Add(block);
            }
        }

        private int ResolveHeadingLevel(W.Paragraph paragraph)
        {
            var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
            if (!string.IsNullOrWhiteSpace(styleId) && _settings.HeadingLevels.TryGetValue(styleId.Trim(), out var mapped))
            {
                return mapped;
            }

            if (paragraph.ParagraphProperties?.OutlineLevel?.Val?.Value is { } outline)
            {
                return Math.Clamp(outline + 1, 1, 6);
            }

            return 0;
        }

        private IdentifierMatch? MatchIdentifier(string text)
        {
            var match = ImportSettings.IdentifierPattern.Match(text);
            if (!match.Success)
            {
                return null;
            }

            var id = TraceIdentity.Normalize(match.Groups["id"].Value);
            var title = text[match.Length..]
                .TrimStart(' ', '\t', ':', '.', '-', '–', '—', ',', ';', ')', ']')
                .Trim();
            return new IdentifierMatch(id, title);
        }

        private TraceNodeKind ResolveKind(string id)
        {
            var separator = id.IndexOfAny(['-', '_', '.']);
            if (separator > 0 &&
                _settings.PrefixKinds.TryGetValue(id[..separator], out var kind))
            {
                return kind;
            }

            return _settings.DefaultKind;
        }

        private static bool HasMergedCells(W.Table table) =>
            table.Descendants<W.TableCellProperties>()
                .Any(properties => properties.GridSpan is not null || properties.VerticalMerge is not null);

        private static string CellText(W.TableCell cell) =>
            NormalizeText(cell.InnerText).Replace('\n', ' ').Replace("|", "\\|", StringComparison.Ordinal);

        private static string FormatRow(List<string> cells, int width)
        {
            var values = cells.Take(width).ToList();
            while (values.Count < width)
            {
                values.Add(string.Empty);
            }

            return $"| {string.Join(" | ", values)} |";
        }

        private static string NormalizeText(string? value) =>
            value is null ? string.Empty : value.Replace('\u00A0', ' ').Trim();

        private static string Snippet(string text) =>
            text.Length <= 48 ? text : text[..48] + "...";

        private static string Describe(OpenXmlElement element) =>
            element.LocalName switch
            {
                "sdt" => "content control",
                "customXml" => "custom XML",
                "altChunk" => "embedded document",
                _ => element.LocalName
            };
    }
}

/// <summary>A relation discovered during an import, rendered inside the fenced declaration.</summary>
internal sealed record TraceImportLink(TraceRelationKind Kind, string Target);

/// <summary>Renders the fenced declaration shared by every import source.</summary>
internal static class TraceImportDeclaration
{
    public static string Render(
        TraceImportItem item,
        string? owner = null,
        string? status = null,
        IReadOnlyList<TraceImportLink>? links = null,
        string? verification = null,
        string? result = null)
    {
        var processes = TraceProcessRules.DefaultProcessFor(item.Kind) is { } process
            ? new[] { process }
            : [];
        owner = string.IsNullOrWhiteSpace(owner) ? item.Owner : owner;
        status = string.IsNullOrWhiteSpace(status) ? item.Status : status;
        verification = string.IsNullOrWhiteSpace(verification) ? item.Verification : verification;
        result = string.IsNullOrWhiteSpace(result) ? item.Result : result;
        var attributes = new Dictionary<string, object?>
        {
            ["status"] = string.IsNullOrWhiteSpace(status) ? "draft" : status
        };
        if (!string.IsNullOrWhiteSpace(owner))
        {
            attributes["owner"] = owner.Trim();
        }

        if (!string.IsNullOrWhiteSpace(verification))
        {
            attributes[TraceAttributeNames.Verification] = verification.Trim().ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(result))
        {
            attributes[TraceAttributeNames.Result] = result.Trim().ToLowerInvariant();
        }

        var declaration = new Dictionary<string, object?>
        {
            ["id"] = item.Id,
            ["kind"] = item.Kind.ToString(),
            ["processes"] = processes,
            ["attributes"] = attributes,
            ["links"] = links is null or { Count: 0 }
                ? Array.Empty<object>()
                : links.Select(link => new Dictionary<string, object?>
                {
                    ["type"] = link.Kind.ToDeclarationName(),
                    ["target"] = link.Target
                }).ToArray()
        };
        if (item.Title.Length > 0)
        {
            declaration["title"] = item.Title;
        }

        return $"```polypane\n{JsonSerializer.Serialize(declaration, TraceMarkdownTemplates.JsonOptions)}\n```";
    }
}
