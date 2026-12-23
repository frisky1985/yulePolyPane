namespace PolyPane.Core.Traceability;

public enum TraceTableColumn
{
    Id,
    Kind,
    Title,
    Process,
    Owner,
    Status,
    Verification
}

/// <summary>One row of the module-style item table.</summary>
public sealed record TraceTableRow
{
    public required TraceNode Node { get; init; }
    public int GapCount { get; init; }

    public string Id => Node.Id;
    public string Title => Node.DisplayTitle;
    public string Processes => Node.ProcessSummary;
    public string Owner => Node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty;
    public string Status => Node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty;
    public string Verification => Node.GetAttribute(TraceAttributeNames.Verification) ?? string.Empty;

    internal string SearchText =>
        $"{Node.Id}\n{Node.DisplayTitle}\n{Node.Kind}\n{Node.ProcessSummary}\n{Owner}\n{Status}\n{Verification}";
}

public sealed record TraceTableQuery
{
    public string Search { get; init; } = string.Empty;
    public TraceNodeKind? Kind { get; init; }
    public string? Process { get; init; }
    public TraceTableColumn Column { get; init; } = TraceTableColumn.Id;
    public bool Descending { get; init; }
}

/// <summary>
/// Projects the graph onto a flat, sortable, filterable table so a reviewer can
/// see every item at once instead of walking the process tree.
/// </summary>
public static class TraceTable
{
    public static IReadOnlyList<TraceTableRow> Build(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return
        [
            .. graph.Nodes.Select(node => new TraceTableRow
            {
                Node = node,
                GapCount = graph.Diagnostics.Count(diagnostic =>
                    diagnostic.NodeId is not null &&
                    TraceIdentity.IsSameId(diagnostic.NodeId, node.Id) &&
                    TraceGapCodes.IsGap(diagnostic.Code))
            })
        ];
    }

    public static IReadOnlyList<TraceTableRow> Apply(
        IReadOnlyList<TraceTableRow> rows,
        TraceTableQuery query)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(query);

        var tokens = query.Search
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var filtered = rows.Where(row =>
            (query.Kind is null || row.Node.Kind == query.Kind) &&
            (string.IsNullOrWhiteSpace(query.Process) ||
             row.Node.Processes.Contains(query.Process.Trim(), StringComparer.OrdinalIgnoreCase)) &&
            tokens.All(token => row.SearchText.Contains(token, StringComparison.OrdinalIgnoreCase)));

        return [.. Sort(filtered, query)];
    }

    private static IEnumerable<TraceTableRow> Sort(IEnumerable<TraceTableRow> rows, TraceTableQuery query)
    {
        if (query.Column == TraceTableColumn.Kind)
        {
            var byKind = query.Descending
                ? rows.OrderByDescending(row => row.Node.Kind)
                : rows.OrderBy(row => row.Node.Kind);
            return byKind.ThenBy(row => row.Id, StringComparer.OrdinalIgnoreCase);
        }

        Func<TraceTableRow, string> selector = query.Column switch
        {
            TraceTableColumn.Title => row => row.Title,
            TraceTableColumn.Process => row => row.Processes,
            TraceTableColumn.Owner => row => row.Owner,
            TraceTableColumn.Status => row => row.Status,
            TraceTableColumn.Verification => row => row.Verification,
            _ => row => row.Id
        };

        var ordered = query.Descending
            ? rows.OrderByDescending(selector, StringComparer.OrdinalIgnoreCase)
            : rows.OrderBy(selector, StringComparer.OrdinalIgnoreCase);
        return ordered.ThenBy(row => row.Id, StringComparer.OrdinalIgnoreCase);
    }
}
