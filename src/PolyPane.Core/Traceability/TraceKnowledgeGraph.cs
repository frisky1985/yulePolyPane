namespace PolyPane.Core.Traceability;

public enum TraceKnowledgeNodeType
{
    Item,
    Document
}

/// <summary>
/// Per-node facts that make a node worth looking at. The flags are derived from
/// existing rule diagnostics and document state; they are not a score.
/// </summary>
[Flags]
public enum TraceKnowledgeGaps
{
    None = 0,
    NoDownstream = 1,
    NoVerification = 2,
    Isolated = 4,
    NoEvidence = 8,
    UnapprovedDocument = 16,
    UnlinkedDocument = 32
}

public static class TraceKnowledgeGapText
{
    private static readonly (TraceKnowledgeGaps Flag, string Name)[] Order =
    [
        (TraceKnowledgeGaps.NoDownstream, "no_downstream"),
        (TraceKnowledgeGaps.NoVerification, "no_verification"),
        (TraceKnowledgeGaps.Isolated, "isolated"),
        (TraceKnowledgeGaps.NoEvidence, "no_evidence"),
        (TraceKnowledgeGaps.UnapprovedDocument, "unapproved_document"),
        (TraceKnowledgeGaps.UnlinkedDocument, "unlinked_document")
    ];

    public static IReadOnlyList<string> Names(TraceKnowledgeGaps gaps) =>
        [.. Order.Where(item => gaps.HasFlag(item.Flag)).Select(item => item.Name)];

    public static string Describe(TraceKnowledgeGaps gaps) => string.Join("; ", Names(gaps));
}

public sealed record TraceKnowledgeEdge
{
    public required string From { get; init; }
    public required string To { get; init; }
    public TraceRelationKind? Relation { get; init; }
    public TraceLinkStatus Status { get; init; } = TraceLinkStatus.Active;
    public bool IsDocumentLink { get; init; }

    public string Label => IsDocumentLink ? "documents" : Relation?.ToDeclarationName() ?? string.Empty;
}

public sealed record TraceKnowledgeNode
{
    /// <summary>Identity used by edges; documents are prefixed so ids cannot collide.</summary>
    public required string Key { get; init; }

