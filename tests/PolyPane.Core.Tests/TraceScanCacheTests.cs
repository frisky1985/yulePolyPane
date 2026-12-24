using System.Diagnostics;
using System.Text;
using PolyPane.Core.Traceability;
using Xunit;
using Xunit.Abstractions;

namespace PolyPane.Core.Tests;

public sealed class TraceScanCacheTests
{
    private readonly ITestOutputHelper _output;

    public TraceScanCacheTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Unchanged_files_are_reused_and_only_edited_files_are_reparsed()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("a.md", Block("SYS-001", "First title"));
        temp.WriteFile("b.md", Block("SYS-002", "Second title"));
        var cache = new TraceScanCacheStore(temp.Root);
        var scanner = new MarkdownTraceScanner();

        var first = await scanner.ScanAsync(temp.Root, cache);
        Assert.Equal(2, first.Declarations.Count);
        Assert.True(File.Exists(cache.FilePath));

        var second = await scanner.ScanAsync(temp.Root, cache);
        Assert.Equal(first.Revision, second.Revision);
        Assert.Equal(
            first.Declarations.Select(declaration => declaration.Id),
            second.Declarations.Select(declaration => declaration.Id));
        Assert.Equal("First title SYS-001", second.Declarations.Single(d => d.Id == "SYS-001").Title);

        temp.WriteFile("a.md", Block("SYS-001", "Edited title"));
        var third = await scanner.ScanAsync(temp.Root, cache);

        Assert.NotEqual(first.Revision, third.Revision);
        Assert.Equal("Edited title SYS-001", third.Declarations.Single(d => d.Id == "SYS-001").Title);
        Assert.Equal("Second title SYS-002", third.Declarations.Single(d => d.Id == "SYS-002").Title);

        var entries = await cache.LoadAsync();
        Assert.Equal(2, entries.Count);
        Assert.Contains("a.md", entries.Keys);
        Assert.Contains("b.md", entries.Keys);
    }

    [Fact]
    public async Task A_corrupt_cache_falls_back_to_a_full_rescan()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("a.md", Block("SYS-001", "Title"));
        var cache = new TraceScanCacheStore(temp.Root);
        var scanner = new MarkdownTraceScanner();
        var expected = await scanner.ScanAsync(temp.Root, cache);

        temp.WriteFile(".polypane/trace/scan-cache.json", "{ definitely not json");
        var actual = await scanner.ScanAsync(temp.Root, cache);

        Assert.Equal(expected.Revision, actual.Revision);
        Assert.Equal(expected.Declarations.Select(d => d.Id), actual.Declarations.Select(d => d.Id));
    }

    [Fact]
    public async Task Ten_thousand_items_rescan_consistently_from_the_cache()
    {
        using var temp = new TempDirectory();
        for (var file = 0; file < 100; file++)
        {
            var builder = new StringBuilder();
            builder.Append("# Items\n\n");
            for (var item = 0; item < 100; item++)
            {
                builder.Append(Block($"SYS-{file * 100 + item:D5}", "Title"));
                builder.Append('\n');
            }

            temp.WriteFile($"spec-{file:D3}.md", builder.ToString());
        }

        var cache = new TraceScanCacheStore(temp.Root);
        var scanner = new MarkdownTraceScanner();

        var cold = Stopwatch.StartNew();
        var first = await scanner.ScanAsync(temp.Root, cache);
        cold.Stop();
        var warm = Stopwatch.StartNew();
        var second = await scanner.ScanAsync(temp.Root, cache);
        warm.Stop();

        Assert.Equal(10000, first.Declarations.Count);
        Assert.Equal(10000, second.Declarations.Count);
        Assert.Equal(first.Revision, second.Revision);
        Assert.Equal(
            first.Declarations.Select(declaration => declaration.Id),
            second.Declarations.Select(declaration => declaration.Id));

        var entries = await cache.LoadAsync();
        Assert.Equal(100, entries.Count);
        _output.WriteLine($"10k items: cold {cold.ElapsedMilliseconds} ms, warm {warm.ElapsedMilliseconds} ms.");
    }

    private static string Block(string id, string title) =>
        $"```polypane\n{{\"id\":\"{id}\",\"kind\":\"SystemRequirement\",\"title\":\"{title} {id}\"}}\n```\n";
}
