namespace PolyPane.Core.Traceability;

public sealed record TraceIncomingOption(
    TraceRelationKind Kind,
    IReadOnlyList<TraceNodeKind> SourceKinds);

public sealed record TraceOutgoingRequirement(
    TraceRelationKind Kind,
    IReadOnlyList<TraceNodeKind> TargetKinds);

public sealed record TraceProcessRule(
    string Process,
    TraceNodeKind Kind,
    IReadOnlyList<TraceIncomingOption> Incoming,
    IReadOnlyList<TraceOutgoingRequirement> Outgoing);

/// <summary>
/// Required traceability relations for SYS.1-5 and SWE.1-6. Rules are keyed by
/// process and work product kind, and every finding names the process it belongs to.
/// </summary>
public static class TraceProcessRules
{
    private static readonly Dictionary<TraceNodeKind, string> DefaultProcesses = new()
    {
        [TraceNodeKind.StakeholderRequirement] = "SYS.1",
        [TraceNodeKind.SystemRequirement] = "SYS.2",
        [TraceNodeKind.SystemArchitecture] = "SYS.3",
        [TraceNodeKind.SystemIntegrationTest] = "SYS.4",
        [TraceNodeKind.SystemQualificationTest] = "SYS.5",
        [TraceNodeKind.SoftwareRequirement] = "SWE.1",
        [TraceNodeKind.SoftwareArchitecture] = "SWE.2",
        [TraceNodeKind.SoftwareDetailedDesign] = "SWE.3",
        [TraceNodeKind.CodeUnit] = "SWE.3",
        [TraceNodeKind.UnitTest] = "SWE.4",
        [TraceNodeKind.SoftwareIntegrationTest] = "SWE.5",
        [TraceNodeKind.SoftwareQualificationTest] = "SWE.6",
        [TraceNodeKind.HardwareRequirement] = "HWE.1",
        [TraceNodeKind.HardwareArchitecture] = "HWE.2",
        [TraceNodeKind.HardwareDetailedDesign] = "HWE.3",
        [TraceNodeKind.HardwareQualificationTest] = "HWE.4"
    };

    private static readonly Dictionary<string, int> ProcessOrder = TraceProcessValues.All
        .Select((process, index) => (process, index))
        .ToDictionary(item => item.process, item => item.index, StringComparer.Ordinal);

    private static readonly Dictionary<(string Process, TraceNodeKind Kind), TraceProcessRule> RuleIndex;

