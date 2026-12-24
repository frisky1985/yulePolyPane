using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceReviewTests
{
    private static readonly DateTimeOffset FrozenAt = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_rejects_a_tampered_baseline()
    {
        var baseline = Baseline();
        var tampered = baseline with { ContentHash = "sha256:tampered" };

        Assert.Throws<InvalidDataException>(() => TraceReview.Create(
            "Review", tampered, null, "alice", Now));
    }

    [Fact]
    public void Create_rejects_items_outside_the_baseline()
    {
        var exception = Assert.Throws<ArgumentException>(() => TraceReview.Create(
            "Review", Baseline(), ["SYS-001", "NOPE-001"], "alice", Now));

        Assert.Contains("NOPE-001", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_normalizes_scope_and_defaults_to_whole_baseline()
    {
        var scoped = TraceReview.Create(
            "Scoped", Baseline(), ["SYS-001", "SYS-001", " SWE-001 "], "alice", Now);
        Assert.Equal(["SYS-001", "SWE-001"], scoped.ItemIds);
        Assert.False(scoped.CoversWholeBaseline);
        Assert.True(scoped.IsOpen);

        var whole = TraceReview.Create("Whole", Baseline(), null, "alice", Now);
        Assert.True(whole.CoversWholeBaseline);
        Assert.Empty(whole.ItemIds);
        Assert.Equal(Baseline().ContentHash, whole.BaselineContentHash);
    }

    [Fact]
    public void Comments_validate_text_and_scope()
    {
        var baseline = Baseline();
        var review = TraceReview.Create("Review", baseline, ["SYS-001"], "alice", Now);

        Assert.Throws<ArgumentException>(() => TraceReview.AddComment(
            review, baseline, "SYS-001", TraceReviewCommentKind.Comment, "  ", "bob", Now));
        Assert.Throws<ArgumentException>(() => TraceReview.AddComment(
            review, baseline, "SWE-001", TraceReviewCommentKind.Comment, "ok", "bob", Now));

        var commented = TraceReview.AddComment(
            review, baseline, "SYS-001", TraceReviewCommentKind.Concern, "Missing owner.", "bob", Now);
        var general = TraceReview.AddComment(
            commented, baseline, null, TraceReviewCommentKind.Comment, "General remark.", "bob", Now);

        Assert.Equal(2, general.Comments.Count);
        Assert.Equal("SYS-001", general.Comments[0].ItemId);
        Assert.Equal(TraceReviewCommentKind.Concern, general.Comments[0].Kind);
        Assert.Equal(string.Empty, general.Comments[1].ItemId);
    }

    [Fact]
    public void Whole_baseline_scope_accepts_any_baseline_item()
    {
        var baseline = Baseline();
        var review = TraceReview.Create("Review", baseline, null, "alice", Now);

        var commented = TraceReview.AddComment(
            review, baseline, "SQT-001", TraceReviewCommentKind.Decision, "Verified.", "bob", Now);

        Assert.Single(commented.Comments);
        Assert.Equal("SQT-001", commented.Comments[0].ItemId);
    }

    [Fact]
    public void Close_stamps_conclusion_and_blocks_further_edits()
    {
        var baseline = Baseline();
        var review = TraceReview.Create("Review", baseline, null, "alice", Now);
        var closed = TraceReview.Close(review, TraceReviewOutcome.AcceptedWithFollowUp, "Two actions.", "bob", Now);

        Assert.False(closed.IsOpen);
        Assert.Equal(Now, closed.ClosedAt);
        Assert.Equal("bob", closed.ClosedBy);
        Assert.Equal(TraceReviewOutcome.AcceptedWithFollowUp, closed.Conclusion!.Outcome);
        Assert.NotEmpty(closed.ClosedContentHash);
        Assert.Equal(TraceReview.ComputeClosedHash(closed), closed.ClosedContentHash);
        TraceReview.Validate(closed);

        Assert.Throws<InvalidOperationException>(() => TraceReview.AddComment(
            closed, baseline, null, TraceReviewCommentKind.Comment, "late", "bob", Now));
        Assert.Throws<InvalidOperationException>(() => TraceReview.Close(
            closed, TraceReviewOutcome.Accepted, null, "bob", Now));
    }

    [Fact]
    public async Task Store_round_trips_open_and_closed_sessions()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var baseline = Baseline();
        var review = TraceReview.Create("Review A", baseline, ["SYS-001"], "alice", Now);
        review = TraceReview.AddComment(
            review, baseline, "SYS-001", TraceReviewCommentKind.Concern, "Missing owner.", "bob", Now);
        await store.SaveAsync(review);

        var closed = TraceReview.Close(
            TraceReview.Create("Review B", baseline, null, "alice", Now.AddMinutes(5)),
            TraceReviewOutcome.Accepted, null, "bob", Now.AddMinutes(6));
        await store.SaveAsync(closed);

        var catalog = await store.ListAsync();
        Assert.Empty(catalog.Problems);
        Assert.Equal(2, catalog.Sessions.Count);
        Assert.Equal(closed.Id, catalog.Sessions[0].Id);

        var loadedOpen = await store.LoadAsync(review.Id);
        Assert.Equal(review.Title, loadedOpen.Title);
        Assert.Single(loadedOpen.Comments);
        Assert.Equal(["SYS-001"], loadedOpen.ItemIds);

        var loadedClosed = await store.LoadAsync(closed.Id);
        Assert.Equal(closed.ClosedContentHash, loadedClosed.ClosedContentHash);
        Assert.Equal(TraceReviewOutcome.Accepted, loadedClosed.Conclusion!.Outcome);
    }

    [Fact]
    public async Task Load_rejects_a_closed_review_edited_after_the_fact()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var closed = TraceReview.Close(
            TraceReview.Create("Review", Baseline(), null, "alice", Now),
            TraceReviewOutcome.Accepted, "original", "bob", Now);
        await store.SaveAsync(closed);

        var path = store.GetPath(closed.Id);
        var json = await File.ReadAllTextAsync(path);
        await File.WriteAllTextAsync(path, json.Replace("original", "edited", StringComparison.Ordinal));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(closed.Id));
    }

    [Fact]
    public async Task List_reports_broken_files_but_keeps_valid_sessions()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        await store.SaveAsync(TraceReview.Create("Review", Baseline(), null, "alice", Now));
        temp.WriteFile(".polypane/trace/reviews/broken.json", "{ not json");

        var catalog = await store.ListAsync();

        Assert.Single(catalog.Sessions);
        var problem = Assert.Single(catalog.Problems);
        Assert.Contains("broken.json", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_is_allowed_for_open_reviews_only()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var open = TraceReview.Create("Open", Baseline(), null, "alice", Now);
        await store.SaveAsync(open);
        await store.DeleteAsync(open.Id);
        Assert.False(File.Exists(store.GetPath(open.Id)));

        var closed = TraceReview.Close(
            TraceReview.Create("Closed", Baseline(), null, "alice", Now),
            TraceReviewOutcome.Accepted, null, "bob", Now);
        await store.SaveAsync(closed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(closed.Id));
        Assert.True(File.Exists(store.GetPath(closed.Id)));
    }

    [Fact]
    public void Validate_rejects_an_open_session_with_closing_data()
    {
        var review = TraceReview.Create("Review", Baseline(), null, "alice", Now) with
        {
            ClosedAt = Now
        };

        Assert.Throws<InvalidDataException>(() => TraceReview.Validate(review));
    }

    private static TraceBaseline Baseline()
    {
        IReadOnlyList<TraceNode> nodes =
        [
            Node("SYS-001", TraceNodeKind.SystemRequirement),
            Node("SWE-001", TraceNodeKind.SoftwareRequirement),
            Node("SQT-001", TraceNodeKind.SystemQualificationTest)
        ];
        IReadOnlyList<TraceRelation> relations =
        [
            new() { From = "SYS-001", To = "SWE-001", Kind = TraceRelationKind.AllocatedTo },
            new() { From = "SWE-001", To = "SQT-001", Kind = TraceRelationKind.VerifiedBy }
        ];
        var baseline = new TraceBaseline
        {
            BaselineId = "BL-REVIEW-1",
            FrozenAt = FrozenAt,
            SourceRevision = "rev-review",
            PreviousBaselineId = string.Empty,
            PreviousHash = string.Empty,
            GraphDigest = TraceBaselineHasher.ComputeGraphDigest(nodes, relations, [], "rev-review"),
            ContentHash = string.Empty,
            Nodes = nodes,
            Relations = relations,
            Processes = []
        };
        return baseline with { ContentHash = TraceBaselineHasher.ComputeContentHash(baseline) };
    }

    private static TraceNode Node(string id, TraceNodeKind kind) => new()
    {
        Id = id,
        Kind = kind,
        Title = id,
        Source = new TraceSourceLocation($"{id.ToLowerInvariant()}.md", 1),
        Revision = "sha256:review"
    };
}
