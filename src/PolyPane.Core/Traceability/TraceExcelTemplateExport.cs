using System.Security.Cryptography;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Traceability;

public sealed record TraceExcelTemplateExportResult
{
    public required string Path { get; init; }
    public required string Hash { get; init; }
    public int NodeCount { get; init; }
    public int LinkCount { get; init; }
    public int SheetCount { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Fills a copy of a user-supplied .xlsx template with the nodes and links of a
/// trace graph. The Markdown workspace stays the source of truth: the template is
/// only read, every change lands in the copy, and the copy is marked so the
/// importer can tell an export from an authored workbook.
/// </summary>
public static class TraceExcelTemplateExporter
{
    /// <summary>Written into the package keywords; the importer warns when it sees it.</summary>
    public const string CopyMarker = "polypane-export";

    public static TraceExcelTemplateExportResult ExportFile(
        string templatePath,
        string targetPath,
        TraceGraph graph)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templatePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(graph);
        if (string.Equals(
                Path.GetFullPath(templatePath),
                Path.GetFullPath(targetPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The template is read-only; export to a different path.",
                nameof(targetPath));
        }

        var target = Path.GetFullPath(targetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(templatePath, target, overwrite: true);
        using var document = SpreadsheetDocument.Open(target, true);
        return Fill(document, graph, target);
    }

    /// <summary>Fills an already-open copy; the caller owns the stream and the template.</summary>
    public static TraceExcelTemplateExportResult Export(Stream copy, TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(graph);
        using var document = SpreadsheetDocument.Open(copy, true);
        return Fill(document, graph, string.Empty);
    }

    private static TraceExcelTemplateExportResult Fill(SpreadsheetDocument document, TraceGraph graph, string path)
    {
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidOperationException("The template has no workbook part.");
        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable;
        var nodesByKind = graph.Nodes
            .GroupBy(node => node.Kind)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<TraceNode>)[.. group
                    .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal)]);
        var relationsBySource = graph.Relations
            .Where(relation => relation.Status != TraceLinkStatus.Retracted)
            .GroupBy(relation => TraceIdentity.CreateKey(relation.From), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<TraceRelation>)[.. group], StringComparer.Ordinal);

        var notes = new List<string>();
        var writtenKinds = new HashSet<TraceNodeKind>();
        var sheets = workbookPart.Workbook.Sheets?.Elements<S.Sheet>().ToList() ?? [];
        var sheetCount = 0;
        var nodeCount = 0;
        var linkCount = 0;

        foreach (var sheet in sheets)
        {
            if (sheet.Id?.Value is not { } relationshipId ||
                workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart ||
                worksheetPart.Worksheet is not { } worksheet)
            {
                continue;
            }

            var name = sheet.Name?.Value ?? $"Sheet {sheet.SheetId?.Value}";
            if (TraceExcelLayout.HintKind(name) is not { } nodeKind)
            {
                notes.Add($"Sheet '{name}' has no known node kind in its name and was left untouched.");
                continue;
            }

            var sheetData = worksheet.GetFirstChild<S.SheetData>();
            if (sheetData is null)
            {
                notes.Add($"Sheet '{name}' has no sheet data and was left untouched.");
                continue;
            }

            var rows = ReadRows(sheetData, sharedStrings);
            var header = rows.FirstOrDefault(row => row.Cells.Any(cell =>
                TraceExcelLayout.ResolveRole(cell) == TraceExcelColumnRole.Identifier));
            if (header is null)
            {
                notes.Add($"Sheet '{name}' has no identifier column and was left untouched.");
                continue;
            }

            if (!writtenKinds.Add(nodeKind))
            {
                notes.Add($"Sheet '{name}' repeats {nodeKind}; only the first sheet of that kind was filled.");
                continue;
            }

            var columns = MapColumns(header.Cells);
            var nodes = nodesByKind.TryGetValue(nodeKind, out var list) ? list : [];
            ClearData(rows, header.RowNumber);
            if (nodes.Count > 0)
            {
                WriteNodes(sheetData, rows, header, columns, nodes, relationsBySource, ref nodeCount, ref linkCount);
            }

            sheetCount++;
        }

        var hash = ComputeHash(graph);
        MarkPackage(document, hash, nodeCount, linkCount);

        foreach (var (kind, list) in nodesByKind
                     .OrderBy(pair => TraceProcessRules.DefaultProcessFor(pair.Key) ?? string.Empty, StringComparer.Ordinal))
        {
            if (!writtenKinds.Contains(kind))
            {
                notes.Add($"No worksheet matched {kind}; {list.Count} node(s) were not written.");
            }
        }

