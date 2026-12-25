using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

public enum TraceTestCoverageState
{
    Verified,
    Suspect,
    Missing,
    Retracted,
    Inspection
}

/// <summary>One cell of the requirement-by-test matrix.</summary>
public sealed class TraceTestCoverageCellViewModel
{
    public required string RowId { get; init; }
    public required string TestId { get; init; }
    public required TraceTestCoverageState State { get; init; }
    public required string Glyph { get; init; }
    public required IBrush Background { get; init; }
    public required IBrush Foreground { get; init; }
    public required string ToolTip { get; init; }
    public required IRelayCommand SelectCommand { get; init; }
}

public sealed class TraceTestCoverageColumnViewModel
{
    public required string TestId { get; init; }
    public required string LevelText { get; init; }
    public required string ProcessText { get; init; }
}

public sealed partial class TraceTestCoverageRowViewModel : ObservableObject
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string ProcessText { get; init; }
    public required string KindText { get; init; }
    public required Thickness Indent { get; init; }
    public required TraceTestCoverageState State { get; init; }
    public required string StatusText { get; init; }
    public required IBrush StatusForeground { get; init; }
    public required IBrush StatusBackground { get; init; }
    public required IReadOnlyList<TraceTestCoverageCellViewModel> Cells { get; init; }

    /// <summary>Raised when the batch checkbox changes, so the rail can recompute.</summary>
    public Action? SelectionChanged { get; init; }

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private bool _showSelection;

    partial void OnIsCheckedChanged(bool value) => SelectionChanged?.Invoke();
}

