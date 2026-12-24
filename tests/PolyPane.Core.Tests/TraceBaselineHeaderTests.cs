using System.Text;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceBaselineHeaderTests
{
    private static readonly DateTimeOffset FrozenAt = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Headers_expose_counts_and_hashes_and_the_full_baseline_stays_on_demand()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp);
        var store = new TraceBaselineStore(temp.Root);
        var frozen = await store.FreezeAsync(graph, "rev-1", FrozenAt);
        Assert.True(frozen.Frozen);

        var headers = await store.LoadHeadersAsync();
        var header = Assert.Single(headers);

        Assert.Equal(frozen.Baseline!.BaselineId, header.BaselineId);
        Assert.Equal(FrozenAt, header.FrozenAt);
        Assert.Equal("rev-1", header.SourceRevision);
        Assert.Equal(frozen.Baseline.ContentHash, header.ContentHash);
        Assert.Equal(frozen.Baseline.PreviousHash, header.PreviousHash);
        Assert.Equal(graph.Nodes.Count, header.NodeCount);
        Assert.Equal(graph.Relations.Count, header.RelationCount);
        Assert.Equal(frozen.Baseline.Documents.Count, header.DocumentCount);
        Assert.True(header.FileLength > 0);
        Assert.Equal(TimeSpan.Zero, header.LastWriteUtc.Offset);

        var loaded = await store.LoadByIdAsync(header.BaselineId);
        Assert.NotNull(loaded);
        Assert.Equal(graph.Nodes.Count, loaded.Nodes.Count);

        Assert.Null(await store.LoadByIdAsync("BL-DOES-NOT-EXIST"));
    }

    [Fact]
    public void A_header_skips_payloads_it_does_not_need()
    {
        const string Json = """
            {"baselineId":"BL-HEADER-1","frozenAt":"2026-12-24T09:00:00+00:00","sourceRevision":"rev-9",
             "previousBaselineId":"BL-0","previousHash":"sha256:prev","graphDigest":"sha256:graph",
             "contentHash":"sha256:content",
             "nodes":[{"id":1,"kind":"NotAKind"},{"id":2,"kind":"AlsoNot"},{"unknown":{"deep":[1,2,3]}}],
             "relations":[{"from":1}],"documents":[{"title":null}]}
            """;

        var header = TraceBaselineHeaderReader.Read(
            Encoding.UTF8.GetBytes(Json),
            "/tmp/baseline-BL-HEADER-1.json",
            Json.Length,
            FrozenAt);

        Assert.Equal("BL-HEADER-1", header.BaselineId);
        Assert.Equal("rev-9", header.SourceRevision);
        Assert.Equal("BL-0", header.PreviousBaselineId);
        Assert.Equal("sha256:prev", header.PreviousHash);
        Assert.Equal("sha256:content", header.ContentHash);
        Assert.Equal(3, header.NodeCount);
        Assert.Equal(1, header.RelationCount);
        Assert.Equal(1, header.DocumentCount);

        // The same bytes cannot be read as a baseline: nodes are intentionally not parsed here.
        Assert.ThrowsAny<Exception>(() => TraceBaselineStore.Deserialize(Json));
    }

    [Fact]
    public void A_truncated_header_is_reported_instead_of_silently_skipped()
    {
        const string Json = """{"baselineId":"BL-TRUNCATED","nodes":[{"id":"A"}""";

        var exception = Assert.Throws<InvalidDataException>(() => TraceBaselineHeaderReader.Read(
            Encoding.UTF8.GetBytes(Json),
            "/tmp/baseline-BL-TRUNCATED.json",
            Json.Length,
            FrozenAt));

        Assert.Contains("baseline-BL-TRUNCATED.json", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_baseline_without_an_id_is_rejected()
    {
        const string Json = """{"frozenAt":"2026-12-24T09:00:00+00:00","nodes":[]}""";

        Assert.Throws<InvalidDataException>(() => TraceBaselineHeaderReader.Read(
            Encoding.UTF8.GetBytes(Json),
            "/tmp/baseline-empty.json",
            Json.Length,
            FrozenAt));
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        temp.WriteFile("trace.md", """
            # Requirements

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Braking","processes":["SYS.2"],"links":[{"type":"allocated_to","target":"SWE-001"}]}
            ```

            ```polypane
            {"id":"SWE-001","kind":"SoftwareRequirement","title":"Wheel speed","processes":["SWE.1"],"links":[{"type":"verified_by","target":"SWEQ-001"}]}
            ```

            ```polypane
            {"id":"SWEQ-001","kind":"SoftwareQualificationTest","title":"HIL test","processes":["SWE.6"]}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }
}
