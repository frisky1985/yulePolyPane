namespace PolyPane.Core.Traceability;

public static class TraceGraphBuilder
{
    public static TraceGraph Build(TraceScanResult scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var diagnostics = new List<TraceDiagnostic>(scan.Diagnostics);
        var declarations = scan.Declarations
            .OrderBy(declaration => declaration.Source.FilePath, StringComparer.Ordinal)
            .ThenBy(declaration => declaration.Source.Line)
            .ToList();

        var nodes = new List<TraceNode>();
        var byKey = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            var node = declaration.ToNode();
            var key = TraceIdentity.CreateKey(node.Id);
            if (byKey.TryGetValue(key, out var existing))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DuplicateId,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = node.Id,
                    Source = node.Source,
                    Message = $"'{node.Id}' is declared more than once. Keeping {existing.Source.DisplayName} and ignoring {node.Source.DisplayName}."
                });
                continue;
            }

            byKey[key] = node;
            nodes.Add(node);
        }

        var relations = new List<TraceRelation>();
        var relationKeys = new HashSet<RelationKey>();
        foreach (var declaration in declarations)
        {
            var fromKey = TraceIdentity.CreateKey(declaration.Id);
            if (!byKey.TryGetValue(fromKey, out var source))
            {
                continue;
            }

            foreach (var link in declaration.Links)
            {
                var toKey = TraceIdentity.CreateKey(link.Target);
                if (!relationKeys.Add(new RelationKey(fromKey, toKey, link.Kind)))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.DuplicateRelation,
                        Severity = TraceDiagnosticSeverity.Error,
                        NodeId = source.Id,
                        Source = declaration.Source,
                        Message = $"Relation '{source.Id}' --{link.Kind.ToDeclarationName()}--> {link.Target} is declared more than once."
                    });
                    continue;
                }

                relations.Add(new TraceRelation
                {
                    From = source.Id,
                    To = TraceIdentity.Normalize(link.Target),
                    Kind = link.Kind,
                    Provenance = "markdown",
                    Status = TraceLinkStatus.Active,
                    ObservedSourceRevision = source.Revision
                });
            }
        }

        var references = new List<TraceInlineReference>(scan.References);
        foreach (var reference in references)
        {
            if (!byKey.ContainsKey(TraceIdentity.CreateKey(reference.TargetId)))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownInlineReference,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = reference.OwnerId,
                    Source = reference.Source,
                    Message = $"The reference [[{reference.TargetId}]] at {reference.Source.DisplayName} has no matching item."
                });
                continue;
            }

            if (reference.OwnerId is not null && TraceIdentity.IsSameId(reference.OwnerId, reference.TargetId))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.SelfInlineReference,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = reference.OwnerId,
                    Source = reference.Source,
                    Message = $"'{reference.OwnerId}' references itself at {reference.Source.DisplayName}."
                });
            }
        }

        return new TraceGraph(nodes, relations, diagnostics, references);
    }

    internal readonly record struct RelationKey(string FromKey, string ToKey, TraceRelationKind Kind)
    {
        public static RelationKey From(TraceRelation relation) => new(
            TraceIdentity.CreateKey(relation.From),
            TraceIdentity.CreateKey(relation.To),
            relation.Kind);
    }
}
