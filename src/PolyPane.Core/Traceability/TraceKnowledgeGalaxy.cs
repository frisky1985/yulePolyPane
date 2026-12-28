namespace PolyPane.Core.Traceability;

/// <summary>
/// One type bucket of the galaxy map: items are bucketed by their
/// <see cref="TraceNodeKind"/>, documents by their declared kind.
/// </summary>
public sealed record TraceGalaxyType
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required bool IsDocument { get; init; }

    /// <summary>Nodes of this type before the type filter removes anything.</summary>
    public int Count { get; init; }
}

/// <summary>A type cluster drawn as one rounded bubble, with the nodes it keeps.</summary>
public sealed record TraceGalaxyCluster
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required bool IsDocument { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public int Count { get; init; }

    public double CenterX => X + (Width / 2);

    public double CenterY => Y + (Height / 2);

    public string CountText => Count == 1 ? "1 node" : $"{Count} nodes";
}

/// <summary>
/// The type-clustered projection of the knowledge graph: clusters orbit a central
/// hub instead of sitting on process swimlanes. Counts are counts; nothing here
/// judges compliance.
/// </summary>
public sealed record TraceGalaxyMap
{
    public required IReadOnlyList<TraceGalaxyCluster> Clusters { get; init; }
    public required IReadOnlyList<TraceKnowledgeNode> Nodes { get; init; }
    public required IReadOnlyList<TraceKnowledgeEdge> Edges { get; init; }
    public required double HubX { get; init; }
    public required double HubY { get; init; }
    public required double HubRadius { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }

    /// <summary>Nodes the knowledge graph held before the type filter.</summary>
    public int CandidateCount { get; init; }

    public int HiddenCount => Math.Max(0, CandidateCount - Nodes.Count);

    public int ItemCount => Nodes.Count(node => node.Type == TraceKnowledgeNodeType.Item);

    public int DocumentCount => Nodes.Count(node => node.Type == TraceKnowledgeNodeType.Document);

    public int GapCount => Nodes.Count(node => node.IsGap);

    public static TraceGalaxyMap Empty(double width) => new()
    {
        Clusters = [],
        Nodes = [],
        Edges = [],
        HubX = 0,
        HubY = 0,
        HubRadius = TraceKnowledgeGalaxy.HubRadius,
        Width = width,
        Height = 0
    };
}

/// <summary>
/// Pure geometry for the galaxy map: one bubble per type, bubbles placed on a ring
/// around the hub. Given the same inputs the layout is deterministic, so the view
/// and its tests agree on every coordinate.
/// </summary>
public static class TraceKnowledgeGalaxy
{
    public const double NodeWidth = 88;
    public const double NodeHeight = 24;
    public const double NodeGapX = 8;
    public const double NodeGapY = 6;
    public const double ClusterPad = 14;
    public const double LabelHeight = 20;

    /// <summary>A bubble never gets narrower than this, so its type label stays readable.</summary>
    public const double MinimumClusterWidth = 170;
    public const double HubRadius = 26;
    public const double HubGap = 40;
    public const double ClusterGap = 16;
    public const double Padding = 24;
    public const double MinimumWidth = 560;
    public const double MinimumHeight = 240;
    public const string HubLabel = "All types";

    private const double RingStep = 1.08;
    private const int RingAttempts = 40;
    private const int MaxColumns = 8;

    /// <summary>Type buckets with total counts, before any type is hidden.</summary>
    public static IReadOnlyList<TraceGalaxyType> DescribeTypes(
        TraceGraph graph,
        IReadOnlyList<SupDocument>? documents,
        TraceKnowledgeFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var docs = documents ?? [];
        var knowledge = TraceKnowledgeGraph.Build(graph, docs, TraceKnowledgeGraph.MinimumWidth, filter);
        return GroupTypes(knowledge.Nodes, DocumentKinds(docs));
    }

    public static TraceGalaxyMap Build(
        TraceGraph graph,
        IReadOnlyList<SupDocument>? documents,
        double width,
        TraceKnowledgeFilter? filter = null,
        IReadOnlySet<string>? types = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var docs = documents ?? [];
        var safeWidth = double.IsFinite(width) && width > MinimumWidth ? width : MinimumWidth;
        var knowledge = TraceKnowledgeGraph.Build(graph, docs, TraceKnowledgeGraph.MinimumWidth, filter);
        var documentKinds = DocumentKinds(docs);
        var visibleTypes = GroupTypes(knowledge.Nodes, documentKinds)
            .Where(type => types is null || types.Contains(type.Key))
            .ToList();

        var typedNodes = knowledge.Nodes
            .Select(node => (Key: TypeKeyOf(node, documentKinds), Node: node))
            .Where(pair => types is null || types.Contains(pair.Key))
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Select(pair => pair.Node)
                    .OrderBy(node => node.Key, StringComparer.Ordinal)
                    .ToList(),
                StringComparer.Ordinal);

