namespace PolyPane.Core.Traceability;

public enum TraceAssessmentStatus
{
    NotStarted,
    InProgress,
    Ready,
    Blocked
}

public sealed record TraceProcessAssessment
{
    public required string Process { get; init; }
    public required TraceAssessmentStatus Status { get; init; }
    public required int NodeCount { get; init; }
    public required IReadOnlyList<TraceDiagnostic> Findings { get; init; }

    public int GapCount => Findings.Count(finding =>
        finding.Severity == TraceDiagnosticSeverity.Warning &&
        finding.Code is not (TraceDiagnosticCode.SuspectRelation or TraceDiagnosticCode.MissingTestResult));

    public int SuspectCount => Findings.Count(finding =>
        finding.Code == TraceDiagnosticCode.SuspectRelation);

    public int ErrorCount => Findings.Count(finding => finding.Severity == TraceDiagnosticSeverity.Error);

    public string Reason => Status switch
    {
        TraceAssessmentStatus.NotStarted => "No work products mapped.",
        TraceAssessmentStatus.Blocked => $"{ErrorCount} blocking error(s).",
        TraceAssessmentStatus.InProgress => DescribeOpenItems(),
        _ => "All required links present."
    };

    private string DescribeOpenItems()
    {
        var parts = new List<string>();
        if (GapCount > 0)
        {
            parts.Add($"{GapCount} open gap(s)");
        }

        if (SuspectCount > 0)
        {
            parts.Add($"{SuspectCount} suspect link(s)");
        }

        return string.Join(" and ", parts) + ".";
    }
}

/// <summary>
/// Derives process status from rule findings. It reports status and counts only,
/// never a compliance score or percentage.
/// </summary>
public sealed record TraceAssuranceReport
{
    public required IReadOnlyList<TraceProcessAssessment> Processes { get; init; }
    public required TraceAssessmentStatus Status { get; init; }
    public required int NodeCount { get; init; }
    public required IReadOnlyList<TraceDiagnostic> UnassignedErrors { get; init; }

    public int GapCount => Processes.Sum(process => process.GapCount);

    public int SuspectCount => Processes.Sum(process => process.SuspectCount);

    public int ErrorCount => Processes.Sum(process => process.ErrorCount) + UnassignedErrors.Count;

    public int ReadyCount => Processes.Count(process => process.Status == TraceAssessmentStatus.Ready);

    public string Summary =>
        $"{ReadyCount}/{Processes.Count} ready · {GapCount} gaps · {SuspectCount} suspect · {ErrorCount} errors";
}

public static class TraceAssurance
{
    public static TraceAssuranceReport Assess(TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var nodeKeysByProcess = TraceProcessValues.All.ToDictionary(
            process => process,
            _ => new HashSet<string>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        var processesByNodeKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var node in graph.Nodes)
        {
            var key = TraceIdentity.CreateKey(node.Id);
            var processes = TraceProcessRules.EffectiveProcesses(node);
            processesByNodeKey[key] = processes.ToList();
            foreach (var process in processes)
            {
                if (nodeKeysByProcess.TryGetValue(process, out var keys))
                {
                    keys.Add(key);
                }
            }
        }

        var findingsByProcess = TraceProcessValues.All.ToDictionary(
            process => process,
            _ => new List<TraceDiagnostic>(),
            StringComparer.Ordinal);
        var unassignedErrors = new List<TraceDiagnostic>();

        foreach (var diagnostic in graph.Diagnostics)
        {
            if (diagnostic.Process is { } declared && findingsByProcess.TryGetValue(declared, out var declaredFindings))
            {
                declaredFindings.Add(diagnostic);
                continue;
            }

            if (diagnostic.NodeId is { } nodeId &&
                processesByNodeKey.TryGetValue(TraceIdentity.CreateKey(nodeId), out var processes))
            {
                foreach (var process in processes)
                {
                    if (findingsByProcess.TryGetValue(process, out var nodeFindings))
                    {
                        nodeFindings.Add(diagnostic);
                    }
                }

                continue;
            }

            if (diagnostic.Severity == TraceDiagnosticSeverity.Error)
            {
                unassignedErrors.Add(diagnostic);
            }
        }

        var assessments = new List<TraceProcessAssessment>(TraceProcessValues.All.Count);
        foreach (var process in TraceProcessValues.All)
        {
            var nodeCount = nodeKeysByProcess[process].Count;
            var findings = findingsByProcess[process]
                .DistinctBy(finding => (finding.Code, finding.NodeId, finding.Message))
                .OrderByDescending(finding => finding.Severity)
                .ThenBy(finding => finding.Code)
                .ThenBy(finding => finding.NodeId, StringComparer.Ordinal)
                .ThenBy(finding => finding.Message, StringComparer.Ordinal)
                .ToList();
            var errors = findings.Count(finding => finding.Severity == TraceDiagnosticSeverity.Error);
            // A missing test result is a separate fact, reported as its own warning;
            // it does not turn a fully linked process into "in progress".
            var openWarnings = findings.Count(finding =>
                finding.Severity == TraceDiagnosticSeverity.Warning &&
                finding.Code != TraceDiagnosticCode.MissingTestResult);
            var processStatus = nodeCount == 0
                ? TraceAssessmentStatus.NotStarted
                : errors > 0
                    ? TraceAssessmentStatus.Blocked
                    : openWarnings > 0
                        ? TraceAssessmentStatus.InProgress
                        : TraceAssessmentStatus.Ready;

            assessments.Add(new TraceProcessAssessment
            {
                Process = process,
                Status = processStatus,
                NodeCount = nodeCount,
                Findings = findings
            });
        }

        var hasErrors = graph.Diagnostics.Any(diagnostic => diagnostic.Severity == TraceDiagnosticSeverity.Error);
        var started = assessments.Where(assessment => assessment.NodeCount > 0).ToList();
        var status = hasErrors
            ? TraceAssessmentStatus.Blocked
            : started.Count == 0
                ? TraceAssessmentStatus.NotStarted
                : started.All(assessment => assessment.Status == TraceAssessmentStatus.Ready)
                    ? TraceAssessmentStatus.Ready
                    : TraceAssessmentStatus.InProgress;

        return new TraceAssuranceReport
        {
            Processes = assessments,
            Status = status,
            NodeCount = graph.Nodes.Count,
            UnassignedErrors = unassignedErrors
        };
    }
}
