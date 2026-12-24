using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceBaselineDiffTests
{
    private static readonly DateTimeOffset Earlier = new(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Identical_baselines_report_no_changes()
    {
        var nodes = new[]
        {
            Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-1"),
            Node("SWE-001", TraceNodeKind.SoftwareRequirement, "rev-1")
        };
        var relations = new[]
        {
            Relation("SYS-001", TraceRelationKind.AllocatedTo, "SWE-001")
        };
        var left = Build("BL-A", Earlier, nodes, relations);
        var right = Build("BL-B", Later, nodes, relations);

        var diff = TraceBaselineDiffBuilder.Between(left, right);

        Assert.False(diff.HasChanges);
        Assert.Equal(0, diff.AddedCount);
        Assert.Equal(0, diff.RemovedCount);
        Assert.Equal(0, diff.ChangedCount);
        Assert.Equal(0, diff.LinkAddedCount);
        Assert.Equal(0, diff.LinkRemovedCount);
        Assert.Empty(diff.ChangedNodes);
        Assert.All(diff.Nodes, node => Assert.Equal(TraceDiffState.Unchanged, node.State));
        Assert.Equal("BL-A", diff.LeftId);
        Assert.Equal("BL-B", diff.RightId);
        Assert.Equal(left.ContentHash, diff.LeftContentHash);
        Assert.Equal(right.ContentHash, diff.RightContentHash);
    }

    [Fact]
    public void Added_removed_and_changed_items_are_counted_and_sorted()
    {
        var left = Build("BL-A", Earlier,
            [
                Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-1"),
                Node("SYS-002", TraceNodeKind.SystemRequirement, "rev-1"),
                Node("OLD-001", TraceNodeKind.UnitTest, "rev-1")
            ],
            []);
        var right = Build("BL-B", Later,
            [
                Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-2", "Changed title"),
                Node("SYS-002", TraceNodeKind.SystemRequirement, "rev-1"),
                Node("NEW-001", TraceNodeKind.UnitTest, "rev-1")
            ],
            []);

        var diff = TraceBaselineDiffBuilder.Between(left, right);

        Assert.True(diff.HasChanges);
        Assert.Equal(1, diff.AddedCount);
        Assert.Equal(1, diff.RemovedCount);
        Assert.Equal(1, diff.ChangedCount);
        Assert.Equal(3, diff.ChangedNodes.Count);
        Assert.Equal(
            ["NEW-001", "OLD-001", "SYS-001"],
            diff.ChangedNodes.Select(node => node.Id));

        var changed = Assert.Single(diff.Nodes, node => node.Id == "SYS-001");
        Assert.Equal(TraceDiffState.Changed, changed.State);
        Assert.Equal("rev-1", changed.Left!.Revision);
        Assert.Equal("rev-2", changed.Right!.Revision);
        Assert.Equal("Changed title", changed.Right.Title);

        Assert.Equal(TraceDiffState.Removed, Assert.Single(diff.Nodes, node => node.Id == "OLD-001").State);
        Assert.Equal(TraceDiffState.Added, Assert.Single(diff.Nodes, node => node.Id == "NEW-001").State);
        Assert.Contains("1 added", diff.Summary, StringComparison.Ordinal);
        Assert.Contains("1 removed", diff.Summary, StringComparison.Ordinal);
        Assert.Contains("1 changed", diff.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Relation_additions_and_removals_are_reported()
    {
        var nodes = new[]
        {
            Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-1"),
            Node("SWE-001", TraceNodeKind.SoftwareRequirement, "rev-1"),
            Node("SWE-002", TraceNodeKind.SoftwareRequirement, "rev-1")
        };
        var left = Build("BL-A", Earlier, nodes,
            [
                Relation("SYS-001", TraceRelationKind.AllocatedTo, "SWE-001"),
                Relation("SYS-001", TraceRelationKind.AllocatedTo, "SWE-002")
            ]);
        var right = Build("BL-B", Later, nodes,
            [
                Relation("SYS-001", TraceRelationKind.AllocatedTo, "SWE-001"),
                Relation("SWE-002", TraceRelationKind.Implements, "SWE-001")
            ]);

        var diff = TraceBaselineDiffBuilder.Between(left, right);

        Assert.Equal(1, diff.LinkAddedCount);
        Assert.Equal(1, diff.LinkRemovedCount);
        Assert.Equal(2, diff.ChangedRelations.Count);
        Assert.Contains(diff.ChangedRelations, relation => relation.State == TraceDiffState.Added);
        Assert.Contains(diff.ChangedRelations, relation => relation.State == TraceDiffState.Removed);
        Assert.Contains(
            diff.Relations,
            relation => relation.State == TraceDiffState.Unchanged &&
                        relation.Relation.To == "SWE-001");
    }

    [Fact]
    public void Source_document_hash_changes_are_reported()
    {
        var nodes = new[] { Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-1") };
        var left = Build("BL-A", Earlier, nodes, [],
            [Document("sys.md", "System", "# System v1"), Document("old.md", "Old", "# Old")]);
        var right = Build("BL-B", Later, nodes, [],
            [Document("sys.md", "System", "# System v2"), Document("new.md", "New", "# New")]);

        var diff = TraceBaselineDiffBuilder.Between(left, right);

        Assert.Equal(3, diff.DocumentChangedCount);
        Assert.Equal(TraceDiffState.Changed, Assert.Single(diff.Documents, document => document.RelativePath == "sys.md").State);
        Assert.Equal(TraceDiffState.Removed, Assert.Single(diff.Documents, document => document.RelativePath == "old.md").State);
        Assert.Equal(TraceDiffState.Added, Assert.Single(diff.Documents, document => document.RelativePath == "new.md").State);
    }

    [Fact]
    public void Baselines_without_source_documents_report_no_document_rows()
    {
        var nodes = new[] { Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-1") };
        var diff = TraceBaselineDiffBuilder.Between(
            Build("BL-A", Earlier, nodes, []),
            Build("BL-B", Later, nodes, []));

        Assert.Empty(diff.Documents);
        Assert.Equal(0, diff.DocumentChangedCount);
    }

    [Fact]
    public void Tampered_baselines_are_rejected()
    {
        var nodes = new[] { Node("SYS-001", TraceNodeKind.SystemRequirement, "rev-1") };
        var left = Build("BL-A", Earlier, nodes, []);
        var right = Build("BL-B", Later, nodes, []);

        Assert.Throws<InvalidDataException>(() =>
            TraceBaselineDiffBuilder.Between(left, right with { GraphDigest = new string('0', 64) }));
        Assert.Throws<InvalidDataException>(() =>
            TraceBaselineDiffBuilder.Between(left with { ContentHash = new string('0', 64) }, right));
    }

    private static TraceBaseline Build(
        string id,
        DateTimeOffset at,
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyList<TraceRelation> relations,
        IReadOnlyList<TraceBaselineSourceDocument>? documents = null)
    {
        var sourceDocuments = documents ?? [];
        var revision = $"rev-{id}";
        var baseline = new TraceBaseline
        {
            BaselineId = id,
            FrozenAt = at,
            SourceRevision = revision,
            PreviousBaselineId = string.Empty,
            PreviousHash = string.Empty,
            GraphDigest = TraceBaselineHasher.ComputeGraphDigest(nodes, relations, [], revision),
            ContentHash = string.Empty,
            Nodes = nodes,
            Relations = relations,
            Processes = [],
            SourceDocuments = sourceDocuments,
            SourceContentHash = sourceDocuments.Count == 0
                ? string.Empty
                : TraceBaselineHasher.ComputeSourceDocumentsHash(sourceDocuments)
        };
        return baseline with { ContentHash = TraceBaselineHasher.ComputeContentHash(baseline) };
    }

    private static TraceNode Node(string id, TraceNodeKind kind, string revision, string? title = null) => new()
    {
        Id = id,
        Kind = kind,
        Title = title ?? id,
        Source = new TraceSourceLocation($"{id.ToLowerInvariant()}.md", 1),
        Revision = revision
    };

    private static TraceRelation Relation(string from, TraceRelationKind kind, string to) => new()
    {
        From = from,
        To = to,
        Kind = kind
    };

    private static TraceBaselineSourceDocument Document(string path, string title, string markdown) => new()
    {
        RelativePath = path,
        Title = title,
        Markdown = markdown,
        Sha256 = TraceBaselineHasher.ComputeSha256(System.Text.Encoding.UTF8.GetBytes(markdown))
    };
}
