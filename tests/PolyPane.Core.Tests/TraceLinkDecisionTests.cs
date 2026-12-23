using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceLinkDecisionTests
{
    [Fact]
    public async Task Accepted_decision_clears_a_suspect_relation_at_the_confirmed_revision()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md", SuspectableDocument("System requirement"));
        var previous = await ScanAsync(temp);
        temp.WriteFile("sys.md", SuspectableDocument("System requirement, braking"));
        var current = TraceReconciler.Reconcile(previous, await ScanAsync(temp));

        var relation = Assert.Single(current.Relations);
        Assert.Equal(TraceLinkStatus.Suspect, relation.Status);
        Assert.True(current.TryGetNode("SYS-001", out var upstream));

        var decision = new TraceLinkDecision
        {
            From = relation.From,
            To = relation.To,
            Kind = relation.Kind,
            Decision = TraceLinkDecisionKind.Accepted,
            ConfirmedRevision = upstream.Revision,
            DecidedAt = DateTimeOffset.UnixEpoch
        };

        var accepted = TraceLinkDecisions.Apply(current, [decision]);

        Assert.Equal(TraceLinkStatus.Active, Assert.Single(accepted.Relations).Status);
        Assert.Equal(TraceLinkStatus.Suspect, Assert.Single(current.Relations).Status);
    }

    [Fact]
    public async Task Accepted_decision_expires_when_the_upstream_changes_again()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md", SuspectableDocument("System requirement"));
        var previous = await ScanAsync(temp);
        temp.WriteFile("sys.md", SuspectableDocument("System requirement, braking"));
        var current = TraceReconciler.Reconcile(previous, await ScanAsync(temp));
        var relation = Assert.Single(current.Relations);

        var decision = new TraceLinkDecision
        {
            From = relation.From,
            To = relation.To,
            Kind = relation.Kind,
            Decision = TraceLinkDecisionKind.Accepted,
            ConfirmedRevision = "an older revision",
            DecidedAt = DateTimeOffset.UnixEpoch
        };

        var applied = TraceLinkDecisions.Apply(current, [decision]);

        Assert.Equal(TraceLinkStatus.Suspect, Assert.Single(applied.Relations).Status);
    }

    [Fact]
    public async Task Retracted_decision_marks_the_relation_retracted()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md", SuspectableDocument("System requirement"));
        var graph = await ScanAsync(temp);
        var relation = Assert.Single(graph.Relations);

        var decision = new TraceLinkDecision
        {
            From = relation.From,
            To = relation.To,
            Kind = relation.Kind,
            Decision = TraceLinkDecisionKind.Retracted,
            ConfirmedRevision = string.Empty,
            DecidedAt = DateTimeOffset.UnixEpoch
        };

        var applied = TraceLinkDecisions.Apply(graph, [decision]);

        Assert.Equal(TraceLinkStatus.Retracted, Assert.Single(applied.Relations).Status);
    }

    [Fact]
    public async Task The_last_decision_for_a_relation_wins()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("sys.md", SuspectableDocument("System requirement"));
        var graph = await ScanAsync(temp);
        var relation = Assert.Single(graph.Relations);

        var accepted = new TraceLinkDecision
        {
            From = relation.From,
            To = relation.To,
            Kind = relation.Kind,
            Decision = TraceLinkDecisionKind.Accepted,
            ConfirmedRevision = string.Empty,
            DecidedAt = DateTimeOffset.UnixEpoch
        };
        var retracted = accepted with { Decision = TraceLinkDecisionKind.Retracted };

        var applied = TraceLinkDecisions.Apply(graph, [accepted, retracted]);

        Assert.Equal(TraceLinkStatus.Retracted, Assert.Single(applied.Relations).Status);
    }

    [Fact]
    public async Task Decisions_round_trip_through_the_project_store()
    {
        using var temp = new TempDirectory();
        var store = new TraceLinkDecisionStore(temp.Root);
        Assert.EndsWith(Path.Combine(".polypane", "trace", "links.json"), store.FilePath);

        var decision = new TraceLinkDecision
        {
            From = "SYS-001",
            To = "SYS-002",
            Kind = TraceRelationKind.Refines,
            Decision = TraceLinkDecisionKind.Accepted,
            ConfirmedRevision = "sha256:abc",
            DecidedAt = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero)
        };

        await store.SaveAsync([decision]);
        var loaded = await store.LoadAsync();

        var restored = Assert.Single(loaded);
        Assert.Equal(decision.From, restored.From);
        Assert.Equal(decision.To, restored.To);
        Assert.Equal(decision.Kind, restored.Kind);
        Assert.Equal(decision.Decision, restored.Decision);
        Assert.Equal(decision.ConfirmedRevision, restored.ConfirmedRevision);
        Assert.Equal(decision.DecidedAt, restored.DecidedAt);
        Assert.True(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task Missing_store_file_loads_as_no_decisions()
    {
        using var temp = new TempDirectory();
        var store = new TraceLinkDecisionStore(temp.Root);

        Assert.Empty(await store.LoadAsync());
    }

    [Fact]
    public async Task Corrupt_store_file_loads_as_no_decisions()
    {
        using var temp = new TempDirectory();
        var store = new TraceLinkDecisionStore(temp.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        await File.WriteAllTextAsync(store.FilePath, "{ not json");

        Assert.Empty(await store.LoadAsync());
    }

    [Fact]
    public void Acceptance_survives_a_commit_that_leaves_the_block_untouched()
    {
        Assert.True(TraceLinkDecisions.IsConfirmedAt("sha256:abc", "1111:sha256:abc"));
        Assert.True(TraceLinkDecisions.IsConfirmedAt("1111:sha256:abc", "2222:sha256:abc"));
    }

    [Fact]
    public void Acceptance_expires_when_the_block_content_changes()
    {
        Assert.False(TraceLinkDecisions.IsConfirmedAt("sha256:abc", "1111:sha256:def"));
        Assert.False(TraceLinkDecisions.IsConfirmedAt("1111:sha256:abc", "2222:sha256:def"));
    }

    [Fact]
    public void An_empty_confirmation_matches_any_revision()
    {
        Assert.True(TraceLinkDecisions.IsConfirmedAt(string.Empty, "1111:sha256:abc"));
    }

    private static string SuspectableDocument(string title) =>
        Block(Node("SYS-001", "SystemRequirement", "{\"type\":\"refines\",\"target\":\"SYS-002\"}", title)) +
        Block(Node("SYS-002", "SystemRequirement", null, "downstream"));

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static string Node(string id, string kind, string? link, string title)
    {
        var builder = new StringBuilder();
        builder.Append("{\"id\":\"").Append(id).Append("\",\"kind\":\"").Append(kind).Append('"');
        builder.Append(",\"title\":\"").Append(title).Append('"');
        if (link is not null)
        {
            builder.Append(",\"links\":[").Append(link).Append(']');
        }

        return builder.Append('}').ToString();
    }

    private static string Block(string node) => "```polypane\n" + node + "\n```\n\n";
}
