using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PolyPane.Core.Models;
using PolyPane.Core.Services;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PolyPane.Core.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "PolyPane.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string CreateDirectory(string relativePath)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public string WriteFile(string relativePath, string contents = "")
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class WordDocxBuilder
{
    public static string Create(string path, params OpenXmlElement[] bodyElements)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        mainPart.Document = new W.Document(new W.Body(bodyElements));
        mainPart.Document.Save();
        return path;
    }

    public static W.Paragraph Paragraph(string text, string? styleId = null)
    {
        var paragraph = new W.Paragraph();
        if (styleId is not null)
        {
            paragraph.Append(new W.ParagraphProperties(new W.ParagraphStyleId { Val = styleId }));
        }

        paragraph.Append(new W.Run(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        return paragraph;
    }

    public static W.Paragraph Heading(string text, int level) => Paragraph(text, $"Heading{level}");

    public static W.Paragraph NumberedParagraph(string text) => new(
        new W.ParagraphProperties(new W.NumberingProperties(
            new W.NumberingLevelReference { Val = 0 },
            new W.NumberingId { Val = 1 })),
        new W.Run(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));

    public static W.Paragraph DrawingParagraph() => new(new W.Run(new W.Drawing()));

    public static W.Paragraph EmptyParagraph() => new();

    public static W.Table Table(params string[][] rows)
    {
        var table = new W.Table();
        foreach (var values in rows)
        {
            var row = new W.TableRow();
            foreach (var value in values)
            {
                row.Append(new W.TableCell(new W.Paragraph(
                    new W.Run(new W.Text(value) { Space = SpaceProcessingModeValues.Preserve }))));
            }

            table.Append(row);
        }

        return table;
    }

    public static W.Table TableWithMergedCells()
    {
        var table = new W.Table(
            new W.TableRow(
                new W.TableCell(
                    new W.TableCellProperties(new W.GridSpan { Val = 2 }),
                    new W.Paragraph(new W.Run(new W.Text("Merged")))),
                new W.TableCell(new W.Paragraph(new W.Run(new W.Text("Tail"))))));
        return table;
    }
}

internal static class ExcelWorkbookBuilder
{
    public static string Create(string path, params (string Name, string[][] Rows)[] sheets) =>
        Create(path, null, sheets);

    public static string CreateMerged(string path, string mergeReference, params (string Name, string[][] Rows)[] sheets) =>
        Create(path, mergeReference, sheets);

    /// <summary>Builds a sheet whose second column is a date-formatted serial value.</summary>
    public static string CreateWithDates(string path, string sheetName, params (string Name, double Serial)[] rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());
        var sharedPart = workbookPart.AddNewPart<SharedStringTablePart>();
        sharedPart.SharedStringTable = new S.SharedStringTable();
        var sharedIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new S.SheetData();
        var header = new S.Row { RowIndex = 1 };
        header.Append(TextCell("A1", "Milestone"));
        header.Append(TextCell("B1", "Due"));
        sheetData.Append(header);
        uint rowIndex = 2;
        foreach (var (name, serial) in rows)
        {
            var row = new S.Row { RowIndex = rowIndex };
            row.Append(TextCell($"A{rowIndex}", name));
            row.Append(new S.Cell
            {
                CellReference = $"B{rowIndex}",
                StyleIndex = 1,
                CellValue = new S.CellValue(serial.ToString(CultureInfo.InvariantCulture))
            });
            sheetData.Append(row);
            rowIndex++;
        }

        worksheetPart.Worksheet = new S.Worksheet(sheetData);
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = new S.Stylesheet(
            new S.Fonts(new S.Font()),
            new S.Fills(new S.Fill()),
            new S.Borders(new S.Border()),
            new S.CellStyleFormats(new S.CellFormat()),
            new S.CellFormats(
                new S.CellFormat(),
                new S.CellFormat { NumberFormatId = 14, ApplyNumberFormat = true }));
        stylesPart.Stylesheet.Save();
        sheets.Append(new S.Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1,
            Name = sheetName
        });
        workbookPart.Workbook.Save();
        return path;

        S.Cell TextCell(string reference, string value) => new()
        {
            CellReference = reference,
            DataType = S.CellValues.SharedString,
            CellValue = new S.CellValue(SharedIndex(value).ToString(CultureInfo.InvariantCulture))
        };

        int SharedIndex(string value)
        {
            if (sharedIndex.TryGetValue(value, out var existing))
            {
                return existing;
            }

            var index = sharedIndex.Count;
            sharedIndex[value] = index;
            sharedPart.SharedStringTable.AppendChild(new S.SharedStringItem(new S.Text(value)));
            return index;
        }
    }

    private static string Create(
        string path,
        string? mergeReference,
        (string Name, string[][] Rows)[] sheets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();
        var sheetsElement = workbookPart.Workbook.AppendChild(new S.Sheets());
        var sharedPart = workbookPart.AddNewPart<SharedStringTablePart>();
        sharedPart.SharedStringTable = new S.SharedStringTable();
        var sharedIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        uint sheetId = 1;
        var first = true;
        foreach (var (name, rows) in sheets)
        {
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var sheetData = new S.SheetData();
            for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
            {
                var row = new S.Row { RowIndex = (uint)(rowIndex + 1) };
                for (var column = 0; column < rows[rowIndex].Length; column++)
                {
                    if (rows[rowIndex][column].Length == 0)
                    {
                        continue;
                    }

                    row.Append(new S.Cell
                    {
                        CellReference = $"{ColumnName(column)}{rowIndex + 1}",
                        DataType = S.CellValues.SharedString,
                        CellValue = new S.CellValue(SharedIndex(rows[rowIndex][column]).ToString())
                    });
                }

                sheetData.Append(row);
            }

            worksheetPart.Worksheet = new S.Worksheet(sheetData);
            if (first && mergeReference is not null)
            {
                worksheetPart.Worksheet.Append(new S.MergeCells(new S.MergeCell { Reference = mergeReference }));
            }

            first = false;
            sheetsElement.Append(new S.Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = name
            });
        }

        workbookPart.Workbook.Save();
        return path;

        int SharedIndex(string value)
        {
            if (sharedIndex.TryGetValue(value, out var existing))
            {
                return existing;
            }

            var index = sharedIndex.Count;
            sharedIndex[value] = index;
            sharedPart.SharedStringTable.AppendChild(new S.SharedStringItem(new S.Text(value)));
            return index;
        }
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        index++;
        while (index > 0)
        {
            var remainder = (index - 1) % 26;
            name = (char)('A' + remainder) + name;
            index = (index - 1) / 26;
        }

        return name;
    }
}

