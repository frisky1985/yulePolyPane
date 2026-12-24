namespace PolyPane.Core.Traceability;

public static class TraceReconciler
{
    /// <summary>
    /// Carries relations forward across scans: changed upstream revisions make a
    /// relation suspect, and relations that disappeared become retracted instead
    /// of being deleted.
    /// </summary>
    public static TraceGraph Reconcile(TraceGraph previous, TraceGraph current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        var nodes = current.Nodes.ToList();
        var nodeKeys = new HashSet<string>(
            nodes.Select(node => TraceIdentity.CreateKey(node.Id)),
            StringComparer.Ordinal);
        var diagnostics = new List<TraceDiagnostic>(current.StructuralDiagnostics);
        var relations = new List<TraceRelation>();
        var currentKeys = new HashSet<TraceGraphBuilder.RelationKey>();
        var previousKeys = new HashSet<TraceGraphBuilder.RelationKey>(
            previous.Relations
                .Where(relation => relation.Status != TraceLinkStatus.Retracted)
                .Select(TraceGraphBuilder.RelationKey.From));

        foreach (var relation in current.Relations)
        {
            var key = TraceGraphBuilder.RelationKey.From(relation);
            currentKeys.Add(key);
            var status = relation.Status;
            if (relation.Status != TraceLinkStatus.Retracted)
            {
                // A relation that only appears in this scan was recorded against the
                // current revisions, so an upstream edit cannot have invalidated it.
                var upstreamChanged = previousKeys.Contains(key) &&
                                      previous.TryGetNode(relation.From, out var previousUpstream) &&
                                      current.TryGetNode(relation.From, out var currentUpstream) &&
                                      !string.Equals(previousUpstream.Revision, currentUpstream.Revision, StringComparison.Ordinal);
                var observedChanged = current.TryGetNode(relation.From, out var observedUpstream) &&
                                      !string.IsNullOrEmpty(relation.ObservedSourceRevision) &&
                                      !string.Equals(relation.ObservedSourceRevision, observedUpstream.Revision, StringComparison.Ordinal);
                if (upstreamChanged || observedChanged)
                {
                    status = TraceLinkStatus.Suspect;
                }
            }

            relations.Add(relation with { Status = status });
        }

        foreach (var relation in previous.Relations)
        {
            if (relation.Status == TraceLinkStatus.Retracted ||
                currentKeys.Contains(TraceGraphBuilder.RelationKey.From(relation)))
            {
                continue;
            }

            relations.Add(relation with { Status = TraceLinkStatus.Retracted, ObservedSourceRevision = relation.ObservedSourceRevision });
            AddHistoricalNode(previous, relation.From, nodes, nodeKeys);
            AddHistoricalNode(previous, relation.To, nodes, nodeKeys);
        }

        return new TraceGraph(nodes, relations, diagnostics, current.InlineReferences);
    }

    private static void AddHistoricalNode(
        TraceGraph previous,
        string id,
        List<TraceNode> nodes,
        HashSet<string> nodeKeys)
    {
        var key = TraceIdentity.CreateKey(id);
        if (nodeKeys.Contains(key) || !previous.TryGetNode(id, out var node))
        {
            return;
        }

        nodes.Add(node);
        nodeKeys.Add(key);
    }
}