    /// <summary>The item or document id, used when a click selects it.</summary>
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required TraceKnowledgeNodeType Type { get; init; }
    public TraceNodeKind ItemKind { get; init; }
    public required string Process { get; init; }
    public required int Lane { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public TraceKnowledgeGaps Gaps { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public int Degree { get; init; }

    /// <summary>Type cluster the node is drawn in on the galaxy map; empty on the swimlane map.</summary>
    public string ClusterKey { get; init; } = string.Empty;

    public bool IsGap => Gaps != TraceKnowledgeGaps.None;

    public string GapText => TraceKnowledgeGapText.Describe(Gaps);

    public string Subtitle => Type == TraceKnowledgeNodeType.Document
        ? string.IsNullOrWhiteSpace(StatusText) ? "document" : StatusText
        : string.IsNullOrWhiteSpace(StatusText) ? Process : $"{Process} · {StatusText}";
}

public sealed record TraceKnowledgeLane(
    string Process,
    string Group,
    double Y,
    double Height,
    int NodeCount,
    bool IsDocumentLane);

/// <summary>
/// A read-only projection of the scanned graph plus its controlled documents,
/// laid out on one swimlane per ASPICE process. Counts are counts; nothing here
/// judges compliance.
/// </summary>
public sealed record TraceKnowledgeMap
{
    public required IReadOnlyList<TraceKnowledgeLane> Lanes { get; init; }
    public required IReadOnlyList<TraceKnowledgeNode> Nodes { get; init; }
    public required IReadOnlyList<TraceKnowledgeEdge> Edges { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }

    /// <summary>Nodes that exist before the gap focus hides anything.</summary>
    public int CandidateCount { get; init; }

    public int HiddenCount => Math.Max(0, CandidateCount - Nodes.Count);

    public int ItemCount => Nodes.Count(node => node.Type == TraceKnowledgeNodeType.Item);

    public int DocumentCount => Nodes.Count(node => node.Type == TraceKnowledgeNodeType.Document);

    public int GapCount => Nodes.Count(node => node.Type == TraceKnowledgeNodeType.Item && node.IsGap);

    public int DocumentGapCount => Nodes.Count(node => node.Type == TraceKnowledgeNodeType.Document && node.IsGap);

    public static TraceKnowledgeMap Empty(double width) => new()
    {
        Lanes = [],
        Nodes = [],
        Edges = [],
        Width = width,
        Height = 0
    };
}

/// <summary>What slice of the graph to draw. Gaps are always computed on the full graph.</summary>
public sealed record TraceKnowledgeFilter
{
    public static readonly IReadOnlySet<TraceRelationKind> AllRelations =
        Enum.GetValues<TraceRelationKind>().ToHashSet();

    public static readonly IReadOnlySet<TraceLinkStatus> AllStatuses =
        Enum.GetValues<TraceLinkStatus>().ToHashSet();

    public static TraceKnowledgeFilter All { get; } = new();

    public IReadOnlySet<TraceRelationKind> Relations { get; init; } = AllRelations;

    public IReadOnlySet<TraceLinkStatus> Statuses { get; init; } = AllStatuses;

    public bool ShowDocuments { get; init; } = true;

    /// <summary>Keep gap nodes and their one-hop neighbours, hide the rest.</summary>
    public bool FocusGaps { get; init; }
}

/// <summary>
/// Pure geometry for the knowledge graph: one horizontal swimlane per process,
/// items wrapped inside their lane, documents in a final lane. Given the same
/// inputs the layout is deterministic, which keeps the view and its tests in sync.
/// </summary>
public static class TraceKnowledgeGraph
{
    public const double NodeWidth = 104;
    public const double NodeHeight = 34;
    public const double NodeGapX = 10;
    public const double NodeGapY = 8;
    public const double LaneLabelWidth = 74;
    public const double LanePadX = 6;
    public const double LanePadY = 8;
    public const double LaneGap = 6;
    public const double TopPad = 8;
    public const double BottomPad = 8;
    public const double MinimumWidth = 560;
    public const double MinimumHeight = 120;
    public const string UnassignedLane = "Unassigned";
    public const string DocumentsLane = "Documents";

    public const string ItemPrefix = "item:";
    public const string DocumentPrefix = "doc:";

    public static TraceKnowledgeMap Build(
        TraceGraph graph,
        IReadOnlyList<SupDocument>? documents,
        double width,
        TraceKnowledgeFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        filter ??= TraceKnowledgeFilter.All;
        var docs = documents ?? [];
        var safeWidth = Math.Max(width, MinimumWidth);
        var itemGaps = AnalyzeItemGaps(graph);
        var approvedTargets = ApprovedEvidenceTargets(docs);
        var hasDocuments = docs.Count > 0;

        var items = new List<TraceKnowledgeNode>();
        var itemKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            var key = ItemPrefix + TraceIdentity.CreateKey(node.Id);
            if (!itemKeys.Add(key))
            {
                continue;
            }

            var gaps = itemGaps.TryGetValue(TraceIdentity.CreateKey(node.Id), out var found)
                ? found
                : TraceKnowledgeGaps.None;
            if (hasDocuments && !approvedTargets.Contains(TraceIdentity.CreateKey(node.Id)))
            {
                gaps |= TraceKnowledgeGaps.NoEvidence;
            }

            items.Add(new TraceKnowledgeNode
            {
                Key = key,
                Id = node.Id,
                Label = node.DisplayTitle,
                Type = TraceKnowledgeNodeType.Item,
                ItemKind = node.Kind,
                Process = PrimaryProcess(node),
                Lane = 0,
                X = 0,
                Y = 0,
                Gaps = gaps,
                StatusText = node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty,
                Degree = graph.GetOutgoing(node.Id).Count + graph.GetIncoming(node.Id).Count
            });
        }

        var documentNodes = new List<TraceKnowledgeNode>();
        var documentEdges = new List<TraceKnowledgeEdge>();
        foreach (var document in docs)
        {
            var documentKey = DocumentPrefix + TraceIdentity.CreateKey(document.Id);
            var resolved = document.Links
                .Where(link => itemKeys.Contains(ItemPrefix + TraceIdentity.CreateKey(link)))
                .DistinctBy(TraceIdentity.CreateKey, StringComparer.Ordinal)
                .ToList();
            var gaps = TraceKnowledgeGaps.None;
            if (!document.IsApproved)
            {
                gaps |= TraceKnowledgeGaps.UnapprovedDocument;
            }

            if (resolved.Count == 0)
            {
                gaps |= TraceKnowledgeGaps.UnlinkedDocument;
            }

            documentNodes.Add(new TraceKnowledgeNode
            {
                Key = documentKey,
                Id = document.Id,
                Label = document.DisplayTitle,
                Type = TraceKnowledgeNodeType.Document,
                Process = DocumentsLane,
                Lane = 0,
                X = 0,
                Y = 0,
                Gaps = gaps,
                StatusText = document.Status.ToString().ToLowerInvariant(),
                Degree = resolved.Count
            });

            foreach (var link in resolved)
            {
                documentEdges.Add(new TraceKnowledgeEdge
                {
                    From = documentKey,
                    To = ItemPrefix + TraceIdentity.CreateKey(link),
                    IsDocumentLink = true
                });
            }
        }

        var edges = new List<TraceKnowledgeEdge>();
        foreach (var relation in graph.Relations)
        {
            if (!filter.Relations.Contains(relation.Kind) || !filter.Statuses.Contains(relation.Status))
            {
                continue;
            }

            var from = ItemPrefix + TraceIdentity.CreateKey(relation.From);
            var to = ItemPrefix + TraceIdentity.CreateKey(relation.To);
            if (!itemKeys.Contains(from) || !itemKeys.Contains(to))
            {
                continue;
            }

            edges.Add(new TraceKnowledgeEdge
            {
                From = from,
                To = to,
                Relation = relation.Kind,
                Status = relation.Status
            });
        }

        var nodes = new List<TraceKnowledgeNode>(items);
        if (filter.ShowDocuments)
        {
            nodes.AddRange(documentNodes);
            edges.AddRange(documentEdges);
        }
        else
        {
            edges.RemoveAll(edge => edge.IsDocumentLink);
        }

        var candidates = nodes.Count;
        if (filter.FocusGaps)
        {
            KeepGapNeighbourhood(nodes, edges);
        }

        var kept = nodes.Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        edges.RemoveAll(edge => !kept.Contains(edge.From) || !kept.Contains(edge.To));
        LayOut(nodes, edges, safeWidth, out var lanes, out var height);

        return new TraceKnowledgeMap
        {
            Lanes = lanes,
            Nodes = nodes,
            Edges = edges,
            Width = safeWidth,
            Height = Math.Max(height, MinimumHeight),
            CandidateCount = candidates
        };
    }

    /// <summary>Gap flags derived from the existing rule findings, never a new rule.</summary>
    public static IReadOnlyDictionary<string, TraceKnowledgeGaps> AnalyzeItemGaps(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var gaps = new Dictionary<string, TraceKnowledgeGaps>(StringComparer.Ordinal);
        foreach (var diagnostic in graph.Diagnostics)
        {
            var flag = GapFlagOf(diagnostic.Code);
            if (flag == TraceKnowledgeGaps.None || string.IsNullOrWhiteSpace(diagnostic.NodeId))
            {
                continue;
            }

            var key = TraceIdentity.CreateKey(diagnostic.NodeId);
            gaps[key] = (gaps.TryGetValue(key, out var existing) ? existing : TraceKnowledgeGaps.None) | flag;
        }

        return gaps;
    }

    /// <summary>Process a node is drawn under: its first effective process or Unassigned.</summary>
    public static string PrimaryProcess(TraceNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return TraceProcessRules.EffectiveProcesses(node).FirstOrDefault()
               ?? TraceProcessRules.DefaultProcessFor(node.Kind)
               ?? UnassignedLane;
    }

    private static TraceKnowledgeGaps GapFlagOf(TraceDiagnosticCode code) => code switch
    {
        TraceDiagnosticCode.MissingRefinement => TraceKnowledgeGaps.NoDownstream,
        TraceDiagnosticCode.MissingImplementation => TraceKnowledgeGaps.NoDownstream,
        TraceDiagnosticCode.MissingAllocation => TraceKnowledgeGaps.NoDownstream,
        TraceDiagnosticCode.MissingUpstreamTrace => TraceKnowledgeGaps.NoDownstream,
        TraceDiagnosticCode.MissingVerification => TraceKnowledgeGaps.NoVerification,
        TraceDiagnosticCode.IsolatedNode => TraceKnowledgeGaps.Isolated,
        _ => TraceKnowledgeGaps.None
    };

    /// <summary>
    /// Items covered by an approved, non-wiki document. A knowledge page is a
    /// configuration item, so it never clears a missing-evidence flag.
    /// </summary>
    private static HashSet<string> ApprovedEvidenceTargets(IReadOnlyList<SupDocument> documents)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (!document.IsApproved || document.IsWiki)
            {
                continue;
            }

            foreach (var link in document.Links)
            {
                targets.Add(TraceIdentity.CreateKey(link));
            }
        }