    public static IReadOnlyList<TraceProcessRule> All { get; } =
    [
        Rule("SYS.1", TraceNodeKind.StakeholderRequirement,
            [Out(TraceRelationKind.Refines, TraceNodeKind.SystemRequirement)]),

        Rule("SYS.2", TraceNodeKind.SystemRequirement,
            [
                Out(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemArchitecture, TraceNodeKind.SoftwareArchitecture, TraceNodeKind.HardwareArchitecture),
                Out(TraceRelationKind.VerifiedBy, TraceNodeKind.SystemQualificationTest, TraceNodeKind.SystemIntegrationTest)
            ],
            [In(TraceRelationKind.Refines, TraceNodeKind.StakeholderRequirement)]),

        Rule("SYS.3", TraceNodeKind.SystemArchitecture,
            [
                Out(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemArchitecture, TraceNodeKind.SoftwareArchitecture, TraceNodeKind.HardwareArchitecture),
                Out(TraceRelationKind.VerifiedBy, TraceNodeKind.SystemIntegrationTest)
            ],
            [In(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemRequirement)]),

        Rule("SYS.4", TraceNodeKind.SystemIntegrationTest,
            [],
            [In(TraceRelationKind.VerifiedBy, TraceNodeKind.SystemArchitecture)]),

        Rule("SYS.5", TraceNodeKind.SystemQualificationTest,
            [],
            [In(TraceRelationKind.VerifiedBy, TraceNodeKind.SystemRequirement)]),

        Rule("SWE.1", TraceNodeKind.SoftwareRequirement,
            [
                Out(
                    TraceRelationKind.Implements,
                    TraceNodeKind.SoftwareArchitecture,
                    TraceNodeKind.SoftwareDetailedDesign,
                    TraceNodeKind.CodeUnit),
                Out(
                    TraceRelationKind.VerifiedBy,
                    TraceNodeKind.SoftwareQualificationTest,
                    TraceNodeKind.SoftwareIntegrationTest)
            ],
            [
                In(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemRequirement),
                In(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemArchitecture),
                In(TraceRelationKind.Refines, TraceNodeKind.SystemRequirement)
            ]),

        Rule("SWE.2", TraceNodeKind.SoftwareArchitecture,
            [
                Out(
                    TraceRelationKind.Implements,
                    TraceNodeKind.SoftwareDetailedDesign,
                    TraceNodeKind.CodeUnit),
                Out(TraceRelationKind.VerifiedBy, TraceNodeKind.SoftwareIntegrationTest)
            ],
            [
                In(TraceRelationKind.Implements, TraceNodeKind.SoftwareRequirement),
                In(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemArchitecture)
            ]),

        Rule("SWE.3", TraceNodeKind.SoftwareDetailedDesign,
            [Out(TraceRelationKind.Implements, TraceNodeKind.CodeUnit)],
            [In(TraceRelationKind.Implements, TraceNodeKind.SoftwareArchitecture)]),

        Rule("SWE.3", TraceNodeKind.CodeUnit,
            [Out(TraceRelationKind.VerifiedBy, TraceNodeKind.UnitTest)],
            [In(TraceRelationKind.Implements, TraceNodeKind.SoftwareDetailedDesign)]),

        Rule("SWE.4", TraceNodeKind.UnitTest,
            [],
            [In(TraceRelationKind.VerifiedBy, TraceNodeKind.CodeUnit)]),

        Rule("SWE.5", TraceNodeKind.SoftwareIntegrationTest,
            [],
            [In(TraceRelationKind.VerifiedBy, TraceNodeKind.SoftwareArchitecture)]),

        Rule("SWE.6", TraceNodeKind.SoftwareQualificationTest,
            [],
            [In(TraceRelationKind.VerifiedBy, TraceNodeKind.SoftwareRequirement)]),

        Rule("HWE.1", TraceNodeKind.HardwareRequirement,
            [
                Out(TraceRelationKind.Implements, TraceNodeKind.HardwareArchitecture, TraceNodeKind.HardwareDetailedDesign),
                Out(TraceRelationKind.AllocatedTo, TraceNodeKind.HardwareArchitecture),
                Out(TraceRelationKind.VerifiedBy, TraceNodeKind.HardwareQualificationTest)
            ],
            [
                In(TraceRelationKind.AllocatedTo, TraceNodeKind.SystemRequirement),
                In(TraceRelationKind.Refines, TraceNodeKind.StakeholderRequirement)
            ]),

        Rule("HWE.2", TraceNodeKind.HardwareArchitecture,
            [
                Out(TraceRelationKind.Implements, TraceNodeKind.HardwareDetailedDesign),
                Out(TraceRelationKind.VerifiedBy, TraceNodeKind.HardwareQualificationTest)
            ],
            [
                In(TraceRelationKind.Implements, TraceNodeKind.HardwareRequirement),
                In(TraceRelationKind.AllocatedTo, TraceNodeKind.HardwareRequirement, TraceNodeKind.SystemRequirement)
            ]),

        Rule("HWE.3", TraceNodeKind.HardwareDetailedDesign,
            [],
            [In(TraceRelationKind.Implements, TraceNodeKind.HardwareRequirement, TraceNodeKind.HardwareArchitecture)]),

        Rule("HWE.4", TraceNodeKind.HardwareQualificationTest,
            [],
            [In(TraceRelationKind.VerifiedBy, TraceNodeKind.HardwareRequirement, TraceNodeKind.HardwareArchitecture)])
    ];

    static TraceProcessRules()
    {
        RuleIndex = All.ToDictionary(rule => (rule.Process, rule.Kind));
    }

    public static string? DefaultProcessFor(TraceNodeKind kind) =>
        DefaultProcesses.TryGetValue(kind, out var process) ? process : null;

    public static IReadOnlyList<string> EffectiveProcesses(TraceNode node)
    {
        var processes = new List<string>();
        if (DefaultProcessFor(node.Kind) is { } fallback)
        {
            processes.Add(fallback);
        }

        foreach (var declared in node.Processes)
        {
            if (!TraceProcessValues.IsKnown(declared))
            {
                continue;
            }

            var canonical = TraceProcessValues.Canonicalize(declared);
            if (!processes.Contains(canonical, StringComparer.Ordinal))
            {
                processes.Add(canonical);
            }
        }

        return [.. processes.OrderBy(process => ProcessOrder[process])];
    }

