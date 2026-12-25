namespace PolyPane.Core.Traceability;

public sealed record VModelLinkNode(
    string Id,
    TraceNodeKind Kind,
    string Process,
    int Layer,
    double X,
    double Y);

public sealed record VModelLinkEdge(
    string From,
    string To,
    TraceRelationKind Kind,
    TraceLinkStatus Status = TraceLinkStatus.Active);

public sealed record VModelLinkMap(
    IReadOnlyList<VModelLinkNode> Nodes,
    IReadOnlyList<VModelLinkEdge> Edges,
    double Width,
    double Height);

/// <summary>
/// Which slice of the link graph to draw: an optional focus item with a hop
/// radius, plus the relation kinds and link statuses a reviewer wants to see.
/// </summary>
public sealed record VModelLinkFilter
{
    public static readonly IReadOnlySet<TraceRelationKind> AllRelations =
        Enum.GetValues<TraceRelationKind>().ToHashSet();

    public static readonly IReadOnlySet<TraceLinkStatus> AllStatuses =
        Enum.GetValues<TraceLinkStatus>().ToHashSet();

    public static VModelLinkFilter All { get; } = new();

    public string? FocusId { get; init; }

    public int Hops { get; init; } = 2;

    public IReadOnlySet<TraceRelationKind> Relations { get; init; } = AllRelations;

    public IReadOnlySet<TraceLinkStatus> Statuses { get; init; } = AllStatuses;

    public bool IsFocused => Hops > 0 && !string.IsNullOrWhiteSpace(FocusId);
}

/// <summary>
/// Places work products on the layer of the process that owns them and lays the
/// nodes of one layer out evenly. Edges keep their relation kind and status so
/// the view can pick a line style per relation.
/// </summary>
public static class VModelLinkLayout
{
    public const double NodeWidth = 108;
    public const double NodeHeight = 38;
    public const double MinimumWidth = 480;
    public const double MinimumHeight = 240;

    public static int LayerOf(string process) => process switch
    {
        "SYS.1" => 0,
        "SYS.2" => 1,
        "SYS.3" => 2,
        "SWE.1" => 2,
        "SWE.2" => 3,
        "SWE.3" => 4,
        "SWE.4" => 5,
        "SWE.5" => 5,
        "SWE.6" => 5,
        "SYS.4" => 5,
        "SYS.5" => 6,
        "HWE.1" => 2,
        "HWE.2" => 3,
        "HWE.3" => 4,
        "HWE.4" => 5,
        _ => 0
    };

    public static VModelLinkMap Build(TraceGraph graph, double width, double height) =>
        Build(graph, width, height, VModelLinkFilter.All);

    /// <summary>
    /// Places <paramref name="placeholders"/> (items that only exist in a baseline)
    /// and their <paramref name="extraRelations"/> on the same layers as the live
    /// graph, so a removed item cannot silently disappear from an impact overlay.
    /// </summary>
    public static VModelLinkMap Build(
        TraceGraph graph,
        double width,
        double height,
        VModelLinkFilter? filter,
        IReadOnlyList<TraceNode>? placeholders = null,
        IReadOnlyList<TraceRelation>? extraRelations = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        filter ??= VModelLinkFilter.All;
        var safeWidth = Math.Max(width, MinimumWidth);
        var safeHeight = Math.Max(height, MinimumHeight);

        var relations = graph.Relations
            .Where(relation => filter.Relations.Contains(relation.Kind))
            .Where(relation => filter.Statuses.Contains(relation.Status))
            .ToList();
        var extras = (extraRelations ?? [])
            .Where(relation => filter.Relations.Contains(relation.Kind))
            .Where(relation => filter.Statuses.Contains(relation.Status))
            .ToList();
        relations.AddRange(extras);
        var visible = ResolveVisibleIds(graph, relations, filter);
        foreach (var placeholder in placeholders ?? [])
        {
            visible.Add(TraceIdentity.Normalize(placeholder.Id));
        }

        var nodes = graph.Nodes
            .Concat(placeholders ?? [])
            .Where(node => visible.Contains(TraceIdentity.Normalize(node.Id)))
            .DistinctBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal)
            .Select(node => new
            {
                Node = node,
                Process = ProcessOf(node),
                Layer = LayerOf(ProcessOf(node))
            })
            .OrderBy(item => item.Layer)
            .ThenBy(item => item.Node.Id, StringComparer.Ordinal)
            .ToList();