public sealed partial class TraceTestCoverageFocusOptionViewModel : ObservableObject
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required IRelayCommand SelectCommand { get; init; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed class TraceTestCoverageChainCardViewModel
{
    public required string Id { get; init; }
    public required string KindText { get; init; }
    public required string StateText { get; init; }
    public required IBrush BorderColor { get; init; }
    public required IBrush Background { get; init; }
}

public sealed class TraceTestCoverageStageViewModel
{
    public required string Name { get; init; }
    public required ObservableCollection<TraceTestCoverageChainCardViewModel> Items { get; init; }
}

public sealed partial class TraceLinkHistoryEntryViewModel : ObservableObject
{
    public required string Id { get; init; }
    public required string Summary { get; init; }
    public required string Detail { get; init; }
    public required bool CanUndo { get; init; }
    public required string UndoToolTip { get; init; }
    public required IRelayCommand UndoCommand { get; init; }

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// Prototype of the "requirements by verification tests" surface: a matrix that shows
/// every verified_by relation as a cell, plus a focused chain for the selected
/// requirement. Link editing writes verified_by through <see cref="EditLink"/>.
/// </summary>
public sealed partial class TraceTestCoverageViewModel : ObservableObject
{
    private static readonly IBrush VerifiedBrush = Brush("#107C10");
    private static readonly IBrush SuspectBrush = Brush("#9A6700");
    private static readonly IBrush MissingBrush = Brush("#C42B1C");
    private static readonly IBrush MutedBrush = Brush("#8A8A8A");
    private static readonly IBrush VerifiedTint = Brush("#1F107C10");
    private static readonly IBrush SuspectTint = Brush("#1F9A6700");
    private static readonly IBrush MissingTint = Brush("#1FC42B1C");
    private static readonly IBrush MutedTint = Brush("#1F8A8A8A");
    private static readonly IBrush TransparentBrush = Brushes.Transparent;

    private TraceGraph _graph = TraceGraph.Empty;
    private IReadOnlyList<TraceTestCoverageRowViewModel> _allRows = [];
    private IReadOnlyList<TraceTestCoverageColumnViewModel> _columns = [];
    private string _selectedRowId = string.Empty;
    private string _selectedTestId = string.Empty;

    /// <summary>Set by the explorer; the argument is <c>remove</c>.</summary>
    public Func<TraceTestCoverageRowViewModel, TraceRelationKind, string, bool, Task>? EditLink { get; set; }

    /// <summary>Set by the explorer; batch edit of <c>verified_by</c> for several rows.</summary>
    public Func<IReadOnlyList<string>, string, bool, Task>? EditLinks { get; set; }

    /// <summary>Set by the explorer; restores the newest snapshotted file text.</summary>
    public Func<Task>? UndoEdit { get; set; }

    /// <summary>Set by the explorer; the argument is the id of the snapshot to restore.</summary>
    public Func<string, Task>? UndoEditEntry { get; set; }

    /// <summary>Set by the explorer; restores several snapshots in the given order.</summary>
    public Func<IReadOnlyList<string>, Task>? UndoEditEntries { get; set; }

    [RelayCommand]
    private async Task UndoSelectedAsync()
    {
        if (UndoEditEntries is null)
        {
            return;
        }

        var ids = History.Where(entry => entry.IsChecked).Select(entry => entry.Id).ToList();
        if (ids.Count > 0)
        {
            await UndoEditEntries(ids);
        }
    }

    public ObservableCollection<TraceLinkHistoryEntryViewModel> History { get; } = [];

    public bool HasHistory => History.Count > 0;

    public ObservableCollection<TraceTestCoverageRowViewModel> Rows { get; } = [];

    public ObservableCollection<TraceTestCoverageColumnViewModel> Columns { get; } = [];

    public ObservableCollection<TraceTestCoverageFocusOptionViewModel> FocusOptions { get; } = [];

    public ObservableCollection<TraceTestCoverageStageViewModel> FocusStages { get; } = [];

    [ObservableProperty]
    private bool _onlyIssues;

    [ObservableProperty]
    private string _verifiedText = "0";

    [ObservableProperty]
    private string _suspectText = "0";

    [ObservableProperty]
    private string _missingText = "0";

    [ObservableProperty]
    private string _testCountText = "0";

    [ObservableProperty]
    private string _coverageText = "—";

    [ObservableProperty]
    private bool _hasSelection;

    [ObservableProperty]
    private string _selectionTitle = string.Empty;

    [ObservableProperty]
    private string _selectionStatusText = string.Empty;

    [ObservableProperty]
    private IBrush _selectionStatusForeground = MutedBrush;

    [ObservableProperty]
    private string _selectionRelationText = string.Empty;

    [ObservableProperty]
    private string _selectionPathText = string.Empty;

    [ObservableProperty]
    private string _selectionNote = string.Empty;

    [ObservableProperty]
    private IBrush _selectionNoteForeground = MutedBrush;

    [ObservableProperty]
    private string _focusNote = string.Empty;

    [ObservableProperty]
    private bool _hasFocusGaps;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private bool _editingEnabled;

    [ObservableProperty]
    private bool _multiSelect;

    [ObservableProperty]
    private TraceTestCoverageColumnViewModel? _batchTarget;

    [ObservableProperty]
    private string _batchCountText = "No requirements selected.";

    [ObservableProperty]
    private bool _canLinkBatch;

    [ObservableProperty]
    private bool _canUnlinkBatch;

    [ObservableProperty]
    private bool _canLinkSelection;

    [ObservableProperty]
    private bool _canUnlinkSelection;

    [ObservableProperty]
    private bool _canUndo;

    [ObservableProperty]
    private string _undoToolTip = string.Empty;

    public void SetUndoState(bool canUndo, string toolTip)
    {
        CanUndo = canUndo;
        UndoToolTip = toolTip;
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (CanUndo && UndoEdit is not null)
        {
            await UndoEdit();
        }
    }

    /// <summary>
    /// Rebuilds the history list. Only the newest snapshot of a file can be restored:
    /// an older one no longer matches the text that later edits produced.
    /// </summary>
    public void SetHistory(IReadOnlyList<TraceLinkEditSnapshot> newestFirst)
    {
        History.Clear();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in newestFirst.Take(3))
        {
            var file = Path.GetFileName(entry.FilePath);
            var undoable = seenFiles.Add(entry.FilePath);
            var action = entry.Remove ? "removed" : "added";
            History.Add(new TraceLinkHistoryEntryViewModel
            {
                Id = entry.Id,
                Summary = $"{entry.NodeId} --{entry.Relation}--> {entry.Target}",
                Detail = $"{action} · {file} · {entry.At.ToLocalTime():yyyy-MM-dd HH:mm}",
                CanUndo = undoable,
                UndoToolTip = undoable
                    ? $"Restore {file} to the text before this edit"
                    : $"An older edit to {file}; roll back the newer one first",
                UndoCommand = new AsyncRelayCommand(async () =>
                {
                    if (UndoEditEntry is not null)
                    {
                        await UndoEditEntry(entry.Id);
                    }
                })
            });
        }

        OnPropertyChanged(nameof(HasHistory));
    }

    public bool HasRows => Rows.Count > 0;

    public bool HasFocus => FocusOptions.Count > 0;

    public void Load(TraceGraph graph)
    {
        _graph = graph ?? TraceGraph.Empty;

        var tests = _graph.Nodes
            .Where(node => IsTestKind(node.Kind))
            .OrderBy(node => TestRank(node.Kind))
            .ThenBy(node => node.Id, StringComparer.Ordinal)
            .ToList();

        _columns =
        [
            .. tests.Select(test => new TraceTestCoverageColumnViewModel
            {
                TestId = test.Id,
                LevelText = LevelText(test.Kind),
                ProcessText = test.ProcessSummary
            })
        ];

        Columns.Clear();
        foreach (var column in _columns)
        {
            Columns.Add(column);
        }

        var rows = new List<TraceTestCoverageRowViewModel>();
        foreach (var node in _graph.Nodes
                     .Where(node => IsMatrixKind(node.Kind))
                     .OrderBy(node => ProcessRank(node.Processes.FirstOrDefault()))
                     .ThenBy(node => node.Id, StringComparer.Ordinal))
        {
            var verifications = _graph.GetOutgoing(node.Id)
                .Where(relation => relation.Kind == TraceRelationKind.VerifiedBy)
                .Where(relation => _graph.TryGetNode(relation.To, out var target) && IsTestKind(target.Kind))
                .ToList();
            var active = verifications
                .Where(relation => relation.Status != TraceLinkStatus.Retracted)
                .ToList();
            var suspect = active.Any(relation => relation.Status == TraceLinkStatus.Suspect);
            var state = node.Kind is TraceNodeKind.StakeholderRequirement or TraceNodeKind.Problem or TraceNodeKind.ChangeRequest
                ? TraceTestCoverageState.Inspection
                : active.Count == 0
                    ? verifications.Count > 0
                        ? TraceTestCoverageState.Retracted
                        : TraceTestCoverageState.Missing
                    : suspect
                        ? TraceTestCoverageState.Suspect
                        : TraceTestCoverageState.Verified;

            var linked = active.Select(relation => relation.To).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var retracted = verifications
                .Where(relation => relation.Status == TraceLinkStatus.Retracted)
                .Select(relation => relation.To)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cells = new List<TraceTestCoverageCellViewModel>(_columns.Count);
            foreach (var column in _columns)
            {
                var covered = linked.Contains(column.TestId);
                var wasRetracted = !covered && retracted.Contains(column.TestId);
                var cellState = !covered
                    ? wasRetracted
                        ? TraceTestCoverageState.Retracted
                        : TraceTestCoverageState.Missing
                    : suspect
                        ? TraceTestCoverageState.Suspect
                        : TraceTestCoverageState.Verified;
                cells.Add(new TraceTestCoverageCellViewModel
                {
                    RowId = node.Id,
                    TestId = column.TestId,
                    State = cellState,
                    Glyph = covered ? (suspect ? "◐" : "✓") : wasRetracted ? "⊘" : "·",
                    Background = !covered
                        ? wasRetracted ? MutedTint : TransparentBrush
                        : cellState == TraceTestCoverageState.Suspect
                            ? SuspectTint
                            : VerifiedTint,
                    Foreground = !covered
                        ? wasRetracted ? MutedBrush : MutedBrush
                        : cellState == TraceTestCoverageState.Suspect
                            ? SuspectBrush
                            : VerifiedBrush,
                    ToolTip = covered
                        ? $"{node.Id} --verified_by--> {column.TestId}"
                        : wasRetracted
                            ? $"{node.Id} used to be verified by {column.TestId}; the link was removed in a later scan"
                            : $"{node.Id} has no verification at {column.TestId}",
                    SelectCommand = SelectCellCommand
                });
            }

            rows.Add(new TraceTestCoverageRowViewModel
            {
                Id = node.Id,
                Title = node.DisplayTitle,
                ProcessText = node.ProcessSummary,
                KindText = FormatKind(node.Kind),
                Indent = new Thickness(Math.Min(3, DepthOf(node.Kind)) * 18, 0, 0, 0),
                State = state,
                StatusText = state switch
                {
                    TraceTestCoverageState.Verified => "Verified",
                    TraceTestCoverageState.Suspect => "Suspect",
                    TraceTestCoverageState.Missing => "No test",
                    TraceTestCoverageState.Retracted => "Retracted",
                    _ => "Inspection"
                },
                StatusForeground = state switch
                {
                    TraceTestCoverageState.Verified => VerifiedBrush,
                    TraceTestCoverageState.Suspect => SuspectBrush,
                    TraceTestCoverageState.Missing => MissingBrush,
                    _ => MutedBrush
                },
                StatusBackground = state switch
                {
                    TraceTestCoverageState.Verified => VerifiedTint,
                    TraceTestCoverageState.Suspect => SuspectTint,
                    TraceTestCoverageState.Missing => MissingTint,
                    _ => MutedTint
                },
                Cells = cells,
                SelectionChanged = UpdateBatchState,
                ShowSelection = MultiSelect
            });
        }

        _allRows = rows;
        ApplyFilter();
        UpdateKpis();
        UpdateBatchState();

        FocusOptions.Clear();
        foreach (var node in _graph.Nodes
                     .Where(node => IsFocusKind(node.Kind))
                     .OrderBy(node => FocusRank(node.Kind))
                     .ThenBy(node => node.Id, StringComparer.Ordinal))
        {
            var id = node.Id;
            FocusOptions.Add(new TraceTestCoverageFocusOptionViewModel
            {
                Id = node.Id,
                Title = node.DisplayTitle,
                SelectCommand = new RelayCommand(() => SelectFocusById(id))
            });
        }

        OnPropertyChanged(nameof(HasFocus));
        var first = FocusOptions.FirstOrDefault();
        if (first is not null)
        {
            SelectFocus(first);
        }
        else
        {
            FocusStages.Clear();
            FocusNote = "Add a requirement and a test to see the chain.";
            HasFocusGaps = false;
        }

        IsEmpty = _graph.IsEmpty;
        HasSelection = false;
        CanLinkSelection = false;
        CanUnlinkSelection = false;
        _selectedRowId = string.Empty;
        _selectedTestId = string.Empty;
        OnPropertyChanged(nameof(HasRows));
    }

    partial void OnOnlyIssuesChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private void SelectCell(TraceTestCoverageCellViewModel? cell)
    {
        if (cell is null)
        {
            return;
        }

        var row = _allRows.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, cell.RowId));
        var covered = cell.State is not (TraceTestCoverageState.Missing or TraceTestCoverageState.Retracted);
        var suspect = cell.State == TraceTestCoverageState.Suspect;
        var retracted = cell.State == TraceTestCoverageState.Retracted;

        _selectedRowId = cell.RowId;
        _selectedTestId = cell.TestId;
        HasSelection = true;
        CanLinkSelection = !covered;
        CanUnlinkSelection = covered;
        SelectionTitle = $"{cell.RowId}  →  {cell.TestId}";
        SelectionStatusText = retracted
            ? "Retracted"
            : !covered
                ? "Not linked"
                : suspect
                    ? "Suspect"
                    : "Verified";
        SelectionStatusForeground = retracted
            ? MutedBrush
            : !covered
                ? MissingBrush
                : suspect
                    ? SuspectBrush
                    : VerifiedBrush;
        SelectionRelationText = covered ? "verified_by" : retracted ? "verified_by (retracted)" : "no relation";
        SelectionPathText = row is null
            ? $"{cell.RowId} · {cell.TestId}"
            : $"{row.ProcessText} · {row.KindText}  →  {cell.TestId}";
        SelectionNote = retracted
            ? "The link was removed in a later scan. It stays retracted until the relation is recorded again."
            : !covered
                ? "No verified_by link at this level. Turn on 'Edit links' to create one in the requirement's Markdown block."
                : suspect
                    ? "The link exists, but the requirement changed after the test was recorded. Review the test, or remove the link and record a new one."
                    : "The link is valid and both revisions agree.";
        SelectionNoteForeground = retracted
            ? MutedBrush
            : !covered
                ? MissingBrush
                : suspect
                    ? SuspectBrush
                    : VerifiedBrush;

        SelectFocusFor(row?.Id ?? cell.RowId);
    }

    /// <summary>Re-selects a cell after a rescan replaced the graph.</summary>
    public void SelectCellById(string rowId, string testId)
    {
        var row = _allRows.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, rowId));
        var cell = row?.Cells.FirstOrDefault(item => TraceIdentity.IsSameId(item.TestId, testId));
        if (cell is not null)
        {
            SelectCellCommand.Execute(cell);
        }
    }

    [RelayCommand]
    private Task LinkSelectedAsync() => ApplyEditAsync(remove: false);

    [RelayCommand]
    private Task UnlinkSelectedAsync() => ApplyEditAsync(remove: true);

    partial void OnEditingEnabledChanged(bool value) => UpdateBatchState();

    partial void OnMultiSelectChanged(bool value)
    {
        foreach (var row in _allRows)
        {
            row.ShowSelection = value;
            row.IsChecked = false;
        }

        if (!value)
        {
            BatchTarget = null;
        }

        UpdateBatchState();
    }

    partial void OnBatchTargetChanged(TraceTestCoverageColumnViewModel? value) => UpdateBatchState();

    [RelayCommand]
    private Task LinkBatchAsync() => ApplyBatchAsync(remove: false);

    [RelayCommand]
    private Task UnlinkBatchAsync() => ApplyBatchAsync(remove: true);

    private async Task ApplyBatchAsync(bool remove)
    {
        if (!EditingEnabled || EditLinks is null || BatchTarget is null)
        {
            return;
        }

        if (remove ? !CanUnlinkBatch : !CanLinkBatch)
        {
            return;
        }

        var target = BatchTarget.TestId;
        var rows = _allRows
            .Where(row => row.IsChecked && (remove
                ? CellState(row, target) is TraceTestCoverageState.Verified or TraceTestCoverageState.Suspect
                : CellState(row, target) is TraceTestCoverageState.Missing or TraceTestCoverageState.Retracted))
            .Select(row => row.Id)
            .ToList();
        if (rows.Count == 0)
        {
            return;
        }

        await EditLinks(rows, target, remove);
    }

    private static TraceTestCoverageState? CellState(TraceTestCoverageRowViewModel row, string testId) =>
        row.Cells.FirstOrDefault(cell => TraceIdentity.IsSameId(cell.TestId, testId))?.State;

    private void UpdateBatchState()
    {
        var selected = _allRows.Where(row => row.IsChecked).ToList();
        BatchCountText = selected.Count switch
        {
            0 => "No requirements selected.",
            1 => "1 requirement selected.",
            _ => $"{selected.Count} requirements selected."
        };

        var target = BatchTarget?.TestId;
        var scoped = EditingEnabled && target is not null && selected.Count > 0;
        CanLinkBatch = scoped && selected.Any(row =>
            CellState(row, target!) is TraceTestCoverageState.Missing or TraceTestCoverageState.Retracted);
        CanUnlinkBatch = scoped && selected.Any(row =>
            CellState(row, target!) is TraceTestCoverageState.Verified or TraceTestCoverageState.Suspect);
    }

    private async Task ApplyEditAsync(bool remove)
    {
        if (!EditingEnabled || EditLink is null || !HasSelection)
        {
            return;
        }

        if (remove ? !CanUnlinkSelection : !CanLinkSelection)
        {
            return;
        }

        var row = _allRows.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, _selectedRowId));
        if (row is null)
        {
            return;
        }

        await EditLink(row, TraceRelationKind.VerifiedBy, _selectedTestId, remove);
    }

    private void SelectFocus(TraceTestCoverageFocusOptionViewModel option)
    {
        foreach (var candidate in FocusOptions)
        {
            candidate.IsSelected = ReferenceEquals(candidate, option);
        }

        BuildChain(option.Id);
    }

    private void SelectFocusById(string id)
    {
        var option = FocusOptions.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, id));
        if (option is not null)
        {
            SelectFocus(option);
        }
    }

    private void SelectFocusFor(string id)
    {
        var option = FocusOptions.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, id));
        if (option is not null && !option.IsSelected)
        {
            SelectFocus(option);
        }
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        foreach (var row in _allRows)
        {
            if (!OnlyIssues ||
                row.State is TraceTestCoverageState.Missing
                    or TraceTestCoverageState.Suspect
                    or TraceTestCoverageState.Retracted)
            {
                Rows.Add(row);
            }
        }

        OnPropertyChanged(nameof(HasRows));
    }

    private void UpdateKpis()
    {
        var testable = _allRows.Where(row => row.State != TraceTestCoverageState.Inspection).ToList();
        var verified = testable.Count(row => row.State == TraceTestCoverageState.Verified);
        var suspect = testable.Count(row => row.State == TraceTestCoverageState.Suspect);
        var missing = testable.Count(row =>
            row.State is TraceTestCoverageState.Missing or TraceTestCoverageState.Retracted);
        VerifiedText = verified.ToString();
        SuspectText = suspect.ToString();
        MissingText = missing.ToString();
        TestCountText = _columns.Count.ToString();
        CoverageText = testable.Count == 0 ? "—" : $"{verified * 100 / testable.Count}%";
    }

    private void BuildChain(string id)
    {
        FocusStages.Clear();
        if (!_graph.TryGetNode(id, out var start))
        {
            FocusNote = "The selected item is not in the graph.";
            HasFocusGaps = false;
            return;
        }

        var reached = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        var suspect = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(TraceNode Node, int Depth)>();
        queue.Enqueue((start, 0));
        reached[TraceIdentity.CreateKey(start.Id)] = start;

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (depth >= 6)
            {
                continue;
            }

            var neighbours = _graph.GetOutgoing(current.Id)
                .Select(relation => (Relation: relation, OtherId: relation.To))
                .Concat(_graph.GetIncoming(current.Id)
                    .Select(relation => (Relation: relation, OtherId: relation.From)));

            foreach (var (relation, otherId) in neighbours)
            {
                if (relation.Kind is not (TraceRelationKind.AllocatedTo
                    or TraceRelationKind.Implements
                    or TraceRelationKind.VerifiedBy
                    or TraceRelationKind.Refines))
                {
                    continue;
                }

                if (!_graph.TryGetNode(otherId, out var next))
                {
                    continue;
                }

                if (relation.Status == TraceLinkStatus.Suspect)
                {
                    suspect.Add(TraceIdentity.CreateKey(next.Id));
                }

                if (relation.Status == TraceLinkStatus.Retracted)
                {
                    continue;
                }

                if (!reached.TryAdd(TraceIdentity.CreateKey(next.Id), next) || IsTestKind(next.Kind))
                {
                    continue;
                }

                queue.Enqueue((next, depth + 1));
            }
        }

        var stages = new (string Name, TraceNodeKind[] Kinds)[]
        {
            ("Requirement", [TraceNodeKind.StakeholderRequirement, TraceNodeKind.SystemRequirement, TraceNodeKind.SoftwareRequirement, TraceNodeKind.HardwareRequirement]),
            ("Architecture", [TraceNodeKind.SystemArchitecture, TraceNodeKind.SoftwareArchitecture, TraceNodeKind.HardwareArchitecture]),
            ("Design", [TraceNodeKind.SoftwareDetailedDesign, TraceNodeKind.HardwareDetailedDesign]),
            ("Code", [TraceNodeKind.CodeUnit]),
            ("Tests", [TraceNodeKind.UnitTest, TraceNodeKind.SoftwareIntegrationTest, TraceNodeKind.SoftwareQualificationTest, TraceNodeKind.SystemIntegrationTest, TraceNodeKind.SystemQualificationTest, TraceNodeKind.HardwareQualificationTest])
        };

        var gaps = new List<string>();
        foreach (var (name, kinds) in stages)
        {
            var items = new ObservableCollection<TraceTestCoverageChainCardViewModel>();
            foreach (var node in reached.Values
                         .Where(node => kinds.Contains(node.Kind))
                         .OrderBy(node => node.Id, StringComparer.Ordinal))
            {
                var isSuspect = suspect.Contains(TraceIdentity.CreateKey(node.Id)) ||
                                _graph.GetIncoming(node.Id).Any(relation =>
                                    relation.Status == TraceLinkStatus.Suspect &&
                                    reached.ContainsKey(TraceIdentity.CreateKey(relation.From)));
                items.Add(new TraceTestCoverageChainCardViewModel
                {
                    Id = node.Id,
                    KindText = FormatKind(node.Kind),
                    StateText = isSuspect ? "Suspect link" : "Linked",
                    BorderColor = isSuspect ? SuspectBrush : VerifiedBrush,
                    Background = isSuspect ? SuspectTint : TransparentBrush
                });
            }

            if (items.Count == 0 && name is "Design" or "Code" or "Tests")
            {
                gaps.Add(name.ToLowerInvariant());
                items.Add(new TraceTestCoverageChainCardViewModel
                {
                    Id = "—",
                    KindText = $"No {name.ToLowerInvariant()} item",
                    StateText = "Gap",
                    BorderColor = MissingBrush,
                    Background = MissingTint
                });
            }

            FocusStages.Add(new TraceTestCoverageStageViewModel { Name = name, Items = items });
        }

        HasFocusGaps = gaps.Count > 0;
        FocusNote = gaps.Count == 0
            ? $"{id}: the chain reaches design, code and tests."
            : $"{id}: nothing at {string.Join(" / ", gaps)}. This is where the chain breaks.";
    }

    private static bool IsTestKind(TraceNodeKind kind) => kind is
        TraceNodeKind.UnitTest or
        TraceNodeKind.SoftwareIntegrationTest or
        TraceNodeKind.SoftwareQualificationTest or
        TraceNodeKind.SystemIntegrationTest or
        TraceNodeKind.SystemQualificationTest or
        TraceNodeKind.HardwareQualificationTest;

    private static (int Prefix, int Number) ProcessRank(string? process)
    {
        if (string.IsNullOrWhiteSpace(process))
        {
            return (9, 99);
        }

        var text = process.Trim().ToUpperInvariant();
        var prefix = text.StartsWith("SYS", StringComparison.Ordinal)
            ? 0
            : text.StartsWith("SWE", StringComparison.Ordinal)
                ? 1
                : 2;
        var dot = text.IndexOf('.');
        var number = dot >= 0 && int.TryParse(text[(dot + 1)..], out var parsed) ? parsed : 99;
        return (prefix, number);
    }

    private static int FocusRank(TraceNodeKind kind) => kind switch
    {
        TraceNodeKind.SystemRequirement => 0,
        TraceNodeKind.SoftwareRequirement => 1,
        TraceNodeKind.StakeholderRequirement => 2,
        TraceNodeKind.SoftwareDetailedDesign => 3,
        _ => 4
    };

    private static bool IsFocusKind(TraceNodeKind kind) => kind is
        TraceNodeKind.StakeholderRequirement or
        TraceNodeKind.SystemRequirement or
        TraceNodeKind.SoftwareRequirement or
        TraceNodeKind.SoftwareDetailedDesign or
        TraceNodeKind.CodeUnit;

    private static bool IsMatrixKind(TraceNodeKind kind) => kind is
        TraceNodeKind.StakeholderRequirement or
        TraceNodeKind.SystemRequirement or
        TraceNodeKind.SystemArchitecture or
        TraceNodeKind.SoftwareRequirement or
        TraceNodeKind.SoftwareArchitecture or
        TraceNodeKind.SoftwareDetailedDesign or
        TraceNodeKind.CodeUnit or
        TraceNodeKind.Problem or
        TraceNodeKind.ChangeRequest;

    private static int DepthOf(TraceNodeKind kind) => kind switch
    {
        TraceNodeKind.SystemRequirement => 1,
        TraceNodeKind.SystemArchitecture => 2,
        TraceNodeKind.SoftwareRequirement => 2,
        TraceNodeKind.SoftwareArchitecture => 2,
        TraceNodeKind.SoftwareDetailedDesign => 3,
        TraceNodeKind.CodeUnit => 3,
        _ => 0
    };

    private static int TestRank(TraceNodeKind kind) => kind switch
    {
        TraceNodeKind.UnitTest => 0,
        TraceNodeKind.SoftwareIntegrationTest => 1,
        TraceNodeKind.SoftwareQualificationTest => 2,
        TraceNodeKind.SystemIntegrationTest => 3,
        TraceNodeKind.HardwareQualificationTest => 4,
        _ => 4
    };

    private static string LevelText(TraceNodeKind kind) => kind switch
    {
        TraceNodeKind.UnitTest => "Unit",
        TraceNodeKind.SoftwareIntegrationTest => "SW integration",
        TraceNodeKind.SoftwareQualificationTest => "SW qualification",
        TraceNodeKind.SystemIntegrationTest => "System integration",
        TraceNodeKind.HardwareQualificationTest => "HW qualification",
        _ => "System qualification"
    };

    private static string FormatKind(TraceNodeKind kind)
    {
        var text = kind.ToString();
        var builder = new System.Text.StringBuilder(text.Length + 4);
        foreach (var character in text)
        {
            if (char.IsUpper(character) && builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
}