        var boxes = new List<ClusterBox>();
        foreach (var type in visibleTypes)
        {
            if (!typedNodes.TryGetValue(type.Key, out var members) || members.Count == 0)
            {
                continue;
            }

            boxes.Add(ClusterBox.For(type, members.Count));
        }

        if (boxes.Count == 0)
        {
            return TraceGalaxyMap.Empty(safeWidth) with { CandidateCount = knowledge.Nodes.Count };
        }

        var ringRadius = HubRadius + HubGap;
        foreach (var box in boxes)
        {
            var diagonal = Math.Sqrt((box.Width * box.Width) + (box.Height * box.Height));
            ringRadius = Math.Max(ringRadius, (diagonal / 2) + HubRadius + HubGap);
        }

        var centerX = new double[boxes.Count];
        var centerY = new double[boxes.Count];
        for (var attempt = 0; ; attempt++)
        {
            PlaceOnRing(boxes.Count, ringRadius, centerX, centerY);
            if (!Overlaps(boxes, centerX, centerY) || attempt >= RingAttempts)
            {
                break;
            }

            ringRadius *= RingStep;
        }

        var minX = double.MaxValue;
        var minY = double.MaxValue;
        var maxX = double.MinValue;
        var maxY = double.MinValue;
        for (var index = 0; index < boxes.Count; index++)
        {
            minX = Math.Min(minX, centerX[index] - (boxes[index].Width / 2));
            minY = Math.Min(minY, centerY[index] - (boxes[index].Height / 2));
            maxX = Math.Max(maxX, centerX[index] + (boxes[index].Width / 2));
            maxY = Math.Max(maxY, centerY[index] + (boxes[index].Height / 2));
        }

        var neededWidth = maxX - minX + (Padding * 2);
        var neededHeight = maxY - minY + (Padding * 2);
        var canvasWidth = Math.Max(neededWidth, safeWidth);
        var canvasHeight = Math.Max(neededHeight, MinimumHeight);
        var offsetX = Padding - minX + ((canvasWidth - neededWidth) / 2);
        var offsetY = Padding - minY + ((canvasHeight - neededHeight) / 2);

        var clusters = new List<TraceGalaxyCluster>(boxes.Count);
        var nodes = new List<TraceKnowledgeNode>(knowledge.Nodes.Count);
        for (var index = 0; index < boxes.Count; index++)
        {
            var box = boxes[index];
            var x = centerX[index] - (box.Width / 2) + offsetX;
            var y = centerY[index] - (box.Height / 2) + offsetY;
            var members = typedNodes[box.Type.Key];
            var gridLeft = x + ((box.Width - box.GridWidth) / 2);
            clusters.Add(new TraceGalaxyCluster
            {
                Key = box.Type.Key,
                Label = box.Type.Label,
                IsDocument = box.Type.IsDocument,
                X = x,
                Y = y,
                Width = box.Width,
                Height = box.Height,
                Count = members.Count
            });

            for (var position = 0; position < members.Count; position++)
            {
                var row = position / box.Columns;
                var column = position % box.Columns;
                nodes.Add(members[position] with
                {
                    ClusterKey = box.Type.Key,
                    X = gridLeft + (column * (NodeWidth + NodeGapX)),
                    Y = y + LabelHeight + ClusterPad + (row * (NodeHeight + NodeGapY))
                });
            }
        }

        var kept = nodes.Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        var edges = knowledge.Edges
            .Where(edge => kept.Contains(edge.From) && kept.Contains(edge.To))
            .ToList();