        var maxLayer = nodes.Count == 0 ? 0 : nodes.Max(item => item.Layer);
        var leftPad = NodeWidth / 2 + 16;
        var step = maxLayer == 0 ? 0 : Math.Max(NodeWidth + 18, (safeWidth - 2 * leftPad) / maxLayer);
        var top = 28;
        var bottom = safeHeight - 28;

        var placed = new List<VModelLinkNode>(nodes.Count);
        foreach (var layer in nodes.GroupBy(item => item.Layer).OrderBy(group => group.Key))
        {
            var members = layer.ToList();
            for (var index = 0; index < members.Count; index++)
            {
                var y = members.Count == 1
                    ? safeHeight / 2
                    : top + (bottom - top) * (index / (double)(members.Count - 1));
                placed.Add(new VModelLinkNode(
                    members[index].Node.Id,
                    members[index].Node.Kind,
                    members[index].Process,
                    layer.Key,
                    leftPad + layer.Key * step,
                    y));
            }
        }

        var known = placed.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var edges = relations
            .Where(relation =>
                known.Contains(TraceIdentity.Normalize(relation.From)) &&
                known.Contains(TraceIdentity.Normalize(relation.To)))
            .Select(relation => new VModelLinkEdge(relation.From, relation.To, relation.Kind, relation.Status))
            .ToList();

        return new VModelLinkMap(placed, edges, safeWidth, safeHeight);
    }

    /// <summary>The process whose layer a work product is drawn on.</summary>
    public static string ProcessOf(TraceNode node) =>
        TraceProcessRules.EffectiveProcesses(node).FirstOrDefault()
        ?? TraceProcessRules.DefaultProcessFor(node.Kind)
        ?? "Unassigned";

    /// <summary>
    /// Nodes to keep: everything with a visible link, or the focus item and its
    /// neighbours inside the hop radius. Links are walked in both directions, so
    /// a focus reaches its upstream and downstream items alike.
    /// </summary>
    private static HashSet<string> ResolveVisibleIds(
        TraceGraph graph,
        IReadOnlyList<TraceRelation> relations,
        VModelLinkFilter filter)
    {
        var linked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in relations)
        {
            linked.Add(TraceIdentity.Normalize(relation.From));
            linked.Add(TraceIdentity.Normalize(relation.To));
        }

        var focus = filter.IsFocused ? TraceIdentity.Normalize(filter.FocusId!) : string.Empty;
        var hasFocus = focus.Length > 0 && graph.TryGetNode(focus, out _);
        if (!hasFocus)
        {
            return linked;
        }

        var neighbours = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var relation in relations)
        {
            AddNeighbour(neighbours, TraceIdentity.Normalize(relation.From), TraceIdentity.Normalize(relation.To));
            AddNeighbour(neighbours, TraceIdentity.Normalize(relation.To), TraceIdentity.Normalize(relation.From));
        }

        var reachable = new HashSet<string>(StringComparer.Ordinal) { focus };
        var frontier = new List<string> { focus };
        for (var hop = 0; hop < filter.Hops && frontier.Count > 0; hop++)
        {
            var next = new List<string>();
            foreach (var id in frontier)
            {
                if (!neighbours.TryGetValue(id, out var adjacent))
                {
                    continue;
                }

                foreach (var neighbour in adjacent)
                {
                    if (reachable.Add(neighbour))
                    {
                        next.Add(neighbour);
                    }
                }
            }

            frontier = next;
        }

        return reachable;
    }

    private static void AddNeighbour(Dictionary<string, List<string>> map, string from, string to)
    {
        if (!map.TryGetValue(from, out var list))
        {
            list = [];
            map[from] = list;
        }

        if (!list.Contains(to, StringComparer.Ordinal))
        {
            list.Add(to);
        }
    }
}
