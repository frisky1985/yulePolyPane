using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceImpactExportTests
{
    [Fact]
    public async Task Impact_export_records_the_baseline_hash_changes_and_suspect_paths()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var baselineGraph = await ScanAsync(temp);
        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            baselineGraph,
            "rev-1",
            new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        Assert.True(freeze.Frozen);
        var baseline = freeze.Baseline!;

        temp.WriteFile("sys.md", Block(
            Node("STK-001", "StakeholderRequirement", links: Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", title: "Changed system requirement", links: Links(
                ("allocated_to", "SYSARCH-001"),
                ("allocated_to", "SWE-001"),
                ("verified_by", "SYSTEST-001"))),
            Node("SYSARCH-001", "SystemArchitecture", links: Links(
                ("allocated_to", "SWEARCH-001"),
                ("verified_by", "SYSINT-001"))),
            Node("SYSINT-001", "SystemIntegrationTest"),
            Node("SYSTEST-001", "SystemQualificationTest")));
        temp.WriteFile("ut.md", Block(Node("NEW-TEST-001", "UnitTest")));
        var current = TraceReconciler.Reconcile(baselineGraph, await ScanAsync(temp));
        var exportedAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        var result = await new TraceImpactExporter(temp.Root).ExportAsync(
            baseline,
            current,
            [TraceExportFormat.Html, TraceExportFormat.Pdf],
            exportedAt);

        Assert.StartsWith("impact-", Path.GetFileName(result.DirectoryPath), StringComparison.Ordinal);
        Assert.Equal(baseline.BaselineId, result.BaselineId);
        Assert.Equal(baseline.ContentHash, result.BaselineContentHash);
        Assert.Equal(
            ["impact.html", "impact.pdf"],
            result.Files.Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal));

        var html = await File.ReadAllTextAsync(Path.Combine(result.DirectoryPath, "impact.html"));
        Assert.Contains(baseline.BaselineId, html, StringComparison.Ordinal);
        Assert.Contains(baseline.ContentHash, html, StringComparison.Ordinal);
        Assert.Contains(baseline.GraphDigest, html, StringComparison.Ordinal);
        Assert.Contains("Changes since the baseline", html, StringComparison.Ordinal);
        Assert.Contains("Affected downstream closure", html, StringComparison.Ordinal);
        Assert.Contains("Paths through suspect links", html, StringComparison.Ordinal);
        Assert.Contains("UT-001", html, StringComparison.Ordinal);
        Assert.Contains("NEW-TEST-001", html, StringComparison.Ordinal);
        Assert.Contains("SYS-001 --allocated_to--&gt; SYSARCH-001", html, StringComparison.Ordinal);

        var pdf = await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "impact.pdf"));
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF-"u8.ToArray(), pdf[..5]);

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        Assert.Equal(baseline.ContentHash, manifest.RootElement.GetProperty("baselineContentHash").GetString());
        Assert.Equal(baseline.GraphDigest, manifest.RootElement.GetProperty("baselineGraphDigest").GetString());
        Assert.True(manifest.RootElement.GetProperty("suspectPathCount").GetInt32() > 0);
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
    public async Task Impact_export_rejects_tampered_baselines_and_other_formats()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var baselineGraph = await ScanAsync(temp);
        var baseline = TraceBaselineFactory.Create(
            baselineGraph,
            "rev-1",
            null,
            new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        var exporter = new TraceImpactExporter(temp.Root);

        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(
            baseline,
            baselineGraph,
            [TraceExportFormat.Docx],
            DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(
            baseline,
            baselineGraph,
            [],
            DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<InvalidDataException>(() => exporter.ExportAsync(
            baseline with { GraphDigest = new string('0', 64) },
            baselineGraph,
            [TraceExportFormat.Html],
            DateTimeOffset.UtcNow));
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static void WriteChain(TempDirectory temp)
    {
        temp.WriteFile("sys.md", Block(
            Node("STK-001", "StakeholderRequirement", links: Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", links: Links(
                ("allocated_to", "SYSARCH-001"),
                ("allocated_to", "SWE-001"),
                ("verified_by", "SYSTEST-001"))),
            Node("SYSARCH-001", "SystemArchitecture", links: Links(
                ("allocated_to", "SWEARCH-001"),
                ("verified_by", "SYSINT-001"))),
            Node("SYSINT-001", "SystemIntegrationTest"),
            Node("SYSTEST-001", "SystemQualificationTest")));
        temp.WriteFile("swe.md", Block(
            Node("SWE-001", "SoftwareRequirement", links: Links(
                ("implements", "SWEARCH-001"),
                ("verified_by", "SWETEST-001"))),
            Node("SWEARCH-001", "SoftwareArchitecture", links: Links(
                ("implements", "SWEDD-001"),
                ("verified_by", "SWEINT-001"))),
            Node("SWEDD-001", "SoftwareDetailedDesign", links: Links(("implements", "CODE-001"))),
            Node("CODE-001", "CodeUnit", links: Links(("verified_by", "UT-001"))),
            Node("SWEINT-001", "SoftwareIntegrationTest"),
            Node("SWETEST-001", "SoftwareQualificationTest")));
        temp.WriteFile("ut.md", Block(Node("UT-001", "UnitTest")));
    }

    private static string Node(
        string id,
        string kind,
        string? links = null,
        string? title = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"id\":\"").Append(id).Append("\",\"kind\":\"").Append(kind).Append('"');
        if (title is not null)
        {
            builder.Append(",\"title\":\"").Append(title).Append('"');
        }

        if (links is not null)
        {
            builder.Append(",\"links\":").Append(links);
        }

        return builder.Append('}').ToString();
    }

    private static string Links(params (string Type, string Target)[] links)
    {
        var builder = new StringBuilder("[");
        for (var index = 0; index < links.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append("{\"type\":\"").Append(links[index].Type)
                .Append("\",\"target\":\"").Append(links[index].Target).Append("\"}");
        }

        return builder.Append(']').ToString();
    }

    private static string Block(params string[] nodes) =>
        string.Concat(nodes.Select(node => "```polypane\n" + node + "\n```\n\n"));
}
