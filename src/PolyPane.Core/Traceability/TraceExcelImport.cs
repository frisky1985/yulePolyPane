using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Traceability;

public sealed record TraceExcelImportOptions
{
    public TraceNodeKind DefaultKind { get; init; } = TraceNodeKind.SystemRequirement;

    /// <summary>Optional kind per worksheet name; takes precedence over name inference.</summary>
    public IReadOnlyDictionary<string, TraceNodeKind>? SheetKinds { get; init; }

    /// <summary>Optional aliases for values in the kind column, matched ignoring case and spaces.</summary>
    public IReadOnlyDictionary<string, TraceNodeKind>? KindAliases { get; init; }

    /// <summary>
    /// When a sheet carries a downstream or test-case column, turn its identifiers
    /// into <c>links</c>. Disable to import identifiers only.
    /// </summary>
    public bool InferLinks { get; init; } = true;
}

/// <summary>
/// Converts a .xlsx workbook into Markdown. Every worksheet becomes a level-2
/// section with a Markdown table; when the header carries an <c>id</c> column the
/// rows also become polypane declarations. The source file is only read.
/// </summary>
public static class TraceExcelImporter
{
    public static TraceImportResult ConvertFile(string path, TraceExcelImportOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        return Convert(stream, Path.GetFileName(path), options);
    }

    public static TraceImportResult Convert(
        Stream stream,
        string fileName,
        TraceExcelImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        using var document = SpreadsheetDocument.Open(stream, false);
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidOperationException($"'{fileName}' has no workbook part.");
        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable;
        var converter = new Converter(
            fileName,
            options ?? new TraceExcelImportOptions(),
            BuildDateStyles(workbookPart),
            workbookPart.Workbook.WorkbookProperties?.Date1904?.Value ?? false);
        var sheets = workbookPart.Workbook.Sheets?.Elements<S.Sheet>().ToList() ?? [];
        if (sheets.Count == 0)
        {
            converter.ReportUnsupported("workbook", "the workbook has no worksheets");
            return converter.Build();
        }

        foreach (var sheet in sheets)
        {
            var name = sheet.Name?.Value ?? $"Sheet {sheet.SheetId?.Value}";
            if (sheet.Id?.Value is not { } relationshipId ||
                workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart ||
                worksheetPart.Worksheet is not { } worksheet)
            {
                converter.ReportUnsupported(name, "the worksheet could not be read");
                continue;
            }

            converter.AppendSheet(name, worksheet, sharedStrings);
        }

        return converter.Build();
    }

    private static readonly HashSet<uint> BuiltInDateFormats =
    [
        14, 15, 16, 17, 18, 19, 20, 21, 22,
        27, 28, 29, 30, 31, 32, 33, 34, 35, 36,
        45, 46, 47, 50, 51, 52, 53, 54, 55, 56, 57, 58
    ];

    /// <summary>Resolves which cell styles render a numeric serial as a date.</summary>
    private static HashSet<uint> BuildDateStyles(WorkbookPart workbookPart)
    {
        var styles = new HashSet<uint>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is null)
        {
            return styles;
        }

        var custom = new HashSet<uint>();
        if (stylesheet.NumberingFormats is not null)
        {
            foreach (var format in stylesheet.NumberingFormats.Elements<S.NumberingFormat>())
            {
                if (format.NumberFormatId?.Value is { } id && LooksLikeDate(format.FormatCode?.Value))
                {
                    custom.Add(id);
                }
            }
        }

        var index = 0u;
        foreach (var format in stylesheet.CellFormats.Elements<S.CellFormat>())
        {
            var id = format.NumberFormatId?.Value ?? 0;
            if (BuiltInDateFormats.Contains(id) || custom.Contains(id))
            {
                styles.Add(index);
            }

            index++;
        }

