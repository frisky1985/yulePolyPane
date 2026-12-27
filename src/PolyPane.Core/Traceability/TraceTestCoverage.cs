namespace PolyPane.Core.Traceability;

/// <summary>What a single test item recorded about its last run.</summary>
public enum TraceTestOutcome
{
    NotRecorded,
    Pass,
    Fail,
    Blocked,
    NotRun
}

/// <summary>How one requirement stands against its verification tests.</summary>
public enum TraceCoverageState
{
    Covered,
    Failed,
    Blocked,
    NotRun,
    Uncovered
}

public sealed record TraceCoverageEntry
{
    public required string RequirementId { get; init; }
    public required TraceCoverageState State { get; init; }
    public IReadOnlyList<string> TestIds { get; init; } = [];
}

/// <summary>
/// Counts requirements against the results their verification tests recorded.
/// It is a fact count: no percentage, no threshold, and no effect on the process
/// assessments, which keep using the trace rules alone.
/// </summary>
public sealed record TraceTestCoverage
{
    private static readonly HashSet<TraceNodeKind> RequirementKinds =
    [
        TraceNodeKind.SystemRequirement,
        TraceNodeKind.SystemArchitecture,
        TraceNodeKind.SoftwareRequirement,
        TraceNodeKind.SoftwareArchitecture,
        TraceNodeKind.SoftwareDetailedDesign,
        TraceNodeKind.CodeUnit,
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

    public IReadOnlyList<TraceCoverageEntry> Entries { get; init; } = [];
    public int Covered { get; init; }
    public int Failed { get; init; }
    public int Blocked { get; init; }
    public int NotRun { get; init; }
    public int Uncovered { get; init; }

    public int Total => Entries.Count;

    public static bool IsTestKind(TraceNodeKind kind) => TestKinds.Contains(kind);

    public static TraceTestOutcome OutcomeOf(TraceNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var value = node.GetAttribute(TraceAttributeNames.Result);
        if (value is null)
        {
            return TraceTestOutcome.NotRecorded;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "pass" => TraceTestOutcome.Pass,
            "fail" => TraceTestOutcome.Fail,
            "blocked" => TraceTestOutcome.Blocked,
            "not_run" => TraceTestOutcome.NotRun,
            _ => TraceTestOutcome.NotRecorded
        };
    }

    public static TraceTestCoverage Build(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var entries = new List<TraceCoverageEntry>();
        var covered = 0;
        var failed = 0;
        var blocked = 0;
        var notRun = 0;
        var uncovered = 0;

        foreach (var node in graph.Nodes)
        {
            if (!RequirementKinds.Contains(node.Kind))
            {
                continue;
            }

            var testIds = new List<string>();
            var outcomes = new List<TraceTestOutcome>();
            foreach (var relation in graph.GetOutgoing(node.Id))
            {
                if (relation.Kind != TraceRelationKind.VerifiedBy ||
                    relation.Status == TraceLinkStatus.Retracted)
                {
                    continue;
                }

                if (!graph.TryGetNode(relation.To, out var target) || !IsTestKind(target.Kind))
                {
                    continue;
                }

                if (testIds.Contains(target.Id, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                testIds.Add(target.Id);
                outcomes.Add(OutcomeOf(target));
            }

            var state = Classify(outcomes);
            switch (state)
            {
                case TraceCoverageState.Covered:
                    covered++;
                    break;
                case TraceCoverageState.Failed:
                    failed++;
                    break;
                case TraceCoverageState.Blocked:
                    blocked++;
                    break;
                case TraceCoverageState.NotRun:
                    notRun++;
                    break;
                default:
                    uncovered++;
                    break;
            }

            entries.Add(new TraceCoverageEntry
            {
                RequirementId = node.Id,
                State = state,
                TestIds = testIds
            });
        }

        return new TraceTestCoverage
        {
            Entries = [.. entries.OrderBy(entry => entry.RequirementId, StringComparer.OrdinalIgnoreCase)],
            Covered = covered,
            Failed = failed,
            Blocked = blocked,
            NotRun = notRun,
            Uncovered = uncovered
        };
    }

    /// <summary>
    /// A pass anywhere wins; otherwise the strongest recorded state is reported.
    /// Missing results and explicit not_run both count as "not run".
    /// </summary>
    public static TraceCoverageState StateOf(IReadOnlyList<TraceTestOutcome> outcomes) =>
        Classify(outcomes);

    private static TraceCoverageState Classify(IReadOnlyList<TraceTestOutcome> outcomes)
    {
        if (outcomes.Count == 0)
        {
            return TraceCoverageState.Uncovered;
        }

        if (outcomes.Contains(TraceTestOutcome.Pass))
        {
            return TraceCoverageState.Covered;
        }

        if (outcomes.Contains(TraceTestOutcome.Fail))
        {
            return TraceCoverageState.Failed;
        }

        return outcomes.Contains(TraceTestOutcome.Blocked)
            ? TraceCoverageState.Blocked
            : TraceCoverageState.NotRun;
    }
}