    public static TraceProcessRule? Find(string process, TraceNodeKind kind) =>
        RuleIndex.TryGetValue((process, kind), out var rule) ? rule : null;

    public static TraceDiagnosticCode MissingCodeFor(TraceRelationKind kind) => kind switch
    {
        TraceRelationKind.Refines => TraceDiagnosticCode.MissingRefinement,
        TraceRelationKind.AllocatedTo => TraceDiagnosticCode.MissingAllocation,
        TraceRelationKind.Implements => TraceDiagnosticCode.MissingImplementation,
        TraceRelationKind.VerifiedBy => TraceDiagnosticCode.MissingVerification,
        TraceRelationKind.Affects => TraceDiagnosticCode.MissingImpact,
        _ => TraceDiagnosticCode.MissingUpstreamTrace
    };

    public static IEnumerable<TraceDiagnostic> EvaluateNode(
        TraceNode node,
        IReadOnlyList<TraceRelation> outgoing,
        IReadOnlyList<TraceRelation> incoming,
        Func<string, TraceNode?> resolve)
    {
        foreach (var declared in node.Processes)
        {
            if (!TraceProcessValues.IsKnown(declared))
            {
                continue;
            }

            var process = TraceProcessValues.Canonicalize(declared);
            if (Find(process, node.Kind) is null)
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnexpectedProcessAssignment,
                    Severity = TraceDiagnosticSeverity.Info,
                    NodeId = node.Id,
                    Process = process,
                    Source = node.Source,
                    Message = $"'{node.Id}' is a {FormatKind(node.Kind)} and is not a {process} work product; the {process} rule does not apply."
                };
            }
        }

        foreach (var process in EffectiveProcesses(node))
        {
            var rule = Find(process, node.Kind);
            if (rule is null)
            {
                continue;
            }

            foreach (var requirement in rule.Outgoing)
            {
                var satisfied = outgoing.Any(relation =>
                    relation.Kind == requirement.Kind &&
                    relation.Status != TraceLinkStatus.Retracted &&
                    resolve(relation.To) is { } target &&
                    requirement.TargetKinds.Contains(target.Kind));
                if (satisfied)
                {
                    continue;
                }

                yield return new TraceDiagnostic
                {
                    Code = MissingCodeFor(requirement.Kind),
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Process = process,
                    Source = node.Source,
                    Message = $"{process}: '{node.Id}' has no '{requirement.Kind.ToDeclarationName()}' link to {FormatKinds(requirement.TargetKinds)}."
                };
            }

            if (rule.Incoming.Count == 0)
            {
                continue;
            }

            var upstream = rule.Incoming.Any(option => incoming.Any(relation =>
                relation.Kind == option.Kind &&
                relation.Status != TraceLinkStatus.Retracted &&
                resolve(relation.From) is { } source &&
                option.SourceKinds.Contains(source.Kind)));
            if (upstream)
            {
                continue;
            }

            var options = string.Join(" or ", rule.Incoming.Select(option =>
                $"'{option.Kind.ToDeclarationName()}' from {FormatKinds(option.SourceKinds)}"));
            yield return new TraceDiagnostic
            {
                Code = TraceDiagnosticCode.MissingUpstreamTrace,
                Severity = TraceDiagnosticSeverity.Warning,
                NodeId = node.Id,
                Process = process,
                Source = node.Source,
                Message = $"{process}: '{node.Id}' has no upstream trace ({options})."
            };
        }
    }

    private static TraceProcessRule Rule(
        string process,
        TraceNodeKind kind,
        TraceOutgoingRequirement[] outgoing,
        TraceIncomingOption[]? incoming = null) =>
        new(process, kind, incoming ?? [], outgoing);

    private static TraceOutgoingRequirement Out(TraceRelationKind kind, params TraceNodeKind[] targets) =>
        new(kind, targets);

    private static TraceIncomingOption In(TraceRelationKind kind, params TraceNodeKind[] sources) =>
        new(kind, sources);

    private static string FormatKinds(IEnumerable<TraceNodeKind> kinds) =>
        string.Join(" or ", kinds.Select(FormatKind));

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
}
