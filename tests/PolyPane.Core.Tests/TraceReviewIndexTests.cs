using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceReviewIndexTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Listing_builds_the_index_and_then_reads_only_headers()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var baseline = Baseline();
        await store.SaveAsync(TraceReview.Create("First", baseline, null, "alice", Now));
        await store.SaveAsync(TraceReview.Create("Second", baseline, ["SYS-001"], "alice", Now.AddMinutes(1)));

        store.ResetStatistics();
        var first = await store.ListSummariesAsync();

        Assert.Equal(2, store.FullParseCount);
        Assert.True(first.IndexRebuilt);
        Assert.Empty(first.Problems);
        Assert.Equal(["Second", "First"], first.Entries.Select(entry => entry.Title));
        Assert.True(File.Exists(TraceReviewIndex.GetPath(store.ReviewsRoot)));

        store.ResetStatistics();
        var second = await store.ListSummariesAsync();

        Assert.Equal(0, store.FullParseCount);
        Assert.False(second.IndexRebuilt);
        Assert.Equal(first.Entries.Select(entry => entry.Id), second.Entries.Select(entry => entry.Id));
    }

    [Fact]
    public async Task Index_entries_describe_the_review_and_match_the_file_hash()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var baseline = Baseline();
        var created = TraceReview.Create("Scoped", baseline, ["SYS-001"], "alice", Now);
        var commented = TraceReview.AddComment(
            created, baseline, "SYS-001", TraceReviewCommentKind.Concern, "Missing owner.", "bob", Now);
        await store.SaveAsync(commented);

        var catalog = await store.ListSummariesAsync();
        var entry = Assert.Single(catalog.Entries);

        Assert.Equal("Scoped", entry.Title);
        Assert.Equal(TraceReviewStatus.Open, entry.Status);
        Assert.Equal(baseline.BaselineId, entry.BaselineId);
        Assert.Equal(baseline.ContentHash, entry.BaselineContentHash);
        Assert.Equal(1, entry.ItemCount);
        Assert.Equal(1, entry.CommentCount);
        Assert.Equal(Now, entry.CreatedAt);
        Assert.Null(entry.ClosedAt);

        var bytes = await File.ReadAllBytesAsync(Path.Combine(store.ReviewsRoot, entry.File));
        Assert.Equal(TraceBaselineHasher.ComputeSha256(bytes), entry.FileSha256);
    }

    [Fact]
    public async Task A_changed_review_is_reparsed_and_the_index_rebuilt()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var baseline = Baseline();
        var review = TraceReview.Create("Review", baseline, null, "alice", Now);
        await store.SaveAsync(review);
        await store.ListSummariesAsync();

        var commented = TraceReview.AddComment(
            review, baseline, null, TraceReviewCommentKind.Comment, "General remark.", "bob", Now);
        await store.SaveAsync(commented);

        store.ResetStatistics();
        var catalog = await store.ListSummariesAsync();

        Assert.Equal(1, store.FullParseCount);
        Assert.True(catalog.IndexRebuilt);
        Assert.Equal(1, Assert.Single(catalog.Entries).CommentCount);
    }

    [Fact]
    public async Task A_deleted_index_is_rebuilt_on_the_next_listing()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        await store.SaveAsync(TraceReview.Create("Review", Baseline(), null, "alice", Now));
        await store.ListSummariesAsync();
        File.Delete(TraceReviewIndex.GetPath(store.ReviewsRoot));

        store.ResetStatistics();
        var catalog = await store.ListSummariesAsync();

        Assert.Equal(1, store.FullParseCount);
        Assert.True(catalog.IndexRebuilt);
        Assert.Single(catalog.Entries);
        Assert.True(File.Exists(TraceReviewIndex.GetPath(store.ReviewsRoot)));
    }

    [Fact]
    public async Task A_damaged_index_is_rebuilt_without_a_problem()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        await store.SaveAsync(TraceReview.Create("Review", Baseline(), null, "alice", Now));
        await store.ListSummariesAsync();
        await File.WriteAllTextAsync(TraceReviewIndex.GetPath(store.ReviewsRoot), "{not json");

        store.ResetStatistics();
        var catalog = await store.ListSummariesAsync();

        Assert.Empty(catalog.Problems);
        Assert.Equal(1, store.FullParseCount);
        Assert.True(catalog.IndexRebuilt);
        Assert.Single(catalog.Entries);
    }

    [Fact]
    public async Task Deleting_a_review_file_drops_its_entry_from_the_index()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        var baseline = Baseline();
        var first = TraceReview.Create("First", baseline, null, "alice", Now);
        var second = TraceReview.Create("Second", baseline, null, "alice", Now.AddMinutes(1));
        await store.SaveAsync(first);
        await store.SaveAsync(second);
        await store.ListSummariesAsync();

        File.Delete(store.GetPath(first.Id));
        var catalog = await store.ListSummariesAsync();

        Assert.Equal(["Second"], catalog.Entries.Select(entry => entry.Title));
        Assert.True(catalog.IndexRebuilt);
        var cached = await TraceReviewIndex.ReadAsync(TraceReviewIndex.GetPath(store.ReviewsRoot));
        Assert.Equal(["Second"], cached!.Select(entry => entry.Title));
    }

    [Fact]
    public async Task A_corrupt_review_file_is_reported_and_left_out_of_the_index()
    {
        using var temp = new TempDirectory();
        var store = new TraceReviewStore(temp.Root);
        await store.SaveAsync(TraceReview.Create("Good", Baseline(), null, "alice", Now));
        await File.WriteAllTextAsync(Path.Combine(store.ReviewsRoot, "RV-broken.json"), "{not a review");

        var catalog = await store.ListSummariesAsync();

        Assert.Single(catalog.Entries);
        Assert.Single(catalog.Problems);
        Assert.Contains("RV-broken.json", catalog.Problems[0], StringComparison.Ordinal);
        var cached = await TraceReviewIndex.ReadAsync(TraceReviewIndex.GetPath(store.ReviewsRoot));
        Assert.DoesNotContain(cached!, entry => entry.File == "RV-broken.json");
    }

    private static TraceBaseline Baseline()
    {
        IReadOnlyList<TraceNode> nodes =
        [
            Node("SYS-001", TraceNodeKind.SystemRequirement),
            Node("SWE-001", TraceNodeKind.SoftwareRequirement)
        ];
        IReadOnlyList<TraceRelation> relations =
        [
            new() { From = "SYS-001", To = "SWE-001", Kind = TraceRelationKind.AllocatedTo }
        ];
        var baseline = new TraceBaseline
        {
            BaselineId = "BL-INDEX-1",
            FrozenAt = Now,
            SourceRevision = "rev-index",
            PreviousBaselineId = string.Empty,
            PreviousHash = string.Empty,
            GraphDigest = TraceBaselineHasher.ComputeGraphDigest(nodes, relations, [], "rev-index"),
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
        Revision = "sha256:index"
    };
}
