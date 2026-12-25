namespace PolyPane.Core.Traceability;

public enum TraceImportChangeCode
{
    Added,
    Changed,
    Missing,
    LinkAdded,
    LinkRemoved
}

/// <summary>One difference between an imported file and the scanned graph.</summary>
public sealed record TraceImportChange(TraceImportChangeCode Code, string Identifier, string Detail);

/// <summary>
/// What an imported file would change relative to the current graph. The import
/// still never writes: this is the review a person needs before editing Markdown.
/// </summary>
public sealed record TraceImportDiff
{
    public IReadOnlyList<TraceImportChange> Changes { get; init; } = [];

    public int Added => Count(TraceImportChangeCode.Added);
    public int Changed => Count(TraceImportChangeCode.Changed);
    public int Missing => Count(TraceImportChangeCode.Missing);
    public int LinksAdded => Count(TraceImportChangeCode.LinkAdded);
    public int LinksRemoved => Count(TraceImportChangeCode.LinkRemoved);

    public bool IsEmpty => Changes.Count == 0;

    public static TraceImportDiff Empty { get; } = new();

    public string Summary => IsEmpty
        ? "no differences against the current graph"
        : $"{Added} new · {Changed} changed · {Missing} missing · " +
          $"{LinksAdded} links added · {LinksRemoved} links removed";

    private int Count(TraceImportChangeCode code) => Changes.Count(change => change.Code == code);
}

/// <summary>
/// Compares an import with the graph it would replace. Items and links outside the
/// imported kinds are ignored, so a file covering only SYS pages does not report
/// every SWE item as missing.
/// </summary>
public static class TraceImportDiffer
{
    public static TraceImportDiff Compare(TraceImportResult import, TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(import);
        ArgumentNullException.ThrowIfNull(graph);

        if (import.Items.Count == 0)
        {
            return TraceImportDiff.Empty;
        }

        var coveredKinds = import.Items.Select(item => item.Kind).ToHashSet();
        var linkKinds = import.Items
            .Where(item => item.Links.Count > 0)
            .Select(item => item.Kind)
            .ToHashSet();
        var importedKeys = import.Items
            .Select(item => TraceIdentity.CreateKey(item.Id))
            .ToHashSet(StringComparer.Ordinal);
        var graphLinks = graph.Relations
            .GroupBy(relation => TraceIdentity.CreateKey(relation.From), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        var changes = new List<TraceImportChange>();
        foreach (var item in import.Items)
        {
            var key = TraceIdentity.CreateKey(item.Id);
            if (!graph.TryGetNode(item.Id, out var node))
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Added,
                    item.Id,
                    item.Title.Length == 0 ? $"new {item.Kind}" : $"new {item.Kind}: {item.Title}"));
                continue;
            }

            if (node.Kind != item.Kind)
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Changed,
                    item.Id,
                    $"kind {node.Kind} → {item.Kind}"));
            }

            if (item.Title.Length > 0 && !string.Equals(node.Title, item.Title, StringComparison.Ordinal))
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Changed,
                    item.Id,
                    $"title '{node.DisplayTitle}' → '{item.Title}'"));
            }

            var owner = node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty;
            if (item.Owner.Length > 0 && !string.Equals(owner, item.Owner, StringComparison.Ordinal))
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Changed,
                    item.Id,
                    $"owner '{owner}' → '{item.Owner}'"));
            }

            var status = node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty;
            if (item.Status.Length > 0 && !string.Equals(status, item.Status, StringComparison.OrdinalIgnoreCase))
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Changed,
                    item.Id,
                    $"status '{status}' → '{item.Status}'"));
            }

            var verification = node.GetAttribute(TraceAttributeNames.Verification) ?? string.Empty;
            if (item.Verification.Length > 0 &&
                !string.Equals(verification, item.Verification, StringComparison.OrdinalIgnoreCase))
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Changed,
                    item.Id,
                    $"verification '{verification}' → '{item.Verification}'"));
            }

            var result = node.GetAttribute(TraceAttributeNames.Result) ?? string.Empty;
            if (item.Result.Length > 0 && !string.Equals(result, item.Result, StringComparison.OrdinalIgnoreCase))
            {
                changes.Add(new TraceImportChange(
                    TraceImportChangeCode.Changed,
                    item.Id,
                    $"result '{result}' → '{item.Result}'"));
            }

            if (!linkKinds.Contains(item.Kind))
            {
                continue;
            }

            var existing = graphLinks.TryGetValue(key, out var list) ? list : [];
            var existingKeys = existing
                .Select(relation => LinkKey(relation.Kind, relation.To))
                .ToHashSet(StringComparer.Ordinal);
            var importedKeysForItem = item.Links
                .Select(link => LinkKey(link.Kind, link.Target))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var link in item.Links)
            {
                if (!existingKeys.Contains(LinkKey(link.Kind, link.Target)))
                {
                    changes.Add(new TraceImportChange(
                        TraceImportChangeCode.LinkAdded,
                        item.Id,
                        $"{link.Kind.ToDeclarationName()} → {link.Target}"));
                }
            }

            foreach (var relation in existing)
            {
                if (!importedKeysForItem.Contains(LinkKey(relation.Kind, relation.To)))
                {
                    changes.Add(new TraceImportChange(
                        TraceImportChangeCode.LinkRemoved,
                        item.Id,
                        $"{relation.Kind.ToDeclarationName()} → {relation.To}"));
                }
            }
        }

        foreach (var node in graph.Nodes.OrderBy(node => node.Id, StringComparer.Ordinal))
        {
            if (!coveredKinds.Contains(node.Kind) ||
                importedKeys.Contains(TraceIdentity.CreateKey(node.Id)))
            {
                continue;
            }

            changes.Add(new TraceImportChange(
                TraceImportChangeCode.Missing,
                node.Id,
                $"in the graph but not in the file ({node.Kind}): {node.DisplayTitle}"));
        }

        return new TraceImportDiff { Changes = changes };
    }

    private static string LinkKey(TraceRelationKind kind, string target) =>
        $"{kind.ToDeclarationName()}|{TraceIdentity.CreateKey(target)}";
}
