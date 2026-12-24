using System.Collections.ObjectModel;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceTableSyncTests
{
    [Fact]
    public void Applying_a_narrower_filter_removes_rows_and_keeps_the_survivors_in_place()
    {
        var source = Enumerable.Range(0, 6).Select(index => Row($"REQ-{index}")).ToList();
        var rows = CreateRows(source);
        var before = rows.ToDictionary(row => row.Row.Key, row => row, StringComparer.Ordinal);

        var target = new[] { source[1], source[3], source[4], source[5] };
        var report = Sync(rows, target);

        Assert.False(report.Reset);
        Assert.Equal(2, report.Removed);
        Assert.Equal(0, report.Added);
        Assert.Equal(0, report.Moved);
        Assert.Equal(4, report.Reused);
        Assert.Equal(target.Select(row => row.Key), rows.Select(row => row.Row.Key));
        foreach (var row in rows)
        {
            Assert.Same(before[row.Row.Key], row);
        }
    }

    [Fact]
    public void Reversing_the_sort_order_moves_rows_without_recreating_them()
    {
        var source = Enumerable.Range(0, 8).Select(index => Row($"SWE-{index}")).ToList();
        var rows = CreateRows(source);
        var before = rows.ToDictionary(row => row.Row.Key, row => row, StringComparer.Ordinal);

        var target = source.AsEnumerable().Reverse().ToList();
        var report = Sync(rows, target);

        Assert.False(report.Reset);
        Assert.Equal(0, report.Added);
        Assert.Equal(0, report.Removed);
        Assert.True(report.Moved > 0);
        Assert.Equal(target.Select(row => row.Key), rows.Select(row => row.Row.Key));
        foreach (var row in rows)
        {
            Assert.Same(before[row.Row.Key], row);
        }
    }

    [Fact]
    public void A_sort_that_matches_the_current_order_does_not_move_anything()
    {
        var source = Enumerable.Range(0, 6).Select(index => Row($"SYS-{index}")).ToList();
        var rows = CreateRows(source);

        var report = Sync(rows, source);

        Assert.Equal(0, report.Added);
        Assert.Equal(0, report.Removed);
        Assert.Equal(0, report.Moved);
        Assert.Equal(6, report.Reused);
        Assert.False(report.Reset);
    }

    [Fact]
    public void Widening_the_filter_inserts_only_the_new_rows()
    {
        var source = Enumerable.Range(0, 5).Select(index => Row($"CODE-{index}")).ToList();
        var rows = CreateRows(source.Take(3));
        var kept = rows.ToDictionary(row => row.Row.Key, row => row, StringComparer.Ordinal);

        var report = Sync(rows, source);

        Assert.Equal(2, report.Added);
        Assert.Equal(0, report.Removed);
        Assert.Equal(3, report.Reused);
        Assert.Equal(source.Select(row => row.Key), rows.Select(row => row.Row.Key));
        Assert.Same(kept["CODE-0"], rows[0]);
        Assert.Same(kept["CODE-2"], rows[2]);
    }

    [Fact]
    public void Shrinking_the_table_by_more_than_half_resets_the_list_and_reuses_instances()
    {
        var source = Enumerable.Range(0, 100).Select(index => Row($"SYS-{index}")).ToList();
        var rows = CreateRows(source);
        var before = rows.ToDictionary(row => row.Row.Key, row => row, StringComparer.Ordinal);

        var target = source.Take(10).ToList();
        var report = Sync(rows, target);

        Assert.True(report.Reset);
        Assert.Equal(10, rows.Count);
        Assert.Equal(target.Select(row => row.Key), rows.Select(row => row.Row.Key));
        foreach (var row in rows)
        {
            Assert.Same(before[row.Row.Key], row);
        }
    }

    [Fact]
    public void Clearing_the_filter_source_empties_the_table()
    {
        var rows = CreateRows(Enumerable.Range(0, 4).Select(index => Row($"SWE-{index}")).ToList());

        var report = Sync(rows, []);

        Assert.True(report.Reset);
        Assert.Empty(rows);
    }

    [Fact]
    public void Reused_rows_pick_up_the_rescanned_projection()
    {
        var first = Row("SYS-001", "Braking");
        var rows = CreateRows([first]);

        var rescanned = Row("sys-001", "Braking v2");
        var report = Sync(rows, [rescanned]);

        Assert.Equal(1, report.Reused);
        Assert.Equal(1, report.Moved + report.Added + report.Removed + report.Reused);
        Assert.Same(rescanned, rows[0].Row);
        Assert.Equal("Braking v2", rows[0].Row.Title);
    }

    [Fact]
    public void A_ten_thousand_row_table_keeps_instances_when_narrowed()
    {
        var source = Enumerable.Range(0, 10_000).Select(index => Row($"REQ-{index}")).ToList();
        var rows = CreateRows(source);
        var before = rows.ToDictionary(row => row.Row.Key, row => row, StringComparer.Ordinal);

        var target = source.Where(row => row.Id.EndsWith('7')).ToList();
        var report = Sync(rows, target);

        Assert.Equal(target.Count, rows.Count);
        Assert.Equal(0, report.Added);
        foreach (var row in rows)
        {
            Assert.Same(before[row.Row.Key], row);
        }
    }

    [Fact]
    public void Planning_a_large_growth_leaves_a_single_reset()
    {
        var current = Enumerable.Range(0, 10).Select(index => $"REQ-{index}").ToList();
        var target = Enumerable.Range(0, 100).Select(index => $"REQ-{index}").ToList();

        var operations = TraceTableSync.Plan(current, target);

        var operation = Assert.Single(operations);
        Assert.Equal(TraceRowOperationKind.Reset, operation.Kind);
    }

    [Fact]
    public void Planning_a_pure_reorder_emits_moves_and_no_inserts()
    {
        string[] current = ["A", "B", "C", "D"];
        string[] target = ["D", "C", "B", "A"];

        var operations = TraceTableSync.Plan(current, target);

        Assert.All(operations, operation => Assert.Equal(TraceRowOperationKind.Move, operation.Kind));
    }

    [Fact]
    public void Planning_applies_removals_before_placements()
    {
        string[] current = ["A", "B", "C", "D"];
        string[] target = ["D", "A", "E"];

        var operations = TraceTableSync.Plan(current, target);

        var lastRemoval = operations.Select((operation, index) => (operation, index))
            .Where(entry => entry.operation.Kind == TraceRowOperationKind.Remove)
            .Max(entry => entry.index);
        var firstPlacement = operations.Select((operation, index) => (operation, index))
            .Where(entry => entry.operation.Kind != TraceRowOperationKind.Remove)
            .Min(entry => entry.index);
        Assert.True(lastRemoval < firstPlacement);

        var rows = CreateRows(current.Select(key => Row(key)).ToList());
        Sync(rows, target.Select(key => Row(key)).ToList());
        Assert.Equal(target, rows.Select(row => row.Row.Key));
    }

    private static TraceRowSyncReport Sync(
        ObservableCollection<RowViewModel> rows,
        IReadOnlyList<TraceTableRow> target) =>
        TraceTableSync.Apply(
            rows,
            target,
            row => row.Row.Key,
            row => new RowViewModel(row),
            (row, source) => row.Update(source));

    private static ObservableCollection<RowViewModel> CreateRows(IEnumerable<TraceTableRow> rows) =>
        [.. rows.Select(row => new RowViewModel(row))];

    private static TraceTableRow Row(string id, string title = "") => new()
    {
        Node = new TraceNode
        {
            Id = id,
            Kind = TraceNodeKind.SystemRequirement,
            Title = title,
            Source = new TraceSourceLocation("trace.md", 1),
            Revision = "r1"
        }
    };

    private sealed class RowViewModel
    {
        public RowViewModel(TraceTableRow row) => Row = row;

        public TraceTableRow Row { get; private set; }

        public void Update(TraceTableRow row) => Row = row;
    }
}
