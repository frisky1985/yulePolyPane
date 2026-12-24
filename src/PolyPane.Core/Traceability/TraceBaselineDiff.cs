namespace PolyPane.Core.Traceability;

/// <summary>
/// Direction of a difference between two frozen baselines. Unchanged keeps the
/// matched entry so callers can prove that an item was inspected, not skipped.
/// </summary>
public enum TraceDiffState
{
    Unchanged,
    Added,
    Removed,
    Changed
}

public sealed record TraceDiffNode
{
    public required string Id { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public required TraceDiffState State { get; init; }
    public TraceNode? Left { get; init; }
    public TraceNode? Right { get; init; }
}

public sealed record TraceDiffRelation
{
    public required TraceRelation Relation { get; init; }
    public required TraceDiffState State { get; init; }
}

public sealed record TraceDiffDocument
{
    public required string RelativePath { get; init; }
    public required string Title { get; init; }
    public required TraceDiffState State { get; init; }
    public string LeftSha256 { get; init; } = string.Empty;
    public string RightSha256 { get; init; } = string.Empty;
}

/// <summary>
/// A comparison of two frozen baselines. Left is the earlier reference, right is
/// the later one; the workspace is never read. The diff records state only.
/// </summary>
public sealed record TraceBaselineDiff
{
    public required string LeftId { get; init; }
    public required string LeftContentHash { get; init; }
    public required string LeftGraphDigest { get; init; }
    public required DateTimeOffset LeftFrozenAt { get; init; }
    public required string LeftRevision { get; init; }
    public required string RightId { get; init; }
    public required string RightContentHash { get; init; }
    public required string RightGraphDigest { get; init; }
    public required DateTimeOffset RightFrozenAt { get; init; }
    public required string RightRevision { get; init; }
    public required IReadOnlyList<TraceDiffNode> Nodes { get; init; }
    public required IReadOnlyList<TraceDiffRelation> Relations { get; init; }
    public required IReadOnlyList<TraceDiffDocument> Documents { get; init; }

    public int AddedCount => Nodes.Count(node => node.State == TraceDiffState.Added);

    public int RemovedCount => Nodes.Count(node => node.State == TraceDiffState.Removed);

    public int ChangedCount => Nodes.Count(node => node.State == TraceDiffState.Changed);

    public int LinkAddedCount => Relations.Count(relation => relation.State == TraceDiffState.Added);

    public int LinkRemovedCount => Relations.Count(relation => relation.State == TraceDiffState.Removed);

    public int DocumentChangedCount => Documents.Count(document => document.State != TraceDiffState.Unchanged);

    public IReadOnlyList<TraceDiffNode> ChangedNodes =>
        [.. Nodes.Where(node => node.State != TraceDiffState.Unchanged)];

    public IReadOnlyList<TraceDiffRelation> ChangedRelations =>
        [.. Relations.Where(relation => relation.State != TraceDiffState.Unchanged)];

    public bool HasChanges =>
        AddedCount > 0 || RemovedCount > 0 || ChangedCount > 0 ||
        LinkAddedCount > 0 || LinkRemovedCount > 0 || DocumentChangedCount > 0;

