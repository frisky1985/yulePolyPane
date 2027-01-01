namespace PolyPane.Core.Traceability;

public sealed class TraceGraph
{
    private readonly Dictionary<string, TraceNode> _nodesByKey;
    private readonly List<TraceRelation> _relations;
    private readonly Dictionary<string, List<TraceRelation>> _outgoing;
    private readonly Dictionary<string, List<TraceRelation>> _incoming;
    private readonly List<TraceDiagnostic> _diagnostics;
    private readonly List<TraceInlineReference> _inlineReferences;

    internal TraceGraph(
        IEnumerable<TraceNode> nodes,
        IEnumerable<TraceRelation> relations,
        IEnumerable<TraceDiagnostic>? diagnostics = null,
        IEnumerable<TraceInlineReference>? inlineReferences = null,
        TraceRuleConfiguration? ruleConfiguration = null)
    {
        var nodeList = new List<TraceNode>();
        _nodesByKey = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            var key = TraceIdentity.CreateKey(node.Id);
            if (_nodesByKey.TryAdd(key, node))
            {
                nodeList.Add(node);
            }
        }

        _relations = [.. relations];
        _outgoing = new Dictionary<string, List<TraceRelation>>(StringComparer.Ordinal);
        _incoming = new Dictionary<string, List<TraceRelation>>(StringComparer.Ordinal);
        foreach (var relation in _relations)
        {
            var fromKey = TraceIdentity.CreateKey(relation.From);
            var toKey = TraceIdentity.CreateKey(relation.To);
            AddToIndex(_outgoing, fromKey, relation);
            AddToIndex(_incoming, toKey, relation);
        }