internal sealed class DelegateConflictResolver : IConflictResolver
{
    private readonly Func<FileConflict, ConflictDecision> _resolve;

    public DelegateConflictResolver(Func<FileConflict, ConflictDecision> resolve)
    {
        _resolve = resolve;
    }

    public int CallCount { get; private set; }

    public ValueTask<ConflictDecision> ResolveAsync(FileConflict conflict, CancellationToken cancellationToken = default)
    {
        CallCount++;
        return ValueTask.FromResult(_resolve(conflict));
    }
}

internal sealed class RecordingTrashService : ITrashService
{
    private readonly string _trashDirectory;

    public RecordingTrashService(string trashDirectory)
    {
        _trashDirectory = trashDirectory;
        Directory.CreateDirectory(_trashDirectory);
    }

    public List<string> Paths { get; } = [];
    public List<string> TrashedPaths { get; } = [];

    public Task MoveToTrashAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Paths.Add(path);
        var destination = Path.Combine(_trashDirectory, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(path));
        if (Directory.Exists(path))
        {
            Directory.Move(path, destination);
        }
        else
        {
            File.Move(path, destination);
        }

        TrashedPaths.Add(destination);
        return Task.CompletedTask;
    }
}

internal sealed class UnusedTrashService : ITrashService
{
    public Task MoveToTrashAsync(string path, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This test did not expect to use the trash service.");
}

internal sealed class ListProgress : IProgress<OperationProgress>
{
    public List<OperationProgress> Values { get; } = [];

    public void Report(OperationProgress value) => Values.Add(value);
}
