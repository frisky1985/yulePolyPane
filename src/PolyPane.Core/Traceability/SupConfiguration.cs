namespace PolyPane.Core.Traceability;

public enum SupConfigurationItemKind
{
    WorkProduct,
    Document
}

/// <summary>
/// A configuration item is any controlled work product: a trace node or a managed
/// document. The key is stable across scans so changes can be detected by identity.
/// </summary>
public sealed record SupConfigurationItem
{
    public required string Key { get; init; }
    public required SupConfigurationItemKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Revision { get; init; }
    public required string State { get; init; }
    public string Version { get; init; } = string.Empty;
}

public enum SupConfigurationChangeKind
{
    Added,
    Modified,
    Removed
}

public sealed record SupConfigurationChange(
    SupConfigurationChangeKind Kind,
    SupConfigurationItemKind ItemKind,
    string Id,
    string Detail,
    bool Uncontrolled)
{
    public string Key => SupConfiguration.CreateKey(ItemKind, Id);

    public string Label => $"{Id} · {Kind}";
}

public sealed record SupConfigurationChangeReport(
    string? BaselineId,
    IReadOnlyList<SupConfigurationChange> Changes,
    int UncontrolledCount,
    string Summary)
{
    public bool HasChanges => Changes.Count > 0;
}

public sealed record SupConfigurationStatus
{
    public required int WorkProductCount { get; init; }
    public required int DocumentCount { get; init; }
    public required int BaselineCount { get; init; }
    public required int EvidenceCount { get; init; }
    public required IReadOnlyDictionary<SupDocumentStatus, int> DocumentsByStatus { get; init; }

    public int ApprovedDocumentCount =>
        DocumentsByStatus.TryGetValue(SupDocumentStatus.Approved, out var approved)
            ? approved + (DocumentsByStatus.TryGetValue(SupDocumentStatus.Released, out var released) ? released : 0)
            : DocumentsByStatus.TryGetValue(SupDocumentStatus.Released, out var onlyReleased) ? onlyReleased : 0;

    public int UnapprovedDocumentCount => DocumentCount - ApprovedDocumentCount;

