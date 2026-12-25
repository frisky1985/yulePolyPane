namespace PolyPane.Core.Traceability;

/// <summary>Where a member of a requirement chain sits in the V model.</summary>
public enum TraceChainStage
{
    Requirement,
    Design,
    Code,
    Test
}

public sealed record TraceChainNode
{
    public required string Id { get; init; }

    public required TraceNodeKind Kind { get; init; }

    public required TraceChainStage Stage { get; init; }

    /// <summary>Edge that reached this member; null for the requirement the chain starts at.</summary>
    public TraceRelationKind? ReachedBy { get; init; }

    public string? ParentId { get; init; }

    public int Depth { get; init; }
}

/// <summary>One gap already reported for a chain member, carried through unchanged.</summary>
public sealed record TraceChainBreak
{
    public required string ItemId { get; init; }

    public required TraceDiagnosticCode Code { get; init; }

    public required string Summary { get; init; }
}

/// <summary>
/// Flattens "requirement to design to code to test" for one requirement by walking the
/// existing relations. Membership and breaks come from the graph as it stands: nothing is
/// re-judged here, and no new identity, relation or rule is introduced.
/// </summary>
public sealed record TraceChain
{
    private static readonly HashSet<TraceNodeKind> RootKinds =
    [
        TraceNodeKind.StakeholderRequirement,
        TraceNodeKind.SystemRequirement,
        TraceNodeKind.SoftwareRequirement
    ];

    private static readonly HashSet<TraceNodeKind> RequirementKinds =
    [
        TraceNodeKind.StakeholderRequirement,
        TraceNodeKind.SystemRequirement,
        TraceNodeKind.SoftwareRequirement
    ];

    private static readonly HashSet<TraceNodeKind> DesignKinds =
    [
        TraceNodeKind.SystemArchitecture,
        TraceNodeKind.SoftwareArchitecture,
        TraceNodeKind.SoftwareDetailedDesign,
        TraceNodeKind.HardwareArchitecture,
        TraceNodeKind.HardwareDetailedDesign
    ];

    private static readonly HashSet<TraceNodeKind> TestKinds =
    [
        TraceNodeKind.UnitTest,
        TraceNodeKind.SoftwareIntegrationTest,
        TraceNodeKind.SoftwareQualificationTest,
        TraceNodeKind.SystemIntegrationTest,
        TraceNodeKind.SystemQualificationTest,
        TraceNodeKind.HardwareQualificationTest
    ];

    private const int MaxDepth = 8;

    public required string RootId { get; init; }

    public IReadOnlyList<TraceChainNode> Nodes { get; init; } = [];

    public IReadOnlyList<TraceChainBreak> Breaks { get; init; } = [];

    public bool HasBreaks => Breaks.Count > 0;

    public IReadOnlyList<string> DesignIds => IdsOf(TraceChainStage.Design);

    public IReadOnlyList<string> CodeIds => IdsOf(TraceChainStage.Code);

    public IReadOnlyList<string> TestIds => IdsOf(TraceChainStage.Test);

    /// <summary>Builds the chain for a requirement item; null when the item is not a requirement.</summary>
    public static TraceChain? Build(TraceGraph graph, string? itemId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (string.IsNullOrWhiteSpace(itemId) || !graph.TryGetNode(itemId, out var root))
        {
            return null;
        }

        if (!RootKinds.Contains(root.Kind))
        {
            return null;
        }

        var nodes = new List<TraceChainNode>
        {
            new()
            {
                Id = root.Id,
                Kind = root.Kind,
                Stage = StageOf(root.Kind)!.Value,
                Depth = 0
            }
        };
        var seen = new HashSet<string>(StringComparer.Ordinal) { TraceIdentity.CreateKey(root.Id) };
        var queue = new Queue<(TraceNode Node, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            var (node, depth) = queue.Dequeue();
            if (depth >= MaxDepth)
            {
                continue;
            }

            foreach (var relation in graph.GetOutgoing(node.Id))
            {
                if (relation.Status == TraceLinkStatus.Retracted || relation.Kind == TraceRelationKind.Affects)
                {
                    continue;
                }

                if (!graph.TryGetNode(relation.To, out var target))
                {
                    continue;
                }

                var stage = StageOf(target.Kind);
                if (stage is null)
                {
                    continue;
                }

                if (!seen.Add(TraceIdentity.CreateKey(target.Id)))
                {
                    continue;
                }

                nodes.Add(new TraceChainNode
                {
                    Id = target.Id,
                    Kind = target.Kind,
                    Stage = stage.Value,
                    ReachedBy = relation.Kind,
                    ParentId = node.Id,
                    Depth = depth + 1
                });
                queue.Enqueue((target, depth + 1));
            }
        }

        var members = new HashSet<string>(
            nodes.Select(node => TraceIdentity.CreateKey(node.Id)),
            StringComparer.Ordinal);
        var breaks = graph.Diagnostics
            .Where(diagnostic => diagnostic.NodeId is not null &&
                                 TraceGapCodes.IsGap(diagnostic.Code) &&
                                 members.Contains(TraceIdentity.CreateKey(diagnostic.NodeId)))
            .Select(diagnostic => new TraceChainBreak
            {
                ItemId = diagnostic.NodeId!,
                Code = diagnostic.Code,
                Summary = diagnostic.Message
            })
            .ToList();

        return new TraceChain
        {
            RootId = root.Id,
            Nodes = nodes,
            Breaks = breaks
        };
    }

    /// <summary>Builds one chain per requirement, ordered by item id, for exports.</summary>
    public static IReadOnlyList<TraceChain> BuildAll(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var chains = new List<TraceChain>();
        foreach (var node in graph.Nodes
                     .Where(node => RootKinds.Contains(node.Kind))
                     .OrderBy(node => node.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (Build(graph, node.Id) is { } chain)
            {
                chains.Add(chain);
            }
        }

        return chains;
    }

    public static TraceChainStage? StageOf(TraceNodeKind kind) => kind switch
    {
        _ when RequirementKinds.Contains(kind) => TraceChainStage.Requirement,
        _ when DesignKinds.Contains(kind) => TraceChainStage.Design,
        TraceNodeKind.CodeUnit => TraceChainStage.Code,
        _ when TestKinds.Contains(kind) => TraceChainStage.Test,
        _ => null
    };

    public static string StageName(TraceChainStage stage) => stage switch
    {
        TraceChainStage.Requirement => "Requirement",
        TraceChainStage.Design => "Design",
        TraceChainStage.Code => "Code",
        _ => "Test"
    };

    private IReadOnlyList<string> IdsOf(TraceChainStage stage) =>
        [.. Nodes.Where(node => node.Stage == stage && node.Id != RootId).Select(node => node.Id)];
}
