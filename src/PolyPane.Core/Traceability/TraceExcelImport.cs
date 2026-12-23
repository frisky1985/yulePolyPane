using System.Globalization;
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

        private readonly string _fileName;
        private readonly TraceNodeKind _defaultKind;
        private readonly HashSet<uint> _dateStyles;
        private readonly bool _date1904;
        private readonly Dictionary<string, TraceNodeKind> _sheetKinds;
        private readonly Dictionary<string, TraceNodeKind> _kindAliases;
        private readonly List<string> _blocks = [];
        private readonly List<TraceImportItem> _items = [];
        private readonly List<TraceImportChecklistEntry> _checklist = [];
        private readonly Dictionary<string, string> _seenIds = new(StringComparer.Ordinal);
        private int _skippedRows;

        public Converter(
            string fileName,
            TraceExcelImportOptions options,
            HashSet<uint> dateStyles,
            bool date1904)
        {
            _fileName = fileName;
            _defaultKind = options.DefaultKind;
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
            if (worksheet.GetFirstChild<S.MergeCells>() is { HasChildren: true })
            {
                ReportUnsupported(name, "it uses merged cells");
                return;
            }

            var rows = ReadRows(worksheet, sharedStrings);
            var headerIndex = rows.FindIndex(row => row.Any(cell => cell.Length > 0));
            if (headerIndex < 0)
            {
                ReportUnsupported(name, "it is empty");
                return;
            }

            var data = rows.Skip(headerIndex + 1).ToList();
            var lastNonEmpty = -1;
            for (var index = 0; index < data.Count; index++)
            {
                if (data[index].Any(cell => cell.Length > 0))
                {
                    lastNonEmpty = index;
                }
            }

            var rendered = new List<(List<string> Cells, int RowNumber)>();
            for (var index = 0; index <= lastNonEmpty; index++)
            {
                if (!data[index].Any(cell => cell.Length > 0))
                {
                    _skippedRows++;
                    continue;
                }

                rendered.Add((data[index], headerIndex + index + 2));
            }

            var width = Math.Max(
                rows[headerIndex].Count,
                rendered.Count == 0 ? 0 : rendered.Max(row => row.Cells.Count));
            var header = Normalize(rows[headerIndex], width);
            _blocks.Add($"## {name}");
            var lines = new List<string> { FormatRow(header) };
            lines.Add($"| {string.Join(" | ", Enumerable.Repeat("---", width))} |");
            foreach (var row in rendered)
            {
                lines.Add(FormatRow(Normalize(row.Cells, width)));
            }

            _blocks.Add(string.Join("\n", lines));
            AppendItems(name, header, rendered);
        }

        private void AppendItems(string name, List<string> header, List<(List<string> Cells, int RowNumber)> rows)
        {
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < header.Count; index++)
            {
                var key = CanonicalHeader(header[index]);
                if (key.Length > 0 && !columns.ContainsKey(key))
                {
                    columns[key] = index;
                }
            }

            if (!columns.TryGetValue("id", out var idColumn))
            {
                return;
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
                var owner = Cell(cells, columns, "owner");
                var status = ResolveStatus(id, location, Cell(cells, columns, "status"));
                var item = new TraceImportItem
                {
                    Id = id,
                    Title = Cell(cells, columns, "title"),
                    Kind = kind
                };
                _items.Add(item);
                _blocks.Add(TraceImportDeclaration.Render(item, owner, status));
            }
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

            return new TraceImportResult
            {
                SourceFileName = _fileName,
                Markdown = string.Join("\n\n", _blocks) + "\n",
                Items = _items,
                Checklist = _checklist
            };
        }

        private List<List<string>> ReadRows(S.Worksheet worksheet, S.SharedStringTable? sharedStrings)
        {
            var rows = new List<List<string>>();
            var sheetData = worksheet.GetFirstChild<S.SheetData>();
            if (sheetData is null)
            {
                return rows;
            }

            foreach (var row in sheetData.Elements<S.Row>())
            {
                var cells = new Dictionary<int, string>();
                foreach (var cell in row.Elements<S.Cell>())
                {
                    var index = ColumnIndex(cell.CellReference?.Value);
                    if (index >= 0)
                    {
                        cells[index] = CellText(cell, sharedStrings);
                    }
                }

                if (cells.Count == 0)
                {
                    rows.Add([]);
                    continue;
                }

                var values = new string[cells.Keys.Max() + 1];
                for (var index = 0; index < values.Length; index++)
                {
                    values[index] = cells.TryGetValue(index, out var value) ? value : string.Empty;
                }

                rows.Add([.. values]);
            }

            return rows;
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