        return new TraceGalaxyMap
        {
            Clusters = clusters,
            Nodes = nodes,
            Edges = edges,
            HubX = offsetX,
            HubY = offsetY,
            HubRadius = HubRadius,
            Width = canvasWidth,
            Height = canvasHeight,
            CandidateCount = knowledge.Nodes.Count
        };
    }

    public static string ItemTypeKey(TraceNodeKind kind) =>
        TraceKnowledgeGraph.ItemPrefix + kind.ToString();

    public static string DocumentTypeKey(string kind) =>
        TraceKnowledgeGraph.DocumentPrefix + kind;

    private static string TypeKeyOf(TraceKnowledgeNode node, IReadOnlyDictionary<string, string> documentKinds) =>
        node.Type == TraceKnowledgeNodeType.Document
            ? DocumentTypeKey(documentKinds.TryGetValue(node.Key, out var kind) ? kind : SupDocumentKinds.Requirement)
            : ItemTypeKey(node.ItemKind);

    private static Dictionary<string, string> DocumentKinds(IReadOnlyList<SupDocument> documents)
    {
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            kinds[TraceKnowledgeGraph.DocumentPrefix + TraceIdentity.CreateKey(document.Id)] =
                SupDocumentKinds.IsWiki(document.Kind) ? SupDocumentKinds.Wiki : SupDocumentKinds.Requirement;
        }

        return kinds;
    }

    private static IReadOnlyList<TraceGalaxyType> GroupTypes(
        IReadOnlyList<TraceKnowledgeNode> nodes,
        IReadOnlyDictionary<string, string> documentKinds)
    {
        var itemCounts = new Dictionary<TraceNodeKind, int>();
        var documentCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node.Type == TraceKnowledgeNodeType.Document)
            {
                var kind = documentKinds.TryGetValue(node.Key, out var found) ? found : SupDocumentKinds.Requirement;
                documentCounts[kind] = documentCounts.GetValueOrDefault(kind) + 1;
            }
            else
            {
                itemCounts[node.ItemKind] = itemCounts.GetValueOrDefault(node.ItemKind) + 1;
            }
        }

        var types = new List<TraceGalaxyType>();
        foreach (var kind in Enum.GetValues<TraceNodeKind>())
        {
            if (itemCounts.TryGetValue(kind, out var count))
            {
                types.Add(new TraceGalaxyType
                {
                    Key = ItemTypeKey(kind),
                    Label = FormatKind(kind),
                    IsDocument = false,
                    Count = count
                });
            }
        }

        foreach (var kind in documentCounts.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            types.Add(new TraceGalaxyType
            {
                Key = DocumentTypeKey(kind),
                Label = $"Document · {kind}",
                IsDocument = true,
                Count = documentCounts[kind]
            });
        }

        return types;
    }

    private static void PlaceOnRing(int count, double radius, double[] centerX, double[] centerY)
    {
        for (var index = 0; index < count; index++)
        {
            var angle = (-Math.PI / 2) + (2 * Math.PI * index / count);
            centerX[index] = Math.Cos(angle) * radius;
            centerY[index] = Math.Sin(angle) * radius;
        }
    }

    private static bool Overlaps(
        IReadOnlyList<ClusterBox> boxes,
        IReadOnlyList<double> centerX,
        IReadOnlyList<double> centerY)
    {
        for (var outer = 0; outer < boxes.Count; outer++)
        {
            for (var inner = outer + 1; inner < boxes.Count; inner++)
            {
                var requiredX = ((boxes[outer].Width + boxes[inner].Width) / 2) + ClusterGap;
                var requiredY = ((boxes[outer].Height + boxes[inner].Height) / 2) + ClusterGap;
                if (Math.Abs(centerX[outer] - centerX[inner]) < requiredX &&
                    Math.Abs(centerY[outer] - centerY[inner]) < requiredY)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string FormatKind(TraceNodeKind kind)
    {
        var name = kind.ToString();
        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsUpper(name[index]) && !char.IsUpper(name[index - 1]))
            {
                builder.Append(' ');
            }

            builder.Append(name[index]);
        }

        return builder.ToString();
    }

    private sealed record ClusterBox(
        TraceGalaxyType Type,
        int Columns,
        int Rows,
        double GridWidth,
        double Width,
        double Height)
    {
        public static ClusterBox For(TraceGalaxyType type, int count)
        {
            var target = Math.Sqrt(count * (NodeHeight + NodeGapY) / (NodeWidth + NodeGapX));
            var columns = Math.Clamp((int)Math.Ceiling(target), 1, MaxColumns);
            var rows = (count + columns - 1) / columns;
            var gridWidth = (columns * NodeWidth) + ((columns - 1) * NodeGapX);
            return new ClusterBox(
                type,
                columns,
                rows,
                gridWidth,
                Math.Max(gridWidth + (2 * ClusterPad), MinimumClusterWidth),
                LabelHeight + (rows * NodeHeight) + ((rows - 1) * NodeGapY) + (2 * ClusterPad));
        }
    }
}
