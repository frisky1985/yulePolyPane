using System.Reflection;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Facts an auditor can check without the application: where every link was
/// declared, which gaps the process rules reported and what each gap expected,
/// and which processes the rules cover at all.
/// </summary>
internal static class TraceReviewEvidence
{
    private static readonly IReadOnlyList<(string Process, string Area)> AuditScope =
    [
        ("SYS.1", "System"),
        ("SYS.2", "System"),
        ("SYS.3", "System"),
        ("SYS.4", "System"),
        ("SYS.5", "System"),
        ("SWE.1", "Software"),
        ("SWE.2", "Software"),
        ("SWE.3", "Software"),
        ("SWE.4", "Software"),
        ("SWE.5", "Software"),
        ("SWE.6", "Software"),
        ("HWE.1", "Hardware"),
        ("HWE.2", "Hardware"),
        ("HWE.3", "Hardware"),
        ("HWE.4", "Hardware"),
        ("MAN.3", "Management"),
        ("MAN.5", "Management"),
        ("SUP.1", "Support"),
        ("SUP.8", "Support"),
        ("SUP.9", "Support"),
        ("SUP.10", "Support")
    ];

    public static IReadOnlyList<string> ScopeHeaders() => ["Process", "Area", "Gap rules", "Items", "Gaps"];

    public static IReadOnlyList<string> GapHeaders() =>
        ["ID", "Kind", "Title", "Process", "Owner", "Status", "Gap", "Expected"];

    public static IReadOnlyList<string> EvidenceHeaders() =>
    [
        "From", "Relation", "To", "Link status", "Declared in", "From source", "To source", "Revisions"
    ];

    /// <summary>One sentence naming what the gap rules do and do not cover.</summary>
    public static string ScopeStatement()
    {
        var covered = AuditScope.Where(item => TraceProcessValues.IsKnown(item.Process))
            .Select(item => item.Process)
            .ToList();
        var uncovered = AuditScope.Where(item => !TraceProcessValues.IsKnown(item.Process))
            .Select(item => item.Process)
            .ToList();
        return $"Gap rules cover {covered.Count} of {AuditScope.Count} processes " +
               $"({string.Join(", ", covered)}). Not covered: {string.Join(", ", uncovered)}; " +
               "those are process-level processes without item trace rules, and their items are listed as tables only.";
    }

    public static string ToolVersion
    {
        get
        {
            var informational = typeof(TraceReviewEvidence).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrWhiteSpace(informational))
            {
                return "unknown";
            }

            var cut = informational.IndexOf('+');
            return cut > 0 ? informational[..cut] : informational;
        }
    }

    public static IReadOnlyList<IReadOnlyList<string>> ScopeRows(TraceReviewPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var processes = package.Baseline.Processes
            .ToDictionary(process => process.Process, StringComparer.OrdinalIgnoreCase);
        return
        [
            .. AuditScope.Select(item =>
            {
                processes.TryGetValue(item.Process, out var process);
                return (IReadOnlyList<string>)
                [
                    item.Process,
                    item.Area,
                    TraceProcessValues.IsKnown(item.Process) ? "yes" : "no",
                    (process?.NodeCount ?? 0).ToString(),
                    (process?.GapCount ?? 0).ToString()
                ];
            })
        ];
    }

    /// <summary>
    /// One row per reported gap: the item, the process, the owner to follow up
    /// with, and the relation the rule expected.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> GapRows(TraceReviewPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var matrix = TraceMatrix.FromBaseline(package.Baseline);
        return
        [
            .. matrix.Rows
                .SelectMany(row => row.Cells
                    .Where(cell => cell.HasGap)
                    .Select(cell => (Row: row, Cell: cell)))
                .OrderBy(item => item.Row.Node.Id, StringComparer.Ordinal)
                .ThenBy(item => item.Cell.Process, StringComparer.Ordinal)
                .Select(item => (IReadOnlyList<string>)
                [
                    item.Row.Node.Id,
                    item.Row.Node.Kind.ToString(),
                    item.Row.Node.DisplayTitle,
                    item.Cell.Process,
                    item.Row.Node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty,
                    item.Row.Node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty,
                    string.Join(", ", item.Cell.Gaps),
                    string.Join("; ", item.Cell.Gaps.Select(code => Expectation(item.Cell.Process, item.Row.Node.Kind, code)))
                ])
        ];
    }

    /// <summary>
    /// One row per link: the declaration it came from plus both endpoints'
    /// <c>file:line</c>, so a reviewer can open the Markdown and read the source.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> EvidenceRows(TraceReviewPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var nodes = package.Baseline.Nodes
            .ToDictionary(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal);
        return
        [
            .. package.Baseline.Relations
                .OrderBy(relation => relation.From, StringComparer.Ordinal)
                .ThenBy(relation => relation.To, StringComparer.Ordinal)
                .Select(relation => (IReadOnlyList<string>)
                [
                    relation.From,
                    relation.Kind.ToDeclarationName(),
                    relation.To,
                    relation.Status.ToString(),
                    relation.Provenance,
                    SourceOf(nodes, relation.From),
                    SourceOf(nodes, relation.To),
                    Revisions(nodes, relation)
                ])
        ];
    }

    private static string Expectation(string process, TraceNodeKind kind, TraceDiagnosticCode code)
    {
        if (code == TraceDiagnosticCode.IsolatedNode)
        {
            return "at least one incoming or outgoing link";
        }

        var relation = code switch
        {
            TraceDiagnosticCode.MissingAllocation => TraceRelationKind.AllocatedTo,
            TraceDiagnosticCode.MissingImplementation => TraceRelationKind.Implements,
            TraceDiagnosticCode.MissingVerification => TraceRelationKind.VerifiedBy,
            _ => (TraceRelationKind?)null
        };
        if (relation is not { } wanted)
        {
            return code.ToString();
        }

        var targets = TraceProcessRules.Find(process, kind)?.Outgoing
            .FirstOrDefault(item => item.Kind == wanted)?.TargetKinds;
        var name = wanted.ToDeclarationName();
        return targets is null || targets.Count == 0
            ? $"outgoing {name}"
            : $"outgoing {name} → {string.Join(" / ", targets.Select(target => target.ToString()))}";
    }

    private static string SourceOf(
        IReadOnlyDictionary<string, TraceNode> nodes,
        string id) =>
        nodes.TryGetValue(TraceIdentity.CreateKey(id), out var node)
            ? node.Source.DisplayName
            : "(not in baseline)";

    private static string Revisions(
        IReadOnlyDictionary<string, TraceNode> nodes,
        TraceRelation relation)
    {
        var from = nodes.TryGetValue(TraceIdentity.CreateKey(relation.From), out var fromNode)
            ? fromNode.Revision
            : "?";
        var to = nodes.TryGetValue(TraceIdentity.CreateKey(relation.To), out var toNode)
            ? toNode.Revision
            : "?";
        var observed = string.IsNullOrWhiteSpace(relation.ObservedSourceRevision)
            ? string.Empty
            : $" (observed {relation.ObservedSourceRevision})";
        return $"{from} → {to}{observed}";
    }
}
