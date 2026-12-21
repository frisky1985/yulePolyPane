namespace PolyPane.Core.Traceability;

internal static class TraceRules
{
    public static bool IsRuleCode(TraceDiagnosticCode code) => code is
        TraceDiagnosticCode.DanglingTarget or
        TraceDiagnosticCode.IsolatedNode or
        TraceDiagnosticCode.MissingAllocation or
        TraceDiagnosticCode.MissingImplementation or
        TraceDiagnosticCode.MissingVerification or
        TraceDiagnosticCode.SuspectRelation;
    public static IEnumerable<TraceDiagnostic> Evaluate(
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyList<TraceRelation> relations,
        IReadOnlyDictionary<string, List<TraceRelation>> outgoing,
        IReadOnlyDictionary<string, List<TraceRelation>> incoming)
    {
        var nodeKeys = new HashSet<string>(
            nodes.Select(node => TraceIdentity.CreateKey(node.Id)),
            StringComparer.Ordinal);

        foreach (var relation in relations)
        {
            if (!nodeKeys.Contains(TraceIdentity.CreateKey(relation.To)))
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DanglingTarget,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = relation.From,
                    Message = $"Relation '{relation.Describe()}' targets an unknown node '{relation.To}'."
                };
            }

            if (!nodeKeys.Contains(TraceIdentity.CreateKey(relation.From)))
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DanglingTarget,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = relation.To,
                    Message = $"Relation '{relation.Describe()}' starts at an unknown node '{relation.From}'."
                };
            }

            if (relation.Status == TraceLinkStatus.Suspect)
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.SuspectRelation,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = relation.From,
                    Message = $"Relation '{relation.Describe()}' is suspect because an upstream item changed after it was observed."
                };
            }
        }

        foreach (var node in nodes)
        {
            var key = TraceIdentity.CreateKey(node.Id);
            var outgoingRelations = outgoing.TryGetValue(key, out var outList) ? outList : [];
            var incomingRelations = incoming.TryGetValue(key, out var inList) ? inList : [];

            if (outgoingRelations.Count == 0 && incomingRelations.Count == 0)
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.IsolatedNode,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"'{node.Id}' has no trace links in either direction."
                };
            }

            if (node.Kind == TraceNodeKind.SystemRequirement &&
                !HasOutgoing(outgoingRelations, TraceRelationKind.AllocatedTo))
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingAllocation,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"System requirement '{node.Id}' is not allocated to a downstream item."
                };
            }

            if (node.Kind == TraceNodeKind.SoftwareRequirement &&
                !HasOutgoing(outgoingRelations, TraceRelationKind.Implements))
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingImplementation,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"Software requirement '{node.Id}' has no 'implements' link to design or code."
                };
            }

            if (node.Kind is TraceNodeKind.SystemRequirement or TraceNodeKind.SoftwareRequirement &&
                !HasOutgoing(outgoingRelations, TraceRelationKind.VerifiedBy))
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingVerification,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"Requirement '{node.Id}' has no 'verified_by' link to a test."
                };
            }
        }
    }

    private static bool HasOutgoing(
        List<TraceRelation> relations,
        TraceRelationKind kind) =>
        relations.Any(relation => relation.Kind == kind);
}
