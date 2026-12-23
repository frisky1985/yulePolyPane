namespace PolyPane.Core.Traceability;

/// <summary>How an item differs from the frozen baseline on the link graph.</summary>
public enum TraceImpactNodeState
{
    /// <summary>Unchanged since the baseline.</summary>
    None,
    Changed,
    Added,

    /// <summary>Present in the baseline only; rendered as a placeholder.</summary>
    Removed,

    /// <summary>Downstream of a change.</summary>
    Affected,

    /// <summary>Downstream of a change along a path that contains a suspect link.</summary>
    Suspect
}

public sealed record TraceImpactOverlayNode
{
    public required string Id { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public required TraceImpactNodeState State { get; init; }

    /// <summary>The current item, or the frozen item for a removed placeholder.</summary>
    public TraceNode? Node { get; init; }

    public bool IsPlaceholder => State == TraceImpactNodeState.Removed;

    public string StateText => State switch
    {
        TraceImpactNodeState.Changed => "changed",
        TraceImpactNodeState.Added => "added",
        TraceImpactNodeState.Removed => "removed",
        TraceImpactNodeState.Affected => "downstream affected",
        TraceImpactNodeState.Suspect => "suspect path",
        _ => "unchanged"
    };
}

public sealed record TraceImpactOverlayEdge
{
    public required TraceRelation Relation { get; init; }

    /// <summary>The link exists in the baseline only; it is drawn from doomed data.</summary>
    public bool Removed { get; init; }
}

/// <summary>
/// Baseline versus current state for the link graph. Node states use exactly the
/// change set and downstream closure of <see cref="TraceImpactReport"/>, so the
/// overlay and the Impact list cannot disagree. Layout is left to
/// <see cref="VModelLinkLayout"/>; this model only records state.
/// </summary>
public sealed record TraceImpactOverlay
{
    public required string BaselineId { get; init; }
    public required string BaselineContentHash { get; init; }
    public required string BaselineGraphDigest { get; init; }
    public required DateTimeOffset BaselineFrozenAt { get; init; }
    public required string BaselineSourceRevision { get; init; }
    public required IReadOnlyList<TraceImpactOverlayNode> Nodes { get; init; }
    public required IReadOnlyList<TraceImpactOverlayEdge> Edges { get; init; }
    public required TraceImpactReport Report { get; init; }

    public IReadOnlyList<TraceNodeChange> Changes => Report.Changes;

    public IReadOnlyList<TraceImpactItem> Impacted => Report.Impacted;

    public IReadOnlyList<TraceImpactItem> SuspectPaths =>
        [.. Report.Impacted.Where(item => item.SuspectPath)];

    public int ChangedCount => Report.Changes.Count(change => change.Kind == TraceChangeKind.Changed);

    public int AddedCount => Report.Changes.Count(change => change.Kind == TraceChangeKind.Added);

    public int RemovedCount => Report.Changes.Count(change => change.Kind == TraceChangeKind.Removed);

    public int AffectedCount => Report.Impacted.Count(item => !item.SuspectPath);

    public int SuspectPathCount => Report.Impacted.Count(item => item.SuspectPath);

    public int RemovedLinkCount => Edges.Count(edge => edge.Removed);

    public bool HasChanges =>
        Nodes.Any(node => node.State != TraceImpactNodeState.None) ||
        Report.AddedRelations.Count > 0 ||
        Edges.Any(edge => edge.Removed);

    public string Summary =>
        $"{ChangedCount} changed · {AddedCount} added · {RemovedCount} removed · " +
        $"{AffectedCount} downstream · {SuspectPathCount} suspect path(s)";
}

public static class TraceImpactOverlayBuilder
{
    public static TraceImpactOverlay Build(TraceBaseline baseline, TraceGraph current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);