        Nodes = nodeList;
        _inlineReferences = [.. (inlineReferences ?? [])
            .OrderBy(reference => reference.Source.FilePath, StringComparer.Ordinal)
            .ThenBy(reference => reference.Source.Line)];
        _diagnostics = [.. diagnostics ?? []];
        StructuralDiagnostics = [.. _diagnostics];
        foreach (var diagnostic in TraceRules.Evaluate(nodeList, _relations, _outgoing, _incoming))
        {
            var tailored = ruleConfiguration is null ? diagnostic : ruleConfiguration.Apply(diagnostic);
            if (tailored is not null)
            {
                _diagnostics.Add(tailored);
            }
        }
        Diagnostics = [.. _diagnostics
            .OrderByDescending(item => item.Severity)
            .ThenBy(item => item.Code)
            .ThenBy(item => item.NodeId, StringComparer.Ordinal)
            .ThenBy(item => item.Message, StringComparer.Ordinal)];
    }

    public static TraceGraph Empty { get; } = new([], []);

    public IReadOnlyList<TraceNode> Nodes { get; }
    public IReadOnlyList<TraceRelation> Relations => _relations;
    public IReadOnlyList<TraceDiagnostic> Diagnostics { get; }
    public IReadOnlyList<TraceInlineReference> InlineReferences => _inlineReferences;

    internal IReadOnlyList<TraceDiagnostic> StructuralDiagnostics { get; }

    public bool IsEmpty => Nodes.Count == 0;

    public bool TryGetNode(string? id, out TraceNode node)
    {
        node = null!;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        if (_nodesByKey.TryGetValue(TraceIdentity.CreateKey(id), out var found))
        {
            node = found;
            return true;
        }

        return false;
    }

    /// <summary>
    /// The same graph without one item. Reconciliation preserves nodes that lost
    /// their declaration as history, so a deliberate delete drops the node from the
    /// previous graph first: the retracted links stay, the item does not come back.
    /// </summary>
    public TraceGraph WithoutNode(string? id)
    {
        if (!TryGetNode(id, out _))
        {
            return this;
        }

        var key = TraceIdentity.CreateKey(id);
        return new TraceGraph(
            Nodes.Where(node => !string.Equals(TraceIdentity.CreateKey(node.Id), key, StringComparison.Ordinal)),
            _relations,
            StructuralDiagnostics,
            _inlineReferences);
    }

    public IReadOnlyList<TraceNode> FindNodes(TraceNodeKind kind) =>
        [.. Nodes.Where(node => node.Kind == kind)];

    public IReadOnlyList<TraceRelation> GetOutgoing(string? id) => GetIndexed(_outgoing, id);

    public IReadOnlyList<TraceRelation> GetIncoming(string? id) => GetIndexed(_incoming, id);

    public IReadOnlyList<TracePath> GetDirectDownstream(string? id) => Traverse(id, upstream: false, transitive: false);

    public IReadOnlyList<TracePath> GetDirectUpstream(string? id) => Traverse(id, upstream: true, transitive: false);

    public IReadOnlyList<TracePath> GetTransitiveDownstream(string? id) => Traverse(id, upstream: false, transitive: true);

    public IReadOnlyList<TracePath> GetTransitiveUpstream(string? id) => Traverse(id, upstream: true, transitive: true);

    /// <summary>Body references pointing at <paramref name="id"/>.</summary>
    public IReadOnlyList<TraceInlineReference> GetIncomingReferences(string? id) =>
        GetReferences(id, owner: false);

    /// <summary>Body references written inside the prose owned by <paramref name="id"/>.</summary>
    public IReadOnlyList<TraceInlineReference> GetOutgoingReferences(string? id) =>
        GetReferences(id, owner: true);

    private IReadOnlyList<TraceInlineReference> GetReferences(string? id, bool owner)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return [];
        }

        var key = TraceIdentity.CreateKey(id);
        return
        [
            .. _inlineReferences.Where(reference => owner
                ? reference.OwnerId is not null &&
                  string.Equals(TraceIdentity.CreateKey(reference.OwnerId), key, StringComparison.Ordinal)
                : string.Equals(TraceIdentity.CreateKey(reference.TargetId), key, StringComparison.Ordinal))
        ];
    }

    private IReadOnlyList<TraceRelation> GetIndexed(
        Dictionary<string, List<TraceRelation>> index,
        string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return [];
        }

        return index.TryGetValue(TraceIdentity.CreateKey(id), out var relations) ? relations : [];
    }

    private static void AddToIndex(
        Dictionary<string, List<TraceRelation>> index,
        string key,
        TraceRelation relation)
    {
        if (!index.TryGetValue(key, out var list))
        {
            list = [];
            index[key] = list;
        }

        list.Add(relation);
    }

    private IReadOnlyList<TracePath> Traverse(string? id, bool upstream, bool transitive)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return [];
        }

        var startKey = TraceIdentity.CreateKey(id);
        if (!_nodesByKey.TryGetValue(startKey, out var start))
        {
            return [];
        }

        if (!transitive)
        {
            var results = new List<TracePath>();
            foreach (var relation in GetIndexed(upstream ? _incoming : _outgoing, startKey))
            {
                var otherKey = TraceIdentity.CreateKey(upstream ? relation.From : relation.To);
                if (!_nodesByKey.TryGetValue(otherKey, out var other))
                {
                    continue;
                }

                results.Add(new TracePath
                {
                    Nodes = upstream ? [other, start] : [start, other],
                    Relations = [relation]
                });
            }

            return results;
        }

        return TraverseTransitive(start, upstream);
    }

    private IReadOnlyList<TracePath> TraverseTransitive(TraceNode start, bool upstream)
    {
        var results = new List<TracePath>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { TraceIdentity.CreateKey(start.Id) };
        var queue = new Queue<(string Key, List<TraceNode> Nodes, List<TraceRelation> Relations)>();
        queue.Enqueue((TraceIdentity.CreateKey(start.Id), [start], []));

        while (queue.Count > 0)
        {
            var (key, nodes, relations) = queue.Dequeue();
            foreach (var relation in GetIndexed(upstream ? _incoming : _outgoing, key))
            {
                var nextKey = TraceIdentity.CreateKey(upstream ? relation.From : relation.To);
                if (!_nodesByKey.TryGetValue(nextKey, out var next) || !visited.Add(nextKey))
                {
                    continue;
                }

                var nextNodes = new List<TraceNode>(nodes.Count + 1);
                var nextRelations = new List<TraceRelation>(relations.Count + 1);
                if (upstream)
                {
                    nextNodes.Add(next);
                    nextNodes.AddRange(nodes);
                    nextRelations.AddRange(relations);
                    nextRelations.Add(relation);
                }
                else
                {
                    nextNodes.AddRange(nodes);
                    nextNodes.Add(next);
                    nextRelations.AddRange(relations);
                    nextRelations.Add(relation);
                }

                results.Add(new TracePath { Nodes = nextNodes, Relations = nextRelations });
                queue.Enqueue((nextKey, nextNodes, nextRelations));
            }
        }

        return results;
    }
}
