using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class VModelTests
{
    [Fact]
    public void Stations_cover_the_system_and_software_processes_and_pair_symmetrically()
    {
        // The V station diagram stays a SYS/SWE shape; hardware items are drawn by the
        // link map and counted by the matrix instead of getting their own stations.
        Assert.Equal(11, VModelStations.All.Count);
        Assert.Equal(5, VModelStations.All.Count(station => station.Arm == VModelArm.Left));
        Assert.Single(VModelStations.All, station => station.Arm == VModelArm.Base);
        Assert.Equal(5, VModelStations.All.Count(station => station.Arm == VModelArm.Right));
        Assert.All(VModelStations.All, station => Assert.True(TraceProcessValues.IsKnown(station.Process)));
        Assert.DoesNotContain(VModelStations.All, station =>
            station.Process.StartsWith("HWE", StringComparison.Ordinal));

        Assert.Equal(5, VModelStations.Pairs.Count);
        foreach (var (process, counterpart) in VModelStations.Pairs)
        {
            var station = VModelStations.Find(process);
            Assert.NotNull(station);
            Assert.Equal(counterpart, station!.CounterpartProcess);
            Assert.Equal(process, VModelStations.Find(counterpart)!.CounterpartProcess);
        }

        Assert.Null(VModelStations.Find("SYS.1")!.CounterpartProcess);
        Assert.Null(VModelStations.Find("SUP.1"));
    }

    [Fact]
    public void Layout_places_both_arms_without_overlapping_cards()
    {
        var layout = VModelLayout.Build(1280, 440);

        Assert.False(layout.UseGridFallback);
        Assert.Equal(11, layout.Cards.Count);
        Assert.Equal(3, layout.Spine.Count);
        Assert.Equal(5, layout.PairWires.Count);

        var left = VModelStations.All.Where(station => station.Arm == VModelArm.Left).ToList();
        for (var index = 1; index < left.Count; index++)
        {
            var previous = layout.Anchors[left[index - 1].Process];
            var current = layout.Anchors[left[index].Process];
            Assert.True(current.X > previous.X);
            Assert.True(current.Y > previous.Y);
        }

        var right = VModelStations.All.Where(station => station.Arm == VModelArm.Right).ToList();
        for (var index = 1; index < right.Count; index++)
        {
            var previous = layout.Anchors[right[index - 1].Process];
            var current = layout.Anchors[right[index].Process];
            Assert.True(current.X > previous.X);
            Assert.True(current.Y < previous.Y);
        }

        foreach (var card in layout.Cards)
        {
            Assert.InRange(card.Value.X, 0, layout.Width - VModelLayout.CardWidth);
            Assert.InRange(card.Value.Y, 0, layout.Height - VModelLayout.CardHeight);
        }

        var cards = layout.Cards.ToList();
        for (var first = 0; first < cards.Count; first++)
        {
            for (var second = first + 1; second < cards.Count; second++)
            {
                Assert.False(
                    cards[first].Value.Intersects(cards[second].Value),
                    $"{cards[first].Key} overlaps {cards[second].Key}.");
            }
        }

        var baseCard = layout.Cards["SWE.3"];
        Assert.Equal(layout.Width / 2, baseCard.X + VModelLayout.CardWidth / 2);
        Assert.Equal(baseCard.Y, layout.Stem.To.Y);
        Assert.Equal(layout.Height, baseCard.Bottom + VModelLayout.BaseLift);
    }

    [Fact]
    public void Layout_falls_back_when_the_panel_is_too_small()
    {
        Assert.True(VModelLayout.Build(880, 440).UseGridFallback);
        Assert.True(VModelLayout.Build(1280, 360).UseGridFallback);
        Assert.True(VModelLayout.Build(0, 0).UseGridFallback);

        var fallback = VModelLayout.Build(880, 440);
        Assert.Empty(fallback.Cards);
        Assert.Empty(fallback.Spine);
        Assert.Empty(fallback.PairWires);
    }

    [Fact]
    public void Evidence_map_marks_shared_covered_and_missing_stations()
    {
        var packages = new List<VModelEvidenceSummary>
        {
            Summary("EP-1", new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero), ["SYS.1", "SYS.2", "SYS.3", "SYS.4", "SYS.5"]),
            Summary("EP-2", new DateTimeOffset(2026, 12, 23, 10, 5, 0, TimeSpan.Zero), ["SWE.1", "SWE.2", "SWE.3", "SWE.4", "SWE.6"])
        };

        var map = VModelEvidenceMap.Build(packages);

        Assert.Equal(11, map.Count);
        Assert.Equal("EP-2", map["SWE.1"].PackageId);
        Assert.Equal(4, map["SWE.1"].SharedCount);
        Assert.Equal(0, map["SWE.2"].SharedCount);
        Assert.Single(map["SWE.3"].PackageIds);
        Assert.Equal("EP-1", map["SYS.1"].PackageId);
        Assert.Equal("BL-0001", map["SYS.1"].BaselineId);
        Assert.False(map["SWE.5"].HasEvidence);
        Assert.Empty(map["SWE.5"].PackageIds);
        Assert.Null(map["SWE.5"].BaselineId);
    }

    [Fact]
    public async Task Matrix_rows_follow_v_order_and_expose_empty_cells()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);
        var report = TraceAssurance.Assess(graph);
        var packages = new List<VModelEvidenceSummary>
        {
            Summary("EP-1", new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero), ["SYS.1", "SYS.2", "SYS.3", "SYS.4", "SYS.5"]),
            Summary("EP-2", new DateTimeOffset(2026, 12, 23, 10, 5, 0, TimeSpan.Zero), ["SWE.1", "SWE.2", "SWE.3", "SWE.4", "SWE.6"])
        };

        var rows = VModelMatrix.Build(report.Processes, packages);

        Assert.Equal(11, rows.Count);
        Assert.Equal(
            new[] { "SYS.1", "SYS.2", "SYS.3", "SWE.1", "SWE.2", "SWE.3", "SWE.4", "SWE.5", "SWE.6", "SYS.4", "SYS.5" },
            rows.Select(row => row.Process));

        var systemRequirements = rows.Single(row => row.Process == "SYS.2");
        Assert.Equal(TraceAssessmentStatus.Ready, systemRequirements.Status);
        Assert.Equal(new[] { true, false }, systemRequirements.Cells.Select(cell => cell.IsCovered));
        Assert.Equal("BL-0001", systemRequirements.BaselineId);
        Assert.Equal(1, systemRequirements.NodeCount);

        var integrationTest = rows.Single(row => row.Process == "SWE.5");
        Assert.Equal(new[] { false, false }, integrationTest.Cells.Select(cell => cell.IsCovered));
        Assert.Null(integrationTest.BaselineId);
    }

    [Fact]
    public async Task Link_map_layers_nodes_by_owning_process()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);

        var map = VModelLinkLayout.Build(graph, 900, 360);

        Assert.Equal(graph.Nodes.Count, map.Nodes.Count);
        Assert.Equal(graph.Relations.Count, map.Edges.Count);
        Assert.Equal(12, map.Nodes.Count);
        Assert.Equal(0, map.Nodes.Single(node => node.Id == "STKH-001").Layer);
        Assert.Equal(1, map.Nodes.Single(node => node.Id == "SYSR-001").Layer);
        Assert.Equal(2, map.Nodes.Single(node => node.Id == "SYSA-001").Layer);
        Assert.Equal(4, map.Nodes.Single(node => node.Id == "SWDD-001").Layer);
        Assert.Equal(6, map.Nodes.Single(node => node.Id == "SYSQ-001").Layer);
        Assert.Equal(3, VModelLinkLayout.LayerOf("SWE.2"));

        foreach (var node in map.Nodes)
        {
            Assert.InRange(node.X, 0, map.Width);
            Assert.InRange(node.Y, 0, map.Height);
        }

        var byLayer = map.Nodes.GroupBy(node => node.Layer).ToList();
        Assert.All(byLayer, group => Assert.Single(group.Select(node => node.X).Distinct()));

        Assert.Contains(map.Edges, edge => edge is { From: "SYSR-001", To: "SYSQ-001", Kind: TraceRelationKind.VerifiedBy });
        Assert.Equal(map.Nodes.Count, map.Nodes.Select(node => node.Id).Distinct().Count());
    }

    [Fact]
    public async Task Catalog_loads_sealed_packages_and_their_processes()
    {
        using var temp = new TempDirectory();
        var graph = await ScanDemoAsync(temp.Root);
        var store = new TraceEvidenceStore(temp.Root);
        var created = await store.CreateAsync(graph, "rev-1", null, DateTimeOffset.UtcNow);

        var entries = await TraceEvidenceCatalog.LoadAsync(temp.Root);

        var entry = Assert.Single(entries);
        Assert.Equal(created.Manifest.PackageId, entry.Package.Manifest.PackageId);
        Assert.Equal(created.ManifestSha256, entry.Package.ManifestSha256);
        Assert.Equal(15, entry.Processes.Count);

        var summary = VModelEvidenceSummary.FromCatalogEntry(entry);
        Assert.Equal(11, summary.Processes.Count);
        Assert.Equal(created.Manifest.PackageId, summary.PackageId);
        Assert.Equal(entry.Package.Manifest.Files.Count, summary.FileCount);

        Assert.Empty(await TraceEvidenceCatalog.LoadAsync(Path.Combine(temp.Root, "missing")));
    }

    private static VModelEvidenceSummary Summary(string packageId, DateTimeOffset createdAt, IReadOnlyList<string> processes) => new()
    {
        PackageId = packageId,
        CreatedAt = createdAt,
        SourceRevision = "rev-1",
        BaselineId = "BL-0001",
        BaselineHash = "9adf5fd748e0c1b4",
        Status = TraceAssessmentStatus.Ready,
        Processes = processes,
        FileCount = 2
    };

    private static async Task<TraceGraph> ScanDemoAsync(string root)
    {
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(root, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        return TraceGraphBuilder.Build(scan);
    }
}