        return new TraceExcelTemplateExportResult
        {
            Path = path,
            Hash = hash,
            NodeCount = nodeCount,
            LinkCount = linkCount,
            SheetCount = sheetCount,
            Notes = notes
        };
    }

    private sealed record RowData(uint RowNumber, S.Row Row, List<string> Cells, List<uint?> Styles);

    private static List<RowData> ReadRows(S.SheetData sheetData, S.SharedStringTable? sharedStrings)
    {
        var rows = new List<RowData>();
        foreach (var row in sheetData.Elements<S.Row>())
        {
            var rowNumber = row.RowIndex?.Value ?? (rows.Count == 0 ? 1u : rows[^1].RowNumber + 1);
            var cells = new SortedDictionary<int, (string Text, uint? Style)>();
            foreach (var cell in row.Elements<S.Cell>())
            {
                var index = TraceExcelLayout.ColumnIndex(cell.CellReference?.Value);
                if (index >= 0)
                {
                    cells[index] = (CellText(cell, sharedStrings), cell.StyleIndex?.Value);
                }
            }

            if (cells.Count == 0)
            {
                rows.Add(new RowData(rowNumber, row, [], []));
                continue;
            }

            var width = cells.Keys.Max() + 1;
            var texts = new string[width];
            var styles = new uint?[width];
            for (var index = 0; index < width; index++)
            {
                texts[index] = cells.TryGetValue(index, out var cell) ? cell.Text : string.Empty;
                styles[index] = cells.TryGetValue(index, out var styled) ? styled.Style : null;
            }

            rows.Add(new RowData(rowNumber, row, [.. texts], [.. styles]));
        }

        return rows;
    }

    private static string CellText(S.Cell cell, S.SharedStringTable? sharedStrings)
    {
        var raw = cell.CellValue?.InnerText ?? string.Empty;
        if (cell.DataType?.Value == S.CellValues.SharedString)
        {
            return int.TryParse(raw, out var index) &&
                   sharedStrings is not null &&
                   index >= 0 &&
                   index < sharedStrings.ChildElements.Count
                ? Normalize(sharedStrings.ChildElements[index].InnerText)
                : string.Empty;
        }

        if (cell.DataType?.Value == S.CellValues.InlineString)
        {
            return Normalize(cell.InlineString?.InnerText ?? raw);
        }

        return Normalize(raw);
    }

    private static string Normalize(string? value) =>
        value is null ? string.Empty : value.Replace('\u00A0', ' ').Trim();

    private static Dictionary<TraceExcelColumnRole, int> MapColumns(List<string> header)
    {
        var columns = new Dictionary<TraceExcelColumnRole, int>();
        for (var index = 0; index < header.Count; index++)
        {
            if (TraceExcelLayout.ResolveRole(header[index]) is { } role && !columns.ContainsKey(role))
            {
                columns[role] = index;
            }
        }

        return columns;
    }

    /// <summary>Empties the rows below the header so template sample data never leaks into the export.</summary>
    private static void ClearData(List<RowData> rows, uint headerRowNumber)
    {
        foreach (var row in rows.Where(row => row.RowNumber > headerRowNumber))
        {
            foreach (var cell in row.Row.Elements<S.Cell>())
            {
                cell.CellValue = null;
                cell.InlineString = null;
                cell.DataType = null;
            }
        }
    }

    private static void WriteNodes(
        S.SheetData sheetData,
        List<RowData> rows,
        RowData header,
        Dictionary<TraceExcelColumnRole, int> columns,
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyDictionary<string, IReadOnlyList<TraceRelation>> relationsBySource,
        ref int nodeCount,
        ref int linkCount)
    {
        var dataRows = rows.Where(row => row.RowNumber > header.RowNumber).ToList();
        var styleByColumn = new Dictionary<int, uint?>();
        for (var column = 0; column < header.Cells.Count; column++)
        {
            var templateStyle = dataRows.Count > 0 && column < dataRows[0].Styles.Count
                ? dataRows[0].Styles[column]
                : null;
            styleByColumn[column] = templateStyle ?? (column < header.Styles.Count ? header.Styles[column] : null);
        }

        var lastRowNumber = rows.Count == 0 ? header.RowNumber : rows.Max(row => row.RowNumber);
        for (var index = 0; index < nodes.Count; index++)
        {
            S.Row row;
            if (index < dataRows.Count)
            {
                row = dataRows[index].Row;
            }
            else
            {
                lastRowNumber++;
                row = new S.Row { RowIndex = lastRowNumber };
                sheetData.AppendChild(row);
            }

            var node = nodes[index];
            var outgoing = relationsBySource.TryGetValue(TraceIdentity.CreateKey(node.Id), out var related)
                ? related
                : [];
            var values = new Dictionary<TraceExcelColumnRole, string>
            {
                [TraceExcelColumnRole.Identifier] = node.Id,
                [TraceExcelColumnRole.Title] = node.Title,
                [TraceExcelColumnRole.Kind] = node.Kind.ToString(),
                [TraceExcelColumnRole.Owner] = node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty,
                [TraceExcelColumnRole.Status] = node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty,
                [TraceExcelColumnRole.Verification] = node.GetAttribute(TraceAttributeNames.Verification) ?? string.Empty,
                [TraceExcelColumnRole.Result] = node.GetAttribute(TraceAttributeNames.Result) ?? string.Empty
            };
            var downstream = JoinTargets(outgoing.Where(relation => relation.Kind is
                TraceRelationKind.Refines or TraceRelationKind.AllocatedTo or TraceRelationKind.Implements));
            var tests = JoinTargets(outgoing.Where(relation => relation.Kind == TraceRelationKind.VerifiedBy));
            values[TraceExcelColumnRole.Downstream] = downstream;
            values[TraceExcelColumnRole.TestCase] = tests;

            foreach (var (role, column) in columns)
            {
                if (!values.TryGetValue(role, out var value) || value.Length == 0)
                {
                    continue;
                }

                var cell = EnsureCell(row, column, styleByColumn.GetValueOrDefault(column));
                SetInlineText(cell, value);
            }

            nodeCount++;
            linkCount += CountTargets(downstream) + CountTargets(tests);
        }
    }

    private static string JoinTargets(IEnumerable<TraceRelation> relations)
    {
        var targets = relations
            .Select(relation => TraceIdentity.Normalize(relation.To))
            .Where(target => target.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(target => TraceIdentity.CreateKey(target), StringComparer.Ordinal)
            .ToList();
        return string.Join("; ", targets);
    }

    private static int CountTargets(string joined) =>
        joined.Length == 0 ? 0 : joined.Split("; ", StringSplitOptions.RemoveEmptyEntries).Length;

    private static S.Cell EnsureCell(S.Row row, int column, uint? style)
    {
        foreach (var cell in row.Elements<S.Cell>())
        {
            if (TraceExcelLayout.ColumnIndex(cell.CellReference?.Value) == column)
            {
                if (style is not null)
                {
                    cell.StyleIndex = style.Value;
                }

                return cell;
            }
        }

        var reference = $"{TraceExcelLayout.ColumnName(column)}{row.RowIndex?.Value ?? 0}";
        var created = new S.Cell { CellReference = reference };
        if (style is not null)
        {
            created.StyleIndex = style.Value;
        }

        var next = row.Elements<S.Cell>().FirstOrDefault(cell =>
            TraceExcelLayout.ColumnIndex(cell.CellReference?.Value) > column);
        if (next is null)
        {
            row.AppendChild(created);
        }
        else
        {
            created.InsertBeforeSelf(next);
        }

        return created;
    }

    private static void SetInlineText(S.Cell cell, string value)
    {
        cell.CellValue = null;
        cell.InlineString = null;
        cell.DataType = S.CellValues.InlineString;
        cell.InlineString = new S.InlineString(new S.Text(value));
    }

    private static string ComputeHash(TraceGraph graph)
    {
        var builder = new StringBuilder();
        foreach (var node in graph.Nodes.OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal))
        {
            builder.Append(node.Id).Append('|')
                .Append(node.Kind).Append('|')
                .Append(node.Title).Append('|')
                .Append(node.GetAttribute(TraceAttributeNames.Owner)).Append('|')
                .Append(node.GetAttribute(TraceAttributeNames.Status)).Append('\n');
        }

        foreach (var relation in graph.Relations
                     .Where(relation => relation.Status != TraceLinkStatus.Retracted)
                     .OrderBy(relation => TraceIdentity.CreateKey(relation.From), StringComparer.Ordinal)
                     .ThenBy(relation => relation.Kind)
                     .ThenBy(relation => TraceIdentity.CreateKey(relation.To), StringComparer.Ordinal))
        {
            builder.Append(relation.From).Append("->")
                .Append(relation.To).Append(':')
                .Append(relation.Kind.ToDeclarationName()).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }

    private static void MarkPackage(SpreadsheetDocument document, string hash, int nodes, int links)
    {
        var properties = document.PackageProperties;
        var keywords = properties.Keywords ?? string.Empty;
        if (!keywords.Contains(CopyMarker, StringComparison.OrdinalIgnoreCase))
        {
            properties.Keywords = keywords.Length == 0 ? CopyMarker : $"{keywords}; {CopyMarker}";
        }

        properties.Description = $"PolyPane trace export · {nodes} nodes · {links} links · sha256:{hash}";
        properties.LastModifiedBy = "PolyPane";
        properties.Modified = DateTime.UtcNow;
    }
}