        var report = TraceImpactAnalyzer.Compare(baseline, current);
        var nodes = new Dictionary<string, TraceImpactOverlayNode>(StringComparer.Ordinal);
        foreach (var node in current.Nodes)
        {
            nodes[TraceIdentity.CreateKey(node.Id)] = new TraceImpactOverlayNode
            {
                Id = node.Id,
                Kind = node.Kind,
                State = TraceImpactNodeState.None,
                Node = node
            };
        }

        foreach (var change in report.Changes)
        {
            var key = TraceIdentity.CreateKey(change.NodeId);
            var state = change.Kind switch
            {
                TraceChangeKind.Added => TraceImpactNodeState.Added,
                TraceChangeKind.Removed => TraceImpactNodeState.Removed,
                _ => TraceImpactNodeState.Changed
            };

            // A removed item is not part of the current graph, so its frozen node
            // keeps the placeholder on the layer it belonged to.
            var node = change.After ?? change.Before;
            nodes[key] = new TraceImpactOverlayNode
            {
                Id = change.NodeId,
                Kind = change.NodeKind,
                State = state,
                Node = node
            };
        }

        foreach (var item in report.Impacted)
        {
            var key = TraceIdentity.CreateKey(item.Node.Id);
            if (nodes.TryGetValue(key, out var existing) && existing.State != TraceImpactNodeState.None)
            {
                continue;
            }

            nodes[key] = new TraceImpactOverlayNode
            {
                Id = item.Node.Id,
                Kind = item.Node.Kind,
                State = item.SuspectPath ? TraceImpactNodeState.Suspect : TraceImpactNodeState.Affected,
                Node = item.Node
            };
        }

        var known = nodes.Keys.ToHashSet(StringComparer.Ordinal);
        var removedKeys = nodes.Values
            .Where(node => node.State == TraceImpactNodeState.Removed)
            .Select(node => TraceIdentity.CreateKey(node.Id))
            .ToHashSet(StringComparer.Ordinal);
        var currentKeys = new HashSet<TraceGraphBuilder.RelationKey>(
            current.Relations.Select(TraceGraphBuilder.RelationKey.From));
        var edges = new List<TraceImpactOverlayEdge>();
        edges.AddRange(current.Relations
            .Where(relation => IsInside(known, relation))
            .OrderBy(relation => relation.Describe(), StringComparer.Ordinal)
            .Select(relation => new TraceImpactOverlayEdge
            {
                Relation = relation,
                Removed = relation.Status == TraceLinkStatus.Retracted || TouchesRemoved(relation, removedKeys)
            }));
        edges.AddRange(report.RemovedRelations
            .Where(relation => !currentKeys.Contains(TraceGraphBuilder.RelationKey.From(relation)))
            .Where(relation => IsInside(known, relation))
            .OrderBy(relation => relation.Describe(), StringComparer.Ordinal)
            .Select(relation => new TraceImpactOverlayEdge { Relation = relation, Removed = true }));

        return new TraceImpactOverlay
        {
            BaselineId = baseline.BaselineId,
            BaselineContentHash = baseline.ContentHash,
            BaselineGraphDigest = baseline.GraphDigest,
            BaselineFrozenAt = baseline.FrozenAt,
            BaselineSourceRevision = baseline.SourceRevision,
            Nodes =
            [
                .. nodes.Values
                    .OrderBy(node => node.State == TraceImpactNodeState.None ? 1 : 0)
                    .ThenBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            ],
            Edges = edges,
            Report = report
        };
    }

    private static bool IsInside(HashSet<string> known, TraceRelation relation) =>
        known.Contains(TraceIdentity.CreateKey(relation.From)) &&
        known.Contains(TraceIdentity.CreateKey(relation.To));

    private static bool TouchesRemoved(TraceRelation relation, HashSet<string> removedKeys) =>
        removedKeys.Contains(TraceIdentity.CreateKey(relation.From)) ||
        removedKeys.Contains(TraceIdentity.CreateKey(relation.To));
}
