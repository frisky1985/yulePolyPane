namespace PolyPane.Core.Traceability;

internal static class TraceRules
{
    public static bool IsRuleCode(TraceDiagnosticCode code) => code is
        TraceDiagnosticCode.DanglingTarget or
        TraceDiagnosticCode.IsolatedNode or
        TraceDiagnosticCode.MissingAllocation or
        TraceDiagnosticCode.MissingImplementation or
        TraceDiagnosticCode.MissingVerification or
        TraceDiagnosticCode.MissingRefinement or
        TraceDiagnosticCode.MissingImpact or
        TraceDiagnosticCode.MissingUpstreamTrace or
        TraceDiagnosticCode.UnexpectedProcessAssignment or
        TraceDiagnosticCode.SuspectRelation or
        TraceDiagnosticCode.MissingTestResult;

    public static IEnumerable<TraceDiagnostic> Evaluate(
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyList<TraceRelation> relations,
        IReadOnlyDictionary<string, List<TraceRelation>> outgoing,
        IReadOnlyDictionary<string, List<TraceRelation>> incoming)
    {
        var nodesByKey = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            nodesByKey.TryAdd(TraceIdentity.CreateKey(node.Id), node);
        }

        TraceNode? Resolve(string id) =>
            nodesByKey.TryGetValue(TraceIdentity.CreateKey(id), out var found) ? found : null;

        foreach (var relation in relations)
        {
            if (Resolve(relation.To) is null)
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DanglingTarget,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = relation.From,
                    Message = $"Relation '{relation.Describe()}' targets an unknown node '{relation.To}'."
                };
            }

            if (Resolve(relation.From) is null)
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

            foreach (var diagnostic in TraceProcessRules.EvaluateNode(node, outgoingRelations, incomingRelations, Resolve))
            {
                yield return diagnostic;
            }

            if (node.Kind is TraceNodeKind.ChangeRequest or TraceNodeKind.Problem &&
                !outgoingRelations.Any(relation =>
                    relation.Kind == TraceRelationKind.Affects &&
                    relation.Status != TraceLinkStatus.Retracted))
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingImpact,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"'{node.Id}' has no 'affects' link to the item it changes."
                };
            }

            // A test without a recorded result is an incomplete record, not a
            // verdict: the rule only says the result was never written down.
            if (TraceTestCoverage.IsTestKind(node.Kind) &&
                node.GetAttribute(TraceAttributeNames.Result) is null)
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingTestResult,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"'{node.Id}' is a test item without a recorded 'result'."
                };
            }

            if (node.GetAttribute(TraceAttributeNames.Defect) is { } defect &&
                Resolve(defect) is null)
            {
                yield return new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DanglingTarget,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"'{node.Id}' names defect '{defect}', which is not part of this graph."
                };
            }
        }
    }
}
