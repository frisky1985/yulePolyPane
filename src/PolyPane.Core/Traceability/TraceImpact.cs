namespace PolyPane.Core.Traceability;

public enum TraceChangeKind
{
    Added,
    Removed,
    Changed
}

public sealed record TraceNodeChange
{
    public required TraceChangeKind Kind { get; init; }
    public required string NodeId { get; init; }
    public required TraceNodeKind NodeKind { get; init; }
    public TraceNode? Before { get; init; }
    public TraceNode? After { get; init; }

    public string Summary => Kind switch
    {
        TraceChangeKind.Added => "added",
        TraceChangeKind.Removed => "removed",
        _ => "revision changed"
    };
}

public sealed record TraceImpactItem
{
    public required TraceNode Node { get; init; }
    public required string RootId { get; init; }
    public required TracePath Path { get; init; }
    public required bool SuspectPath { get; init; }
}

public sealed record TraceImpactReport
{
    public required string BaselineId { get; init; }
    public required IReadOnlyList<TraceNodeChange> Changes { get; init; }
    public required IReadOnlyList<TraceImpactItem> Impacted { get; init; }
    public required IReadOnlyList<TraceRelation> SuspectRelations { get; init; }
    public required IReadOnlyList<TraceRelation> AddedRelations { get; init; }
    public required IReadOnlyList<TraceRelation> RemovedRelations { get; init; }

    public bool HasChanges =>
        Changes.Count > 0 || AddedRelations.Count > 0 || RemovedRelations.Count > 0;

    public int AffectedCount => Changes.Count + Impacted.Count;

    public string Summary =>
        $"{Changes.Count} change(s) · {Impacted.Count} downstream affected · {SuspectRelations.Count} suspect link(s)";
}

/// <summary>
/// Compares the current graph with a frozen baseline and expands every changed node
/// into its transitive downstream closure.
/// </summary>
public static class TraceImpactAnalyzer
{
    public static TraceImpactReport Compare(TraceBaseline baseline, TraceGraph current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);

        var baselineByKey = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        foreach (var node in baseline.Nodes)
        {
            baselineByKey.TryAdd(TraceIdentity.CreateKey(node.Id), node);
        }

        var currentByKey = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        foreach (var node in current.Nodes)
        {
            currentByKey.TryAdd(TraceIdentity.CreateKey(node.Id), node);
        }

        var changes = new List<TraceNodeChange>();
        foreach (var node in current.Nodes)
        {
            var key = TraceIdentity.CreateKey(node.Id);
            if (!baselineByKey.TryGetValue(key, out var before))
            {
                changes.Add(new TraceNodeChange
                {
                    Kind = TraceChangeKind.Added,
                    NodeId = node.Id,
                    NodeKind = node.Kind,
                    After = node
                });
            }
            else if (!string.Equals(before.Revision, node.Revision, StringComparison.Ordinal))
            {
                changes.Add(new TraceNodeChange
                {
                    Kind = TraceChangeKind.Changed,
                    NodeId = node.Id,
                    NodeKind = node.Kind,
                    Before = before,
                    After = node
                });
            }
        }

        foreach (var node in baseline.Nodes)
        {
            if (!currentByKey.ContainsKey(TraceIdentity.CreateKey(node.Id)))
            {
                changes.Add(new TraceNodeChange
                {
                    Kind = TraceChangeKind.Removed,
                    NodeId = node.Id,
                    NodeKind = node.Kind,
                    Before = node
                });
            }
        }

        changes.Sort((left, right) =>
        {
            var byId = string.Compare(left.NodeId, right.NodeId, StringComparison.OrdinalIgnoreCase);
            return byId != 0 ? byId : left.Kind.CompareTo(right.Kind);
        });

        var baselineRelations = new HashSet<TraceGraphBuilder.RelationKey>(
            baseline.Relations.Select(TraceGraphBuilder.RelationKey.From));
        var currentRelations = new HashSet<TraceGraphBuilder.RelationKey>(
            current.Relations.Select(TraceGraphBuilder.RelationKey.From));

        var addedRelations = current.Relations
            .Where(relation => !baselineRelations.Contains(TraceGraphBuilder.RelationKey.From(relation)))
            .OrderBy(relation => relation.Describe(), StringComparer.Ordinal)
            .ToList();
        var removedRelations = baseline.Relations
            .Where(relation => !currentRelations.Contains(TraceGraphBuilder.RelationKey.From(relation)))
            .OrderBy(relation => relation.Describe(), StringComparer.Ordinal)
            .ToList();
        var suspectRelations = current.Relations
            .Where(relation => relation.Status == TraceLinkStatus.Suspect)
            .OrderBy(relation => relation.Describe(), StringComparer.Ordinal)
            .ToList();

        var changedKeys = new HashSet<string>(
            changes.Where(change => change.Kind != TraceChangeKind.Removed)
                .Select(change => TraceIdentity.CreateKey(change.NodeId)),
            StringComparer.Ordinal);
        var impacted = new Dictionary<string, TraceImpactItem>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (change.Kind == TraceChangeKind.Removed)
            {
                continue;
            }

            foreach (var path in current.GetTransitiveDownstream(change.NodeId))
            {
                var target = path.End;
                var key = TraceIdentity.CreateKey(target.Id);
                if (changedKeys.Contains(key))
                {
                    continue;
                }

                var suspect = path.Relations.Any(relation => relation.Status == TraceLinkStatus.Suspect);
                if (impacted.TryGetValue(key, out var existing) && existing.Path.Depth <= path.Depth)
                {
                    continue;
                }

                impacted[key] = new TraceImpactItem
                {
                    Node = target,
                    RootId = change.NodeId,
                    Path = path,
                    SuspectPath = suspect
                };
            }
        }

        return new TraceImpactReport
        {
            BaselineId = baseline.BaselineId,
            Changes = changes,
            Impacted = [.. impacted.Values
                .OrderBy(item => item.RootId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Node.Id, StringComparer.OrdinalIgnoreCase)],
            SuspectRelations = suspectRelations,
            AddedRelations = addedRelations,
            RemovedRelations = removedRelations
        };
    }
}