    public string Summary
    {
        get
        {
            var parts = new List<string>
            {
                $"{WorkProductCount} work product(s)",
                $"{DocumentCount} document(s)"
            };
            if (UnapprovedDocumentCount > 0)
            {
                parts.Add($"{UnapprovedDocumentCount} unapproved");
            }

            parts.Add($"{BaselineCount} baseline(s)");
            parts.Add($"{EvidenceCount} evidence package(s)");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// SUP.8 configuration management over work products and documents. It never scores
/// compliance; it lists configuration state, status counts and changes per baseline.
/// </summary>
public static class SupConfiguration
{
    public static IReadOnlyList<SupConfigurationItem> Collect(
        TraceGraph graph,
        IEnumerable<SupDocument>? documents = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var items = new List<SupConfigurationItem>();
        foreach (var node in graph.Nodes
                     .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal))
        {
            items.Add(new SupConfigurationItem
            {
                Key = CreateKey(SupConfigurationItemKind.WorkProduct, node.Id),
                Kind = SupConfigurationItemKind.WorkProduct,
                Id = node.Id,
                Title = node.DisplayTitle,
                Revision = node.Revision,
                State = node.Kind.ToString()
            });
        }

        if (documents is not null)
        {
            foreach (var document in documents
                         .OrderBy(document => TraceIdentity.CreateKey(document.Id), StringComparer.Ordinal))
            {
                items.Add(new SupConfigurationItem
                {
                    Key = CreateKey(SupConfigurationItemKind.Document, document.Id),
                    Kind = SupConfigurationItemKind.Document,
                    Id = document.Id,
                    Title = document.DisplayTitle,
                    Revision = document.Revision,
                    State = document.Status.ToString(),
                    Version = document.Version
                });
            }
        }

        return items;
    }

    public static string CreateKey(SupConfigurationItemKind kind, string id) => kind switch
    {
        SupConfigurationItemKind.Document => $"DOC:{TraceIdentity.CreateKey(id)}",
        _ => $"NODE:{TraceIdentity.CreateKey(id)}"
    };

    public static IReadOnlyList<SupConfigurationItem> FromBaseline(TraceBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var items = new List<SupConfigurationItem>();
        foreach (var node in baseline.Nodes
                     .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal))
        {
            items.Add(new SupConfigurationItem
            {
                Key = CreateKey(SupConfigurationItemKind.WorkProduct, node.Id),
                Kind = SupConfigurationItemKind.WorkProduct,
                Id = node.Id,
                Title = node.DisplayTitle,
                Revision = node.Revision,
                State = node.Kind.ToString()
            });
        }

        foreach (var document in baseline.Documents
                     .OrderBy(document => TraceIdentity.CreateKey(document.Id), StringComparer.Ordinal))
        {
            items.Add(new SupConfigurationItem
            {
                Key = CreateKey(SupConfigurationItemKind.Document, document.Id),
                Kind = SupConfigurationItemKind.Document,
                Id = document.Id,
                Title = document.DisplayTitle,
                Revision = document.Revision,
                State = document.Status.ToString(),
                Version = document.Version
            });
        }

        return items;
    }

    public static SupConfigurationChangeReport CompareToBaseline(
        TraceBaseline? baseline,
        TraceGraph graph,
        IEnumerable<SupDocument>? documents = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (baseline is null)
        {
            return new SupConfigurationChangeReport(
                null,
                [],
                0,
                "No frozen baseline to compare against.");
        }

        var before = FromBaseline(baseline)
            .ToDictionary(item => item.Key, StringComparer.Ordinal);
        var after = Collect(graph, documents)
            .ToDictionary(item => item.Key, StringComparer.Ordinal);
        var changes = new List<SupConfigurationChange>();
        var uncontrolled = 0;

        foreach (var item in after.Values.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (!before.TryGetValue(item.Key, out var previous))
            {
                changes.Add(CreateChange(
                    SupConfigurationChangeKind.Added,
                    item,
                    $"{item.State}{DescribeVersion(item)} · new since the baseline",
                    IsUncontrolled(item)));
            }
            else if (!string.Equals(previous.Revision, item.Revision, StringComparison.Ordinal))
            {
                changes.Add(CreateChange(
                    SupConfigurationChangeKind.Modified,
                    item,
                    $"{item.State}{DescribeVersion(item)} · revision {ShortRevision(previous.Revision)} → {ShortRevision(item.Revision)}",
                    IsUncontrolled(item)));
            }
        }

        foreach (var item in before.Values
                     .Where(item => !after.ContainsKey(item.Key))
                     .OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            changes.Add(CreateChange(
                SupConfigurationChangeKind.Removed,
                item,
                $"{item.State}{DescribeVersion(item)} · no longer present",
                IsUncontrolled(item)));
        }

        uncontrolled = changes.Count(change => change.Uncontrolled);
        return new SupConfigurationChangeReport(
            baseline.BaselineId,
            changes,
            uncontrolled,
            Describe(changes, uncontrolled));
    }

    public static SupConfigurationStatus Summarize(
        TraceGraph graph,
        IEnumerable<SupDocument>? documents,
        int baselineCount,
        int evidenceCount)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var documentList = documents?.ToList() ?? [];
        var byStatus = SupDocumentStatuses.All.ToDictionary(status => status, _ => 0);
        foreach (var document in documentList)
        {
            byStatus[document.Status]++;
        }

        return new SupConfigurationStatus
        {
            WorkProductCount = graph.Nodes.Count,
            DocumentCount = documentList.Count,
            BaselineCount = baselineCount,
            EvidenceCount = evidenceCount,
            DocumentsByStatus = byStatus
        };
    }

    private static SupConfigurationChange CreateChange(
        SupConfigurationChangeKind kind,
        SupConfigurationItem item,
        string detail,
        bool uncontrolled) => new(kind, item.Kind, item.Id, detail, uncontrolled);

    private static bool IsUncontrolled(SupConfigurationItem item)
    {
        if (item.Kind != SupConfigurationItemKind.Document)
        {
            return false;
        }

        // For removals the caller passes the baseline item, whose state is the last
        // known lifecycle value.
        return !SupDocumentStatuses.TryParse(item.State, out var status) ||
               !SupDocumentStatuses.IsApproved(status);
    }

    private static string DescribeVersion(SupConfigurationItem item) =>
        item.Kind == SupConfigurationItemKind.Document
            ? string.IsNullOrWhiteSpace(item.Version) ? " · unversioned" : $" · v{item.Version}"
            : string.Empty;

    private static string Describe(IReadOnlyList<SupConfigurationChange> changes, int uncontrolled)
    {
        if (changes.Count == 0)
        {
            return "No configuration changes since the baseline.";
        }

        var added = changes.Count(change => change.Kind == SupConfigurationChangeKind.Added);
        var modified = changes.Count(change => change.Kind == SupConfigurationChangeKind.Modified);
        var removed = changes.Count(change => change.Kind == SupConfigurationChangeKind.Removed);
        var parts = new List<string>
        {
            $"{changes.Count} configuration change(s)",
            $"{added} added",
            $"{modified} modified",
            $"{removed} removed"
        };
        if (uncontrolled > 0)
        {
            parts.Add($"{uncontrolled} uncontrolled");
        }

        return string.Join(" · ", parts);
    }

    private static string ShortRevision(string revision) =>
        revision.Length > 10 ? revision[..10] : revision;
}
