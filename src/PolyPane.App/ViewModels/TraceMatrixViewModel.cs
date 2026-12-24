using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

/// <summary>
/// Items by process matrix. Every row is one trace item, every column one of the
/// eleven SYS/SWE processes, and a cell only repeats facts the graph already
/// reports: self, coverage, source, gaps and suspect links. There is no score.
/// </summary>
public sealed partial class TraceMatrixViewModel : ObservableObject
{
    /// <summary>Height of one matrix row, mirrored by the fixed row styles in the view.</summary>
    public const double RowHeight = TraceMatrixWindowing.RowHeight;

    private const int ViewportOverscan = 6;

    private readonly Action<string> _selectItem;
    private TraceMatrix _matrix = TraceMatrix.Build(TraceGraph.Empty);
    private double _viewportOffset;
    private double _viewportHeight = 430;

    public TraceMatrixViewModel(Action<string> selectItem)
    {
        _selectItem = selectItem;
    }

    public ObservableCollection<TraceMatrixColumnViewModel> Columns { get; } = [];

    public ObservableCollection<TraceMatrixRowViewModel> Rows { get; } = [];

    /// <summary>The rows inside the viewport; only these are realised by the view.</summary>
    public ObservableCollection<TraceMatrixRowViewModel> VisibleRows { get; } = [];

    [ObservableProperty]
    private double _topSpacerHeight;

    [ObservableProperty]
    private double _bottomSpacerHeight;

    [ObservableProperty]
    private bool _showAllProcesses;

    [ObservableProperty]
    private bool _showOnlyIssues;

    [ObservableProperty]
    private string _summaryText = "No trace items to align.";

    public bool HasRows => Rows.Count > 0;

    public void Update(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        _matrix = TraceMatrix.Build(graph);
        Rebuild();
    }

    /// <summary>Called by the view whenever the matrix body scrolls or resizes.</summary>
    public void SetViewport(double verticalOffset, double viewportHeight)
    {
        _viewportOffset = Math.Max(0, verticalOffset);
        if (viewportHeight > 0)
        {
            _viewportHeight = viewportHeight;
        }

        UpdateWindow();
    }

    partial void OnShowAllProcessesChanged(bool value) => Rebuild();

    partial void OnShowOnlyIssuesChanged(bool value) => Rebuild();

    private void Rebuild()
    {
        var processes = ShowAllProcesses ? _matrix.Processes : _matrix.ActiveProcesses;

        Columns.Clear();
        foreach (var process in processes)
        {
            Columns.Add(new TraceMatrixColumnViewModel(process));
        }

        Rows.Clear();
        foreach (var row in _matrix.Rows)
        {
            if (ShowOnlyIssues && !row.HasGap && !row.HasSuspect)
            {
                continue;
            }

            Rows.Add(new TraceMatrixRowViewModel(row, processes, _selectItem));
        }

        var gapCells = _matrix.Rows.Sum(row => row.Cells.Count(cell => cell.HasGap));
        var suspectCells = _matrix.Rows.Sum(row => row.Cells.Count(cell => cell.IsSuspect));
        var shown = ShowOnlyIssues ? $" of {_matrix.Rows.Count}" : string.Empty;
        SummaryText = _matrix.Rows.Count == 0
            ? "No trace items to align."
            : $"{Rows.Count}{shown} item(s) · {processes.Count}/{_matrix.Processes.Count} process columns · " +
              $"{gapCells} gap cell(s) · {suspectCells} suspect cell(s)";
        OnPropertyChanged(nameof(HasRows));
        UpdateWindow();
    }