    public string Summary =>
        $"{AddedCount} added · {RemovedCount} removed · {ChangedCount} changed · " +
        $"{LinkAddedCount} link(s) added · {LinkRemovedCount} link(s) removed · " +
        $"{DocumentChangedCount} document(s) changed";
}

/// <summary>
/// Compares two verified baselines by stable identity. Revisions decide changed
/// items; relations are matched by from/to/kind, documents by relative path.
/// </summary>
public static class TraceBaselineDiffBuilder
{
    public static TraceBaselineDiff Between(TraceBaseline left, TraceBaseline right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (!TraceBaselineHasher.Verify(left))
        {
            throw new InvalidDataException(
                $"Baseline '{left.BaselineId}' failed its integrity check and cannot be compared.");
        }

        if (!TraceBaselineHasher.Verify(right))
        {
            throw new InvalidDataException(
                $"Baseline '{right.BaselineId}' failed its integrity check and cannot be compared.");
        }

        var leftById = IndexNodes(left.Nodes);
        var rightById = IndexNodes(right.Nodes);
        var nodes = new List<TraceDiffNode>(leftById.Count + rightById.Count);
        foreach (var (key, before) in leftById)
        {
            if (rightById.TryGetValue(key, out var after))
            {
                nodes.Add(new TraceDiffNode
                {
                    Id = after.Id,
                    Kind = after.Kind,
                    State = string.Equals(before.Revision, after.Revision, StringComparison.Ordinal)
                        ? TraceDiffState.Unchanged
                        : TraceDiffState.Changed,
                    Left = before,
                    Right = after
                });
            }
            else
            {
                nodes.Add(new TraceDiffNode
                {
                    Id = before.Id,
                    Kind = before.Kind,
                    State = TraceDiffState.Removed,
                    Left = before
                });
            }
        }

        foreach (var (key, after) in rightById)
        {
            if (leftById.ContainsKey(key))
            {
                continue;
            }

            nodes.Add(new TraceDiffNode
            {
                Id = after.Id,
                Kind = after.Kind,
                State = TraceDiffState.Added,
                Right = after
            });
        }

        nodes.Sort((first, second) =>
        {
            var byId = string.Compare(first.Id, second.Id, StringComparison.OrdinalIgnoreCase);
            return byId != 0 ? byId : first.State.CompareTo(second.State);
        });

        var leftRelations = IndexRelations(left.Relations);
        var rightRelations = IndexRelations(right.Relations);
        var relations = new List<TraceDiffRelation>(leftRelations.Count + rightRelations.Count);
        foreach (var (key, relation) in leftRelations)
        {
            relations.Add(new TraceDiffRelation
            {
                Relation = relation,
                State = rightRelations.ContainsKey(key) ? TraceDiffState.Unchanged : TraceDiffState.Removed
            });
        }

        foreach (var (key, relation) in rightRelations)
        {
            if (leftRelations.ContainsKey(key))
            {
                continue;
            }

            relations.Add(new TraceDiffRelation
            {
                Relation = relation,
                State = TraceDiffState.Added
            });
        }

        relations.Sort((first, second) =>
        {
            var byRelation = string.Compare(first.Relation.Describe(), second.Relation.Describe(), StringComparison.Ordinal);
            return byRelation != 0 ? byRelation : first.State.CompareTo(second.State);
        });

        var documents = BuildDocuments(left.SourceDocuments, right.SourceDocuments);

        return new TraceBaselineDiff
        {
            LeftId = left.BaselineId,
            LeftContentHash = left.ContentHash,
            LeftGraphDigest = left.GraphDigest,
            LeftFrozenAt = left.FrozenAt,
            LeftRevision = left.SourceRevision,
            RightId = right.BaselineId,
            RightContentHash = right.ContentHash,
            RightGraphDigest = right.GraphDigest,
            RightFrozenAt = right.FrozenAt,
            RightRevision = right.SourceRevision,
            Nodes = nodes,
            Relations = relations,
            Documents = documents
        };
    }

    private static Dictionary<string, TraceNode> IndexNodes(IReadOnlyList<TraceNode> nodes)
    {
        var result = new Dictionary<string, TraceNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            result.TryAdd(TraceIdentity.CreateKey(node.Id), node);
        }

        return result;
    }

    private static Dictionary<string, TraceRelation> IndexRelations(IReadOnlyList<TraceRelation> relations)
    {
        var result = new Dictionary<string, TraceRelation>(StringComparer.Ordinal);
        foreach (var relation in relations)
        {
            var key = RelationKey(relation);
            result.TryAdd(key, relation);
        }

        return result;
    }

    private static string RelationKey(TraceRelation relation) =>
        string.Join('\u001f', TraceIdentity.CreateKey(relation.From), relation.Kind.ToString(), TraceIdentity.CreateKey(relation.To));

    private static IReadOnlyList<TraceDiffDocument> BuildDocuments(
        IReadOnlyList<TraceBaselineSourceDocument> left,
        IReadOnlyList<TraceBaselineSourceDocument> right)
    {
        if (left.Count == 0 && right.Count == 0)
        {
            return [];
        }

        var leftByPath = left.ToDictionary(document => document.RelativePath, StringComparer.Ordinal);
        var rightByPath = right.ToDictionary(document => document.RelativePath, StringComparer.Ordinal);
        var paths = leftByPath.Keys.Concat(rightByPath.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal);
        var documents = new List<TraceDiffDocument>();
        foreach (var path in paths)
        {
            leftByPath.TryGetValue(path, out var before);
            rightByPath.TryGetValue(path, out var after);
            var state = before is null
                ? TraceDiffState.Added
                : after is null
                    ? TraceDiffState.Removed
                    : string.Equals(before.Sha256, after.Sha256, StringComparison.Ordinal)
                        ? TraceDiffState.Unchanged
                        : TraceDiffState.Changed;
            documents.Add(new TraceDiffDocument
            {
                RelativePath = path,
                Title = after?.Title ?? before?.Title ?? Path.GetFileName(path),
                State = state,
                LeftSha256 = before?.Sha256 ?? string.Empty,
                RightSha256 = after?.Sha256 ?? string.Empty
            });
        }

        return documents;
    }
}
