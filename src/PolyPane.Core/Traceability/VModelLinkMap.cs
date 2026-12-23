namespace PolyPane.Core.Traceability;

public sealed record VModelLinkNode(
    string Id,
    TraceNodeKind Kind,
    string Process,
    int Layer,
    double X,
    double Y);

public sealed record VModelLinkEdge(string From, string To, TraceRelationKind Kind);

public sealed record VModelLinkMap(
    IReadOnlyList<VModelLinkNode> Nodes,
    IReadOnlyList<VModelLinkEdge> Edges,
    double Width,
    double Height);

/// <summary>
/// Places work products on the layer of the process that owns them and lays the
/// nodes of one layer out evenly. Edges keep their relation kind so the view can
/// pick a line style per relation.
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
        _ => 0
    };

    public static VModelLinkMap Build(TraceGraph graph, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var safeWidth = Math.Max(width, MinimumWidth);
        var safeHeight = Math.Max(height, MinimumHeight);
        var nodes = graph.Nodes
            .Select(node =>
            {
                var process = TraceProcessRules.EffectiveProcesses(node).FirstOrDefault()
                              ?? TraceProcessRules.DefaultProcessFor(node.Kind)
                              ?? "Unassigned";
                return new
                {
                    Node = node,
                    Process = process,
                    Layer = LayerOf(process)
                };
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
        var edges = graph.Relations
            .Where(relation => known.Contains(relation.From) && known.Contains(relation.To))
            .Select(relation => new VModelLinkEdge(relation.From, relation.To, relation.Kind))
            .ToList();

        return new VModelLinkMap(placed, edges, safeWidth, safeHeight);
    }
}