        return styles;
    }

    private static bool LooksLikeDate(string? formatCode)
    {
        if (string.IsNullOrWhiteSpace(formatCode))
        {
            return false;
        }

        var text = formatCode.ToLowerInvariant();
        return text.Contains("yy", StringComparison.Ordinal) ||
               text.Contains("dd", StringComparison.Ordinal) ||
               text.Contains("h:mm", StringComparison.Ordinal) ||
               text.Contains("mm:ss", StringComparison.Ordinal) ||
               text.Contains("am/pm", StringComparison.Ordinal) ||
               (text.Contains('m') && text.Contains('/')) ||
               (text.Contains('d') && text.Contains('/'));
    }

    private sealed class Converter
    {
        private static readonly Dictionary<string, string> HeaderAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["identifier"] = "id",
            ["type"] = "kind",
            ["name"] = "title",
            ["summary"] = "title",
            ["responsible"] = "owner",
            ["state"] = "status"
        };

        private static readonly Dictionary<string, TraceNodeKind> ProcessKinds = new(StringComparer.Ordinal)
        {
            ["sys1"] = TraceNodeKind.StakeholderRequirement,
            ["sys2"] = TraceNodeKind.SystemRequirement,
            ["sys3"] = TraceNodeKind.SystemArchitecture,
            ["sys4"] = TraceNodeKind.SystemIntegrationTest,
            ["sys5"] = TraceNodeKind.SystemQualificationTest,
            ["swe1"] = TraceNodeKind.SoftwareRequirement,
            ["swe2"] = TraceNodeKind.SoftwareArchitecture,
            ["swe3"] = TraceNodeKind.SoftwareDetailedDesign,
            ["swe4"] = TraceNodeKind.UnitTest,
            ["swe5"] = TraceNodeKind.SoftwareIntegrationTest,
            ["swe6"] = TraceNodeKind.SoftwareQualificationTest
        };

        /// <summary>
        /// Chinese worksheet names found in professional ASPICE templates, e.g.
        /// "系统架构元素清单". Integration hints come before verification hints so
        /// "系统集成验证清单" is not read as a qualification test sheet.
        /// </summary>
        private static readonly (string Fragment, TraceNodeKind Kind)[] SheetKindHints =
        [
            ("涉众需求", TraceNodeKind.StakeholderRequirement),
            ("系统需求", TraceNodeKind.SystemRequirement),
            ("系统架构", TraceNodeKind.SystemArchitecture),
            ("系统集成", TraceNodeKind.SystemIntegrationTest),
            ("系统验证", TraceNodeKind.SystemQualificationTest),
            ("系统合格性", TraceNodeKind.SystemQualificationTest),
            ("软件集成", TraceNodeKind.SoftwareIntegrationTest),
            ("软件验证", TraceNodeKind.SoftwareQualificationTest),
            ("软件合格性", TraceNodeKind.SoftwareQualificationTest),
            ("软件需求", TraceNodeKind.SoftwareRequirement),
            ("软件架构", TraceNodeKind.SoftwareArchitecture),
            ("软件详设", TraceNodeKind.SoftwareDetailedDesign),
            ("详细设计", TraceNodeKind.SoftwareDetailedDesign),
            ("代码单元", TraceNodeKind.CodeUnit),
            ("软件单元", TraceNodeKind.UnitTest),
            ("单元验证", TraceNodeKind.UnitTest)
        ];

        private readonly string _fileName;
        private readonly TraceNodeKind _defaultKind;
        private readonly HashSet<uint> _dateStyles;
        private readonly bool _date1904;
        private readonly Dictionary<string, TraceNodeKind> _sheetKinds;
        private readonly Dictionary<string, TraceNodeKind> _kindAliases;
        private readonly bool _inferLinks;
        private readonly List<string> _blocks = [];
        private readonly List<TraceImportItem> _items = [];
        private readonly List<TraceImportChecklistEntry> _checklist = [];
        private readonly List<SheetDraft> _sheets = [];
        private readonly Dictionary<string, string> _seenIds = new(StringComparer.Ordinal);
        private int _skippedRows;

        private enum ReferenceRole
        {
            Downstream,
            TestCase
        }

        private sealed class DraftItem
        {
            public required TraceImportItem Item { get; init; }
            public string? Owner { get; init; }
            public string? Status { get; init; }
            public List<(string Target, ReferenceRole Role)> References { get; } = [];
        }

        private sealed record SheetDraft(
            string Name,
            List<string> Header,
            List<(List<string> Cells, int RowNumber)> Rows,
            List<DraftItem> Items);

        private readonly record struct MergeRange(int FirstRow, int FirstColumn, int LastRow, int LastColumn);

        /// <summary>Relation inferred from a downstream or test-case reference.</summary>
        private static readonly Dictionary<(TraceNodeKind Source, TraceNodeKind Target), TraceRelationKind> RelationByKinds =
            new()
            {
                [(TraceNodeKind.StakeholderRequirement, TraceNodeKind.SystemRequirement)] = TraceRelationKind.Refines,
                [(TraceNodeKind.SystemRequirement, TraceNodeKind.SystemArchitecture)] = TraceRelationKind.AllocatedTo,
                [(TraceNodeKind.SystemRequirement, TraceNodeKind.SoftwareArchitecture)] = TraceRelationKind.AllocatedTo,
                [(TraceNodeKind.SystemArchitecture, TraceNodeKind.SystemArchitecture)] = TraceRelationKind.AllocatedTo,
                [(TraceNodeKind.SystemArchitecture, TraceNodeKind.SoftwareArchitecture)] = TraceRelationKind.AllocatedTo,
                [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SystemRequirement)] = TraceRelationKind.AllocatedTo,
                [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SystemArchitecture)] = TraceRelationKind.AllocatedTo,
                [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SoftwareArchitecture)] = TraceRelationKind.Implements,
                [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SoftwareDetailedDesign)] = TraceRelationKind.Implements,
                [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.CodeUnit)] = TraceRelationKind.Implements,
                [(TraceNodeKind.SoftwareArchitecture, TraceNodeKind.SoftwareDetailedDesign)] = TraceRelationKind.Implements,
                [(TraceNodeKind.SoftwareArchitecture, TraceNodeKind.CodeUnit)] = TraceRelationKind.Implements,
                [(TraceNodeKind.SoftwareDetailedDesign, TraceNodeKind.CodeUnit)] = TraceRelationKind.Implements
            };

        /// <summary>Header names (normalized) that carry link identifiers instead of attributes.</summary>
        private static readonly string[] DownstreamHeaders = ["下游", "downstream"];
        private static readonly string[] TestCaseHeaders = ["测试用例", "验证用例", "testcase", "verificationcase"];

        private static readonly char[] ReferenceSeparators = [';', ',', '，', '、', '/', '\n', '\r'];

        private static readonly Regex ReferenceIdPattern = new(
            @"^[A-Za-z][A-Za-z0-9._-]*$",
            RegexOptions.CultureInvariant);

        /// <summary>Matches <c>id</c>, <c>identifier</c>, and bilingual headers such as "需求标识 ... ID".</summary>
        private static bool IsIdentifierHeader(string value)
        {
            var normalized = NormalizeKind(value);
            return normalized is "id" or "identifier"
                || (normalized.Length > 2 && normalized.EndsWith("id", StringComparison.Ordinal))
                || normalized.EndsWith("identifier", StringComparison.Ordinal)
                || normalized.EndsWith("标识", StringComparison.Ordinal);
        }

        private static ReferenceRole? ResolveReferenceRole(string value)
        {
            var normalized = NormalizeKind(value);
            if (normalized.Length == 0)
            {
                return null;
            }

            if (DownstreamHeaders.Any(header => normalized.Contains(header, StringComparison.Ordinal)))
            {
                return ReferenceRole.Downstream;
            }

            return TestCaseHeaders.Any(header => normalized.Contains(header, StringComparison.Ordinal))
                ? ReferenceRole.TestCase
                : null;
        }

        public Converter(
            string fileName,
            TraceExcelImportOptions options,
            HashSet<uint> dateStyles,
            bool date1904)
        {
            _fileName = fileName;
            _defaultKind = options.DefaultKind;
            _inferLinks = options.InferLinks;
            _dateStyles = dateStyles;
            _date1904 = date1904;
            _sheetKinds = new Dictionary<string, TraceNodeKind>(StringComparer.OrdinalIgnoreCase);
            if (options.SheetKinds is not null)
            {
                foreach (var pair in options.SheetKinds)
                {
                    _sheetKinds[pair.Key.Trim()] = pair.Value;
                }
            }

            _kindAliases = new Dictionary<string, TraceNodeKind>(StringComparer.Ordinal);
            if (options.KindAliases is not null)
            {
                foreach (var pair in options.KindAliases)
                {
                    _kindAliases[NormalizeKind(pair.Key)] = pair.Value;
                }
            }
        }

        public void ReportUnsupported(string name, string reason) =>
            _checklist.Add(new TraceImportChecklistEntry
            {
                Code = TraceImportChecklistCode.UnsupportedTable,
                Location = $"sheet '{name}'",
                Message = $"Sheet '{name}' was skipped: {reason}."
            });

        public void AppendSheet(string name, S.Worksheet worksheet, S.SharedStringTable? sharedStrings)
        {
            var merges = ReadMerges(worksheet);
            var (rows, filledCells) = ReadRows(worksheet, sharedStrings, merges);
            if (filledCells > 0)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.FlattenedMergedCells,
                    Location = $"sheet '{name}'",
                    Message = $"{merges.Count} merged range(s) were flattened with the top-left value; verify the header row."
                });
            }

            var headerIndex = rows.FindIndex(row => row.Cells.Any(IsIdentifierHeader));
            if (headerIndex < 0)
            {
                headerIndex = rows.FindIndex(row => row.Cells.Any(cell => cell.Length > 0));
            }

            if (headerIndex < 0)
            {
                ReportUnsupported(name, "it is empty");
                return;
            }

            if (headerIndex > 0)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.SkippedMetadataRow,
                    Location = $"sheet '{name}'",
                    Message = $"{headerIndex} row(s) above the header were treated as metadata and not imported."
                });
            }

            var data = rows.Skip(headerIndex + 1).ToList();
            var lastNonEmpty = -1;
            for (var index = 0; index < data.Count; index++)
            {
                if (data[index].Cells.Any(cell => cell.Length > 0))
                {
                    lastNonEmpty = index;
                }
            }

            var rendered = new List<(List<string> Cells, int RowNumber)>();
            for (var index = 0; index <= lastNonEmpty; index++)
            {
                if (!data[index].Cells.Any(cell => cell.Length > 0))
                {
                    _skippedRows++;
                    continue;
                }

                rendered.Add((data[index].Cells, data[index].RowNumber));
            }

            var width = Math.Max(
                rows[headerIndex].Cells.Count,
                rendered.Count == 0 ? 0 : rendered.Max(row => row.Cells.Count));
            var header = Normalize(rows[headerIndex].Cells, width);
            var items = AppendItems(name, header, rendered);
            _sheets.Add(new SheetDraft(name, header, rendered, items));
        }

        private List<DraftItem> AppendItems(string name, List<string> header, List<(List<string> Cells, int RowNumber)> rows)
        {
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var references = new List<(int Index, ReferenceRole Role)>();
            var idColumn = -1;
            for (var index = 0; index < header.Count; index++)
            {
                if (_inferLinks && ResolveReferenceRole(header[index]) is { } role)
                {
                    references.Add((index, role));
                    continue;
                }

                var key = CanonicalHeader(header[index]);
                if (key.Length > 0 && !columns.ContainsKey(key))
                {
                    columns[key] = index;
                }

                if (idColumn < 0 && IsIdentifierHeader(header[index]))
                {
                    idColumn = index;
                }
            }

            var items = new List<DraftItem>();
            if (idColumn < 0)
            {
                return items;
            }

            foreach (var (cells, rowNumber) in rows)
            {
                var location = $"sheet '{name}' row {rowNumber}";
                var idText = Cell(cells, idColumn);
                if (idText.Length == 0)
                {
                    _checklist.Add(new TraceImportChecklistEntry
                    {
                        Code = TraceImportChecklistCode.MissingIdentifier,
                        Location = location,
                        Message = $"The row at {location} has no id and stays in the table only."
                    });
                    continue;
                }

                var id = TraceIdentity.Normalize(idText);
                var key = TraceIdentity.CreateKey(id);
                if (_seenIds.TryGetValue(key, out var first))
                {
                    _checklist.Add(new TraceImportChecklistEntry
                    {
                        Code = TraceImportChecklistCode.DuplicateIdentifier,
                        Identifier = id,
                        Location = location,
                        Message = $"'{id}' repeats the identifier first imported at {first}; the row stays in the table only."
                    });
                    continue;
                }

                _seenIds[key] = location;
                var kind = ResolveKind(name, id, location, Cell(cells, columns, "kind"));
                var item = new TraceImportItem
                {
                    Id = id,
                    Title = Cell(cells, columns, "title"),
                    Kind = kind
                };
                _items.Add(item);
                var draft = new DraftItem
                {
                    Item = item,
                    Owner = Cell(cells, columns, "owner"),
                    Status = ResolveStatus(id, location, Cell(cells, columns, "status"))
                };
                foreach (var (index, role) in references)
                {
                    foreach (var reference in Cell(cells, index)
                                 .Split(ReferenceSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        draft.References.Add((reference, role));
                    }
                }

                items.Add(draft);
            }

            return items;
        }

        /// <summary>Turns the downstream and test-case identifiers of one row into links.</summary>
        private List<TraceImportLink> ResolveLinks(DraftItem draft, IReadOnlyDictionary<string, TraceNodeKind> kinds)
        {
            var links = new List<TraceImportLink>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (candidate, role) in draft.References)
            {
                var target = ParseReferenceId(candidate);
                if (target.Length == 0)
                {
                    continue;
                }

                var key = TraceIdentity.CreateKey(target);
                if (!kinds.TryGetValue(key, out var targetKind))
                {
                    _checklist.Add(new TraceImportChecklistEntry
                    {
                        Code = TraceImportChecklistCode.UnknownLinkTarget,
                        Identifier = draft.Item.Id,
                        Location = $"item '{draft.Item.Id}'",
                        Message = $"'{draft.Item.Id}' points at the unknown identifier '{target}'; the link was not written."
                    });
                    continue;
                }

                var relation = ResolveRelation(draft.Item, targetKind, role, target);
                if (relation is not { } kind || !seen.Add($"{kind}|{key}"))
                {
                    continue;
                }

                links.Add(new TraceImportLink(kind, target));
            }

            return links;
        }

        private TraceRelationKind? ResolveRelation(
            TraceImportItem source,
            TraceNodeKind targetKind,
            ReferenceRole role,
            string target)
        {
            if (IsTestKind(targetKind))
            {
                return TraceRelationKind.VerifiedBy;
            }

            if (RelationByKinds.TryGetValue((source.Kind, targetKind), out var relation))
            {
                return relation;
            }

            _checklist.Add(new TraceImportChecklistEntry
            {
                Code = TraceImportChecklistCode.UnmappedLinkRelation,
                Identifier = source.Id,
                Location = $"item '{source.Id}'",
                Message = $"No relation rule maps {FormatKind(source.Kind)} to {FormatKind(targetKind)} (column role '{role}'); the link to '{target}' was not written."
            });
            return null;
        }

        private static bool IsTestKind(TraceNodeKind kind) => kind is
            TraceNodeKind.SystemIntegrationTest or
            TraceNodeKind.SystemQualificationTest or
            TraceNodeKind.UnitTest or
            TraceNodeKind.SoftwareIntegrationTest or
            TraceNodeKind.SoftwareQualificationTest;

        /// <summary>Accepts <c>[[ID]]</c>, plain identifiers, and cells that append a title or note.</summary>
        private static string ParseReferenceId(string value)
        {
            var text = TraceIdentity.Normalize(value);
            if (text.Length == 0)
            {
                return string.Empty;
            }

            if (text.StartsWith("[[", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal))
            {
                text = text[2..^2].Trim();
            }

            var cut = text.IndexOfAny([' ', '\t', '(', '（', ':', '：', '[']);
            if (cut > 0)
            {
                text = text[..cut];
            }

            return ReferenceIdPattern.IsMatch(text) ? text : string.Empty;
        }

        private TraceNodeKind ResolveKind(string sheetName, string id, string location, string value)
        {
            if (value.Length > 0)
            {
                if (_kindAliases.TryGetValue(NormalizeKind(value), out var alias))
                {
                    return alias;
                }

                if (TryParseKind(value, out var kind))
                {
                    return kind;
                }

                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.UnknownKind,
                    Identifier = id,
                    Location = location,
                    Message = $"'{value}' is not a known kind; '{id}' was imported as {FormatKind(FallbackKind(sheetName))}."
                });
                return FallbackKind(sheetName);
            }

            return FallbackKind(sheetName);
        }

        private TraceNodeKind FallbackKind(string sheetName)
        {
            if (_sheetKinds.TryGetValue(sheetName, out var configured))
            {
                return configured;
            }

            var normalized = NormalizeKind(sheetName);
            if (ProcessKinds.TryGetValue(normalized, out var processKind))
            {
                return processKind;
            }

            foreach (var (fragment, hinted) in SheetKindHints)
            {
                if (sheetName.Contains(fragment, StringComparison.Ordinal))
                {
                    return hinted;
                }
            }

            foreach (var candidate in Enum.GetValues<TraceNodeKind>())
            {
                if (string.Equals(NormalizeKind(candidate.ToString()), normalized, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return _defaultKind;
        }

        private string? ResolveStatus(string id, string location, string value)
        {
            if (value.Length == 0)
            {
                return null;
            }

            foreach (var candidate in TraceAttributeNames.StatusValues)
            {
                if (string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            _checklist.Add(new TraceImportChecklistEntry
            {
                Code = TraceImportChecklistCode.UnknownStatus,
                Identifier = id,
                Location = location,
                Message = $"'{value}' is not a known status; '{id}' keeps the default draft status."
            });
            return null;
        }

        public TraceImportResult Build()
        {
            if (_skippedRows > 0)
            {
                _checklist.Add(new TraceImportChecklistEntry
                {
                    Code = TraceImportChecklistCode.SkippedEmptyRow,
                    Location = "workbook",
                    Message = $"{_skippedRows} empty row(s) were skipped."
                });
            }

            var kinds = new Dictionary<string, TraceNodeKind>(StringComparer.Ordinal);
            foreach (var item in _items)
            {
                kinds[TraceIdentity.CreateKey(item.Id)] = item.Kind;
            }

            foreach (var sheet in _sheets)
            {
                _blocks.Add($"## {sheet.Name}");
                var lines = new List<string> { FormatRow(sheet.Header) };
                lines.Add($"| {string.Join(" | ", Enumerable.Repeat("---", sheet.Header.Count))} |");
                foreach (var row in sheet.Rows)
                {
                    lines.Add(FormatRow(Normalize(row.Cells, sheet.Header.Count)));
                }

                _blocks.Add(string.Join("\n", lines));
                foreach (var draft in sheet.Items)
                {
                    _blocks.Add(TraceImportDeclaration.Render(
                        draft.Item,
                        draft.Owner,
                        draft.Status,
                        ResolveLinks(draft, kinds)));
                }
            }

            return new TraceImportResult
            {
                SourceFileName = _fileName,
                Markdown = string.Join("\n\n", _blocks) + "\n",
                Items = _items,
                Checklist = _checklist
            };
        }

        private static List<MergeRange> ReadMerges(S.Worksheet worksheet)
        {
            var merges = new List<MergeRange>();
            var mergeCells = worksheet.GetFirstChild<S.MergeCells>();
            if (mergeCells is null)
            {
                return merges;
            }

            foreach (var merge in mergeCells.Elements<S.MergeCell>())
            {
                if (merge.Reference?.Value is not { } reference)
                {
                    continue;
                }

                var parts = reference.Split(':');
                if (!TryParseCellReference(parts[0], out var firstRow, out var firstColumn))
                {
                    continue;
                }

                var lastRow = firstRow;
                var lastColumn = firstColumn;
                if (parts.Length > 1 && !TryParseCellReference(parts[1], out lastRow, out lastColumn))
                {
                    continue;
                }

                if (lastRow < firstRow || lastColumn < firstColumn)
                {
                    continue;
                }

                merges.Add(new MergeRange(firstRow, firstColumn, lastRow, lastColumn));
            }

            return merges;
        }

        private static bool TryParseCellReference(string value, out int row, out int column)
        {
            row = 0;
            column = -1;
            var letters = 0;
            var digits = 0;
            var seenDigit = false;
            foreach (var character in value)
            {
                if (char.IsAsciiLetter(character))
                {
                    if (seenDigit)
                    {
                        return false;
                    }

                    letters++;
                }
                else if (char.IsAsciiDigit(character))
                {
                    seenDigit = true;
                    digits++;
                }
                else
                {
                    return false;
                }
            }

            if (letters == 0 || digits == 0)
            {
                return false;
            }

            column = ColumnIndex(value);
            row = int.Parse(value[letters..], CultureInfo.InvariantCulture);
            return true;
        }

        private (List<(int RowNumber, List<string> Cells)> Rows, int FilledCells) ReadRows(
            S.Worksheet worksheet,
            S.SharedStringTable? sharedStrings,
            List<MergeRange> merges)
        {
            var rows = new List<(int RowNumber, SortedDictionary<int, string> Cells)>();
            var sheetData = worksheet.GetFirstChild<S.SheetData>();
            if (sheetData is null)
            {
                return ([], 0);
            }

            foreach (var row in sheetData.Elements<S.Row>())
            {
                var rowNumber = row.RowIndex?.Value is { } declared
                    ? (int)declared
                    : rows.Count == 0 ? 1 : rows[^1].RowNumber + 1;
                var cells = new SortedDictionary<int, string>();
                foreach (var cell in row.Elements<S.Cell>())
                {
                    var index = ColumnIndex(cell.CellReference?.Value);
                    if (index >= 0)
                    {
                        cells[index] = CellText(cell, sharedStrings);
                    }
                }

                if (!rows.Exists(existing => existing.RowNumber == rowNumber))
                {
                    rows.Add((rowNumber, cells));
                }
            }

            var byNumber = rows.ToDictionary(row => row.RowNumber, row => row.Cells);
            var filled = 0;
            foreach (var range in merges)
            {
                if (!byNumber.TryGetValue(range.FirstRow, out var anchor) ||
                    !anchor.TryGetValue(range.FirstColumn, out var value) ||
                    value.Length == 0)
                {
                    continue;
                }

                for (var rowNumber = range.FirstRow; rowNumber <= range.LastRow; rowNumber++)
                {
                    if (!byNumber.TryGetValue(rowNumber, out var cells))
                    {
                        continue;
                    }

                    for (var column = range.FirstColumn; column <= range.LastColumn; column++)
                    {
                        if (cells.ContainsKey(column))
                        {
                            continue;
                        }

                        cells[column] = value;
                        filled++;
                    }
                }
            }

            var result = new List<(int RowNumber, List<string> Cells)>(rows.Count);
            foreach (var (rowNumber, cells) in rows)
            {
                if (cells.Count == 0)
                {
                    result.Add((rowNumber, []));
                    continue;
                }

                var values = new string[cells.Keys.Max() + 1];
                for (var index = 0; index < values.Length; index++)
                {
                    values[index] = cells.TryGetValue(index, out var value) ? value : string.Empty;
                }

                result.Add((rowNumber, [.. values]));
            }

            return (result, filled);
        }

        private string CellText(S.Cell cell, S.SharedStringTable? sharedStrings)
        {
            var raw = cell.CellValue?.InnerText ?? string.Empty;
            if (cell.DataType?.Value == S.CellValues.SharedString)
            {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
                    sharedStrings is not null &&
                    index >= 0 &&
                    index < sharedStrings.ChildElements.Count)
                {
                    return NormalizeText(sharedStrings.ChildElements[index].InnerText);
                }

                return string.Empty;
            }

            if (cell.DataType?.Value == S.CellValues.InlineString)
            {
                return NormalizeText(cell.InlineString?.InnerText ?? raw);
            }

            if (cell.DataType?.Value == S.CellValues.Boolean)
            {
                return raw == "1" ? "TRUE" : "FALSE";
            }

            if (cell.StyleIndex?.Value is { } style &&
                _dateStyles.Contains(style) &&
                double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) &&
                SerialToDate(serial) is { } date)
            {
                return date.TimeOfDay == TimeSpan.Zero
                    ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }

            return NormalizeText(raw);
        }

        private DateTime? SerialToDate(double serial)
        {
            if (serial < 0 || serial > 2958465)
            {
                return null;
            }

            var origin = _date1904 ? new DateTime(1904, 1, 1) : new DateTime(1899, 12, 30);
            var date = origin.AddDays(serial);
            if (!_date1904 && serial < 60)
            {
                date = date.AddDays(1);
            }

            return date;
        }

        private static int ColumnIndex(string? reference)
        {
            if (string.IsNullOrEmpty(reference))
            {
                return -1;
            }

            var index = 0;
            var letters = 0;
            foreach (var character in reference)
            {
                if (!char.IsAsciiLetter(character))
                {
                    break;
                }

                index = index * 26 + char.ToUpperInvariant(character) - 'A' + 1;
                letters++;
            }

            return letters == 0 ? -1 : index - 1;
        }

        private static List<string> Normalize(List<string> cells, int width)
        {
            var values = cells.Take(width).ToList();
            while (values.Count < width)
            {
                values.Add(string.Empty);
            }

            return values;
        }

        private static string FormatRow(List<string> cells) =>
            $"| {string.Join(" | ", cells.Select(cell =>
                cell.Replace("\n", " ", StringComparison.Ordinal)
                    .Replace("|", "\\|", StringComparison.Ordinal)))} |";

        private static string Cell(List<string> cells, int index) =>
            index < cells.Count ? cells[index] : string.Empty;

        private static string Cell(List<string> cells, IReadOnlyDictionary<string, int> columns, string name) =>
            columns.TryGetValue(name, out var index) ? Cell(cells, index) : string.Empty;

        private static string NormalizeText(string? value) =>
            value is null ? string.Empty : value.Replace('\u00A0', ' ').Trim();

        private static string CanonicalHeader(string value)
        {
            var key = NormalizeText(value);
            return HeaderAliases.TryGetValue(key, out var canonical) ? canonical : key.ToLowerInvariant();
        }

        private static bool TryParseKind(string value, out TraceNodeKind kind)
        {
            kind = default;
            var normalized = NormalizeKind(value);
            if (normalized.Length == 0)
            {
                return false;
            }

            foreach (var candidate in Enum.GetValues<TraceNodeKind>())
            {
                if (string.Equals(NormalizeKind(candidate.ToString()), normalized, StringComparison.Ordinal))
                {
                    kind = candidate;
                    return true;
                }
            }

            return false;
        }

        private static string NormalizeKind(string value) =>
            new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        private static string FormatKind(TraceNodeKind kind)
        {
            var name = kind.ToString();
            var builder = new System.Text.StringBuilder(name.Length + 4);
            for (var index = 0; index < name.Length; index++)
            {
                if (index > 0 && char.IsUpper(name[index]) && !char.IsUpper(name[index - 1]))
                {
                    builder.Append(' ');
                }

                builder.Append(name[index]);
            }

            return builder.ToString();
        }
    }
}
