namespace PolyPane.Core.Traceability;

/// <summary>
/// Combines local file declarations with Feishu records. Both sides describe the
/// same directed edge set, so duplicates collapse and reverse queries stay derived.
/// </summary>
public static class TraceGraphMerger
{
    public static TraceGraph Merge(TraceGraph primary, TraceGraph overlay)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(overlay);

        var nodes = primary.Nodes.ToList();
        var nodeKeys = new HashSet<string>(
            nodes.Select(node => TraceIdentity.CreateKey(node.Id)),
            StringComparer.Ordinal);
        foreach (var node in overlay.Nodes)
        {
            if (nodeKeys.Add(TraceIdentity.CreateKey(node.Id)))
            {
                nodes.Add(node);
            }
        }

        var relations = primary.Relations.ToList();
        var edgeKeys = new HashSet<TraceGraphBuilder.RelationKey>(
            relations.Select(TraceGraphBuilder.RelationKey.From));
        foreach (var relation in overlay.Relations)
        {
            if (edgeKeys.Add(TraceGraphBuilder.RelationKey.From(relation)))
            {
                relations.Add(relation);
            }
        }

        var diagnostics = primary.StructuralDiagnostics.Concat(overlay.StructuralDiagnostics);
        var references = primary.InlineReferences.Concat(overlay.InlineReferences).Distinct();
        return new TraceGraph(nodes, relations, diagnostics, references);
    }
}