    /// <summary>Keeps only the rows the viewport can show, padded by an overscan band.</summary>
    private void UpdateWindow()
    {
        var window = TraceMatrixWindowing.Compute(
            Rows.Count,
            _viewportOffset,
            _viewportHeight,
            ViewportOverscan);
        var first = window.First;
        var count = window.Count;

        if (VisibleRows.Count == count && TopSpacerHeight == first * RowHeight)
        {
            var unchanged = true;
            for (var index = 0; index < count; index++)
            {
                if (!ReferenceEquals(VisibleRows[index], Rows[first + index]))
                {
                    unchanged = false;
                    break;
                }
            }

            if (unchanged)
            {
                return;
            }
        }

        VisibleRows.Clear();
        for (var index = 0; index < count; index++)
        {
            VisibleRows.Add(Rows[first + index]);
        }

        TopSpacerHeight = first * RowHeight;
        BottomSpacerHeight = Math.Max(0, (Rows.Count - first - count) * RowHeight);
    }
}

public sealed class TraceMatrixColumnViewModel
{
    public TraceMatrixColumnViewModel(string process)
    {
        Process = process;
        Title = VModelStations.TitleOf(process);
    }

    public string Process { get; }

    public string Title { get; }
}

public sealed class TraceMatrixRowViewModel
{
    public TraceMatrixRowViewModel(
        TraceMatrixRow row,
        IReadOnlyList<string> processes,
        Action<string> selectItem)
    {
        Id = row.Node.Id;
        Title = row.Node.DisplayTitle;
        KindText = TraceNodeViewModel.FormatKind(row.Node.Kind);
        Cells = [.. processes.Select(process => new TraceMatrixCellViewModel(row[process], row.Node.Id))];
        HasGap = row.HasGap;
        HasSuspect = row.HasSuspect;
        ToolTip = $"{Id} · {KindText} · {Title}";
        SelectCommand = new RelayCommand(() => selectItem(Id));
    }

    public string Id { get; }

    public string Title { get; }

    public string KindText { get; }

    public bool HasGap { get; }

    public bool HasSuspect { get; }

    public string ToolTip { get; }

    public IReadOnlyList<TraceMatrixCellViewModel> Cells { get; }

    public IRelayCommand SelectCommand { get; }
}

public sealed class TraceMatrixCellViewModel
{
    public TraceMatrixCellViewModel(TraceMatrixCell cell, string itemId)
    {
        Text = FormatGlyph(cell);
        IsEmpty = cell.IsEmpty;
        IsSelf = cell.IsSelf;
        HasGap = cell.HasGap;
        IsSuspect = cell.IsSuspect;
        ToolTip = Describe(cell, itemId);
    }

    public string Text { get; }

    public bool IsEmpty { get; }

    public bool IsSelf { get; }

    public bool HasGap { get; }

    public bool IsSuspect { get; }

    public string ToolTip { get; }

    private static string FormatGlyph(TraceMatrixCell cell)
    {
        var text = cell.IsSelf ? "•" : string.Empty;
        if (cell.IsCoverage && cell.IsSource)
        {
            text += "↔";
        }
        else if (cell.IsCoverage)
        {
            text += "→";
        }
        else if (cell.IsSource)
        {
            text += "←";
        }

        if (cell.HasGap)
        {
            text += "!";
        }

        if (cell.IsSuspect)
        {
            text += "?";
        }

        return text;
    }

    private static string Describe(TraceMatrixCell cell, string itemId)
    {
        if (cell.IsEmpty)
        {
            return $"{itemId} · {cell.Process}: no alignment";
        }

        var parts = new List<string>();
        if (cell.IsSelf)
        {
            parts.Add("self");
        }

        if (cell.IsCoverage)
        {
            parts.Add("covers");
        }

        if (cell.IsSource)
        {
            parts.Add("source");
        }

        var text = string.Join(" + ", parts);
        if (cell.RelationKinds.Count > 0)
        {
            text += " · " + string.Join(", ", cell.RelationKinds.Select(kind => kind.ToDeclarationName()));
        }

        if (cell.HasGap)
        {
            text += " · gap: " + string.Join(", ", cell.Gaps);
        }

        if (cell.IsSuspect)
        {
            text += " · suspect link";
        }

        return $"{itemId} · {cell.Process}: {text}";
    }
}