        return targets;
    }

    private static void KeepGapNeighbourhood(
        List<TraceKnowledgeNode> nodes,
        IReadOnlyList<TraceKnowledgeEdge> edges)
    {
        var gapKeys = nodes.Where(node => node.IsGap).Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        if (gapKeys.Count == 0)
        {
            nodes.Clear();
            return;
        }

        var keep = new HashSet<string>(gapKeys, StringComparer.Ordinal);
        foreach (var edge in edges)
        {
            if (gapKeys.Contains(edge.From))
            {
                keep.Add(edge.To);
            }

            if (gapKeys.Contains(edge.To))
            {
                keep.Add(edge.From);
            }
        }

        nodes.RemoveAll(node => !keep.Contains(node.Key));
    }

    private static void LayOut(
        List<TraceKnowledgeNode> nodes,
        IReadOnlyList<TraceKnowledgeEdge> edges,
        double width,
        out IReadOnlyList<TraceKnowledgeLane> lanes,
        out double height)
    {
        var order = new List<string>(TraceProcessValues.All) { UnassignedLane, DocumentsLane };
        var byLane = nodes
            .GroupBy(node => node.Process, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        var positionByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < nodes.Count; index++)
        {
            positionByKey[nodes[index].Key] = index;
        }

        var contentWidth = width - LaneLabelWidth - LanePadX * 2;
        var columns = Math.Max(1, (int)Math.Floor((contentWidth + NodeGapX) / (NodeWidth + NodeGapX)));
        var laneList = new List<TraceKnowledgeLane>();
        var y = TopPad;
        var laneIndex = 0;
        foreach (var process in order)
        {
            if (!byLane.TryGetValue(process, out var members) || members.Count == 0)
            {
                continue;
            }

            members.Sort(CompareNodes);
            var rows = (members.Count + columns - 1) / columns;
            var laneHeight = LanePadY * 2 + rows * NodeHeight + Math.Max(0, rows - 1) * NodeGapY;
            for (var index = 0; index < members.Count; index++)
            {
                var row = index / columns;
                var column = index % columns;
                var placed = members[index] with
                {
                    Lane = laneIndex,
                    X = LaneLabelWidth + LanePadX + column * (NodeWidth + NodeGapX),
                    Y = y + LanePadY + row * (NodeHeight + NodeGapY)
                };
                nodes[positionByKey[placed.Key]] = placed;
                members[index] = placed;
            }

            laneList.Add(new TraceKnowledgeLane(
                process,
                LaneGroup(process),
                y,
                laneHeight,
                members.Count,
                process == DocumentsLane));
            y += laneHeight + LaneGap;
            laneIndex++;
        }

        lanes = laneList;
        height = y - LaneGap + BottomPad;
    }

    private static int CompareNodes(TraceKnowledgeNode left, TraceKnowledgeNode right)
    {
        var byKind = left.ItemKind.CompareTo(right.ItemKind);
        if (byKind != 0)
        {
            return byKind;
        }

        var byDocument = string.CompareOrdinal(left.Type.ToString(), right.Type.ToString());
        return byDocument != 0
            ? byDocument
            : string.CompareOrdinal(TraceIdentity.CreateKey(left.Id), TraceIdentity.CreateKey(right.Id));
    }

    private static string LaneGroup(string process) => process switch
    {
        DocumentsLane => "DOCS",
        UnassignedLane => "OTHER",
        _ => process.Split('.')[0]
    };
}
