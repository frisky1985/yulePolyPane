namespace PolyPane.Core.Traceability;

/// <summary>
/// One item-to-process alignment. A cell holds at most three kinds of facts:
/// the relation kinds that connect the row item to the process, the gaps the
/// existing rules reported for that process, and whether any connecting link is
/// suspect. Alignment flags (self, coverage, source) say how the item relates to
/// the process; there is no score or percentage.
/// </summary>
public sealed record TraceMatrixCell
{
    public required string Process { get; init; }

    /// <summary>The item is itself a work product of this process.</summary>
    public bool IsSelf { get; init; }

    /// <summary>An outgoing link points at a work product of this process.</summary>
    public bool IsCoverage { get; init; }

    /// <summary>An incoming link comes from a work product of this process.</summary>
    public bool IsSource { get; init; }

    public IReadOnlyList<TraceRelationKind> RelationKinds { get; init; } = [];

    public IReadOnlyList<TraceDiagnosticCode> Gaps { get; init; } = [];

    public bool IsSuspect { get; init; }

    public bool HasGap => Gaps.Count > 0;

    public bool IsEmpty => !IsSelf && !IsCoverage && !IsSource && !HasGap && !IsSuspect;
}

public sealed record TraceMatrixRow
{
    public required TraceNode Node { get; init; }

    public required IReadOnlyList<TraceMatrixCell> Cells { get; init; }

    public bool HasGap => Cells.Any(cell => cell.HasGap);

    public bool HasSuspect => Cells.Any(cell => cell.IsSuspect);

    public TraceMatrixCell this[string process]
    {
        get
        {
            foreach (var cell in Cells)
            {
                if (string.Equals(cell.Process, process, StringComparison.OrdinalIgnoreCase))
                {
                    return cell;
                }
            }

            throw new ArgumentException($"'{process}' is not a traceability process.", nameof(process));
        }
    }
}

/// <summary>
/// Items by process matrix for SYS.1-5 and SWE.1-6. Every row is one item, every
/// column is one process, and a cell records how that item aligns with that
/// process. The matrix carries no scoring; it only shows relations, gaps and
/// suspect links already reported by the graph.
/// </summary>
public sealed class TraceMatrix
{
    private static readonly Dictionary<string, int> ProcessOrder = TraceProcessValues.All
        .Select((process, index) => (process, index))
        .ToDictionary(item => item.process, item => item.index, StringComparer.Ordinal);

    private readonly Dictionary<string, TraceMatrixRow> _rowsById;

    private TraceMatrix(IReadOnlyList<TraceMatrixRow> rows)
    {
        Rows = rows;
        _rowsById = new Dictionary<string, TraceMatrixRow>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            _rowsById[TraceIdentity.CreateKey(row.Node.Id)] = row;
        }

        ActiveProcesses =
        [
            .. Processes.Where(process => rows.Any(row => !row[process].IsEmpty))
        ];
    }

    public IReadOnlyList<string> Processes { get; } = TraceProcessValues.All;

    /// <summary>Columns that carry at least one fact; later UIs may show only these.</summary>
    public IReadOnlyList<string> ActiveProcesses { get; }

    public IReadOnlyList<TraceMatrixRow> Rows { get; }

    public static TraceMatrix Build(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var processSets = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            processSets[TraceIdentity.CreateKey(node.Id)] = new HashSet<string>(
                TraceProcessRules.EffectiveProcesses(node),
                StringComparer.Ordinal);
        }

        var gapsByNode = graph.Diagnostics
            .Where(diagnostic => diagnostic.NodeId is not null && TraceGapCodes.IsGap(diagnostic.Code))
            .ToLookup(diagnostic => TraceIdentity.CreateKey(diagnostic.NodeId!), StringComparer.Ordinal);

        var rows = new List<TraceMatrixRow>(graph.Nodes.Count);
        foreach (var node in graph.Nodes
                     .OrderBy(node => ProcessRank(processSets, node))
                     .ThenBy(node => node.Id, StringComparer.Ordinal))
        {
            var nodeKey = TraceIdentity.CreateKey(node.Id);
            var self = processSets[nodeKey];
            var outgoing = NonRetracted(graph.GetOutgoing(node.Id));
            var incoming = NonRetracted(graph.GetIncoming(node.Id));
            var gaps = gapsByNode.Contains(nodeKey)
                ? gapsByNode[nodeKey].ToList()
                : new List<TraceDiagnostic>();
            var cells = new List<TraceMatrixCell>(TraceProcessValues.All.Count);

            foreach (var process in TraceProcessValues.All)
            {
                var coverageRelations = outgoing
                    .Where(relation => Targets(processSets, relation.To, process))
                    .ToList();
                var sourceRelations = incoming
                    .Where(relation => Targets(processSets, relation.From, process))
                    .ToList();
                var relations = coverageRelations.Concat(sourceRelations).ToList();

                cells.Add(new TraceMatrixCell
                {
                    Process = process,
                    IsSelf = self.Contains(process),
                    IsCoverage = coverageRelations.Count > 0,
                    IsSource = sourceRelations.Count > 0,
                    RelationKinds =
                    [
                        .. relations
                            .Select(relation => relation.Kind)
                            .Distinct()
                            .OrderBy(kind => kind)
                    ],
                    Gaps = GapCodesFor(gaps, self, process),
                    IsSuspect = relations.Any(relation => relation.Status == TraceLinkStatus.Suspect)
                });
            }

            rows.Add(new TraceMatrixRow { Node = node, Cells = cells });
        }

        return new TraceMatrix(rows);
    }

    public static TraceMatrix FromSnapshot(TraceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Build(snapshot.ToGraph());
    }

    /// <summary>
    /// Builds the matrix from a frozen baseline. Rules are re-evaluated from the
    /// frozen nodes and relations, so the matrix matches the exported item and
    /// link tables without reading the live workspace.
    /// </summary>
    public static TraceMatrix FromBaseline(TraceBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        return Build(new TraceGraph(baseline.Nodes, baseline.Relations));
    }

    public TraceMatrixRow? FindRow(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _rowsById.TryGetValue(TraceIdentity.CreateKey(id), out var row) ? row : null;
    }

    private static List<TraceRelation> NonRetracted(IReadOnlyList<TraceRelation> relations) =>
        [.. relations.Where(relation => relation.Status != TraceLinkStatus.Retracted)];

    private static bool Targets(
        Dictionary<string, HashSet<string>> processSets,
        string nodeId,
        string process) =>
        processSets.TryGetValue(TraceIdentity.CreateKey(nodeId), out var processes) &&
        processes.Contains(process);

    private static IReadOnlyList<TraceDiagnosticCode> GapCodesFor(
        List<TraceDiagnostic> gaps,
        HashSet<string> self,
        string process)
    {
        var codes = new List<TraceDiagnosticCode>();
        foreach (var gap in gaps)
        {
            var belongs = gap.Process is null
                ? self.Contains(process)
                : TraceProcessValues.IsKnown(gap.Process) &&
                  string.Equals(TraceProcessValues.Canonicalize(gap.Process), process, StringComparison.Ordinal);
            if (belongs && !codes.Contains(gap.Code))
            {
                codes.Add(gap.Code);
            }
        }

        return codes;
    }

    private static int ProcessRank(
        Dictionary<string, HashSet<string>> processSets,
        TraceNode node)
    {
        var effective = TraceProcessRules.EffectiveProcesses(node);
        if (effective.Count == 0)
        {
            return int.MaxValue;
        }

        return ProcessOrder.TryGetValue(effective[0], out var index) ? index : int.MaxValue;
    }
}
