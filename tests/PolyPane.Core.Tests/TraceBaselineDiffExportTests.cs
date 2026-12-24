using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceBaselineDiffExportTests
{
    [Fact]
    public async Task Diff_export_records_both_baselines_and_file_hashes()
    {
        using var temp = new TempDirectory();
        var diff = SampleDiff();
        var exportedAt = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        var result = await new TraceBaselineDiffExporter(temp.Root).ExportAsync(
            diff,
            [TraceExportFormat.Html, TraceExportFormat.Pdf],
            exportedAt);

        Assert.StartsWith("diff-", Path.GetFileName(result.DirectoryPath), StringComparison.Ordinal);
        Assert.Equal(diff.LeftId, result.LeftId);
        Assert.Equal(diff.RightId, result.RightId);
        Assert.Equal(
            ["diff.html", "diff.pdf"],
            result.Files.Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "diff.html"));
        Assert.Contains("Baseline diff", html, StringComparison.Ordinal);
        Assert.Contains(diff.LeftId, html, StringComparison.Ordinal);
        Assert.Contains(diff.RightId, html, StringComparison.Ordinal);
        Assert.Contains(diff.LeftContentHash, html, StringComparison.Ordinal);
        Assert.Contains(diff.RightContentHash, html, StringComparison.Ordinal);
        Assert.Contains("SYS-001", html, StringComparison.Ordinal);
        Assert.Contains("NEW-001", html, StringComparison.Ordinal);
        Assert.Contains("sw.md", html, StringComparison.Ordinal);

        var pdf = await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "diff.pdf"));
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF-"u8.ToArray(), pdf[..5]);

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        Assert.Equal(diff.LeftId, manifest.RootElement.GetProperty("leftId").GetString());
        Assert.Equal(diff.RightId, manifest.RootElement.GetProperty("rightId").GetString());
        Assert.Equal(diff.LeftContentHash, manifest.RootElement.GetProperty("leftContentHash").GetString());
        Assert.Equal(diff.RightContentHash, manifest.RootElement.GetProperty("rightContentHash").GetString());
        Assert.Equal(diff.ChangedCount, manifest.RootElement.GetProperty("changedCount").GetInt32());
        Assert.Equal(diff.AddedCount, manifest.RootElement.GetProperty("addedCount").GetInt32());
        foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var name = file.GetProperty("name").GetString()!;
            var expected = file.GetProperty("sha256").GetString()!;
            var actual = TraceBaselineHasher.ComputeSha256(
                await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, name)));
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task Diff_export_rejects_other_formats()
    {
        using var temp = new TempDirectory();
        var exporter = new TraceBaselineDiffExporter(temp.Root);
        var diff = SampleDiff();

        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(
            diff,
            [TraceExportFormat.Docx],
            DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(
            diff,
            [],
            DateTimeOffset.UtcNow));
    }

    private static TraceBaselineDiff SampleDiff()
    {
        var nodes = new[]
        {
            new TraceDiffNode
            {
                Id = "SYS-001",
                Kind = TraceNodeKind.SystemRequirement,
                State = TraceDiffState.Changed,
                Left = Node("SYS-001", "rev-1"),
                Right = Node("SYS-001", "rev-2")
            },
            new TraceDiffNode
            {
                Id = "NEW-001",
                Kind = TraceNodeKind.UnitTest,
                State = TraceDiffState.Added,
                Right = Node("NEW-001", "rev-1")
            }
        };
        var relations = new[]
        {
            new TraceDiffRelation
            {
                Relation = new TraceRelation
                {
                    From = "SYS-001",
                    To = "SWE-001",
                    Kind = TraceRelationKind.AllocatedTo
                },
                State = TraceDiffState.Removed
            }
        };
        var documents = new[]
        {
            new TraceDiffDocument
            {
                RelativePath = "sw.md",
                Title = "Software",
                State = TraceDiffState.Changed,
                LeftSha256 = new string('a', 64),
                RightSha256 = new string('b', 64)
            }
        };
        return new TraceBaselineDiff
        {
            LeftId = "BL-LEFT",
            LeftContentHash = new string('c', 64),
            LeftGraphDigest = new string('d', 64),
            LeftFrozenAt = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero),
            LeftRevision = "rev-left",
            RightId = "BL-RIGHT",
            RightContentHash = new string('e', 64),
            RightGraphDigest = new string('f', 64),
            RightFrozenAt = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero),
            RightRevision = "rev-right",
            Nodes = nodes,
            Relations = relations,
            Documents = documents
        };
    }

    private static TraceNode Node(string id, string revision) => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = id,
        Source = new TraceSourceLocation("sys.md", 1),
        Revision = revision
    };
}
