using System.Text;
using System.Text.Json;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class AssuranceTests
{
    [Fact]
    public void Rule_matrix_covers_every_process_and_node_kind_default()
    {
        var processes = TraceProcessRules.All
            .Select(rule => rule.Process)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(process => process, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            TraceProcessValues.All.OrderBy(process => process, StringComparer.Ordinal),
            processes);
        Assert.Equal(16, TraceProcessRules.All.Count);

        foreach (var rule in TraceProcessRules.All)
        {
            Assert.Equal(rule.Process, TraceProcessRules.DefaultProcessFor(rule.Kind));
            Assert.Same(rule, TraceProcessRules.Find(rule.Process, rule.Kind));
        }
    }

    [Fact]
    public async Task Hardware_chain_is_assessed_against_HWE_rules()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("hardware.md", """
            ```polypane
            {"id":"STKH-001","kind":"StakeholderRequirement","processes":["SYS.1"],"links":["HWER-001 refines"]}
            ```

            ```polypane
            {"id":"SYSR-001","kind":"SystemRequirement","processes":["SYS.2"],"links":["HWER-001 allocated_to"]}
            ```

            ```polypane
            {"id":"HWER-001","kind":"HardwareRequirement","processes":["HWE.1"],"links":["HWEA-001 implements","HWEA-001 allocated_to","HWEQ-001 verified_by"]}
            ```

            ```polypane
            {"id":"HWEA-001","kind":"HardwareArchitecture","processes":["HWE.2"],"links":["HWED-001 implements","HWEQ-001 verified_by"]}
            ```

            ```polypane
            {"id":"HWED-001","kind":"HardwareDetailedDesign","processes":["HWE.3"],"links":[]}
            ```

            ```polypane
            {"id":"HWEQ-001","kind":"HardwareQualificationTest","processes":["HWE.4"],"attributes":{"verification":"test","result":"pass"},"links":[]}
            ```
            """);

        var graph = await ScanAsync(temp);
        var report = TraceAssurance.Assess(graph);

        foreach (var process in new[] { "HWE.1", "HWE.2", "HWE.3", "HWE.4" })
        {
            var summary = Assert.Single(report.Processes, item => item.Process == process);
            Assert.Equal(TraceAssessmentStatus.Ready, summary.Status);
        }
    }

    [Fact]
    public async Task Fully_linked_vertical_chain_is_ready_in_every_process()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);

        var graph = await ScanAsync(temp);
        var report = TraceAssurance.Assess(graph);

        Assert.Equal(TraceAssessmentStatus.Ready, report.Status);
        Assert.All(
            report.Processes.Where(process => process.NodeCount > 0),
            process => Assert.Equal(TraceAssessmentStatus.Ready, process.Status));
        Assert.Equal(0, report.GapCount);
        Assert.Equal(0, report.ErrorCount);

        // The fixture records no test results, so every test item raises the missing
        // result warning; that fact must not move a fully linked process off Ready.
        Assert.Contains(graph.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingTestResult);
        Assert.DoesNotContain(graph.Diagnostics, diagnostic =>
            diagnostic.Severity != TraceDiagnosticSeverity.Info &&
            diagnostic.Code != TraceDiagnosticCode.MissingTestResult);
    }

    [Fact]
    public async Task Missing_required_relation_names_its_process_and_turns_it_in_progress()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("STK-001", "StakeholderRequirement", links: Links(("refines", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", links: Links(("verified_by", "SYSTEST-001"))),
            Node("SYSTEST-001", "SystemQualificationTest")));

        var graph = await ScanAsync(temp);
        var missing = Assert.Single(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingAllocation);

        Assert.Equal("SYS.2", missing.Process);
        Assert.Equal("SYS-001", missing.NodeId);

        var sys2 = Assert.Single(TraceAssurance.Assess(graph).Processes, process => process.Process == "SYS.2");
        Assert.Equal(TraceAssessmentStatus.InProgress, sys2.Status);
        Assert.Equal(1, sys2.GapCount);
    }

    [Fact]
    public async Task Missing_upstream_trace_disappears_when_an_allowed_option_is_present()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("swe.md", Block(
            Node(
                "SWE-001",
                "SoftwareRequirement",
                links: Links(("implements", "SWEARCH-001"), ("verified_by", "SWETEST-001"))),
            Node("SWEARCH-001", "SoftwareArchitecture"),
            Node("SWETEST-001", "SoftwareQualificationTest")));

        var withoutUpstream = await ScanAsync(temp);
        Assert.Contains(
            withoutUpstream.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingUpstreamTrace &&
                          diagnostic.NodeId == "SWE-001" &&
                          diagnostic.Process == "SWE.1");

        temp.WriteFile("sys.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "SWE-001")))));
        var withUpstream = await ScanAsync(temp);

        Assert.DoesNotContain(
            withUpstream.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingUpstreamTrace &&
                          diagnostic.NodeId == "SWE-001");
    }

    [Fact]
    public void Empty_graph_is_not_started_and_dangling_links_block_the_process()
    {
        var empty = TraceAssurance.Assess(TraceGraph.Empty);
        Assert.Equal(TraceAssessmentStatus.NotStarted, empty.Status);
        Assert.All(empty.Processes, process => Assert.Equal(TraceAssessmentStatus.NotStarted, process.Status));

        var dangling = Build(
            Node("SYS-001", "SystemRequirement", links: Links(
                ("allocated_to", "MISSING-001"),
                ("verified_by", "MISSING-002"))));
        var report = TraceAssurance.Assess(dangling);
        var sys2 = Assert.Single(report.Processes, process => process.Process == "SYS.2");

        Assert.Equal(TraceAssessmentStatus.Blocked, sys2.Status);
        Assert.True(sys2.ErrorCount > 0);
        Assert.Equal(TraceAssessmentStatus.Blocked, report.Status);
        Assert.True(report.ErrorCount > 0);
    }

    [Fact]
    public void Change_request_and_problem_require_an_affects_link()
    {
        var graph = Build(
            Node("CR-001", "ChangeRequest"),
            Node("PRB-001", "Problem", links: Links(("affects", "SYS-001"))),
            Node("SYS-001", "SystemRequirement", links: Links(("verified_by", "TEST-001"))),
            Node("TEST-001", "SystemQualificationTest"));

        Assert.Contains(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingImpact &&
                          diagnostic.NodeId == "CR-001");
        Assert.DoesNotContain(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingImpact &&
                          diagnostic.NodeId == "PRB-001");
    }

    [Fact]
    public async Task Freezing_is_refused_while_error_diagnostics_exist()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("trace.md", Block(
            Node("SYS-001", "SystemRequirement", links: Links(("allocated_to", "MISSING-001")))));
        var graph = await ScanAsync(temp);
        var store = new TraceBaselineStore(temp.Root);

        Assert.NotEmpty(TraceBaselineFactory.GetBlockers(graph));
        var result = await store.FreezeAsync(graph, "rev-1", DateTimeOffset.UnixEpoch);

        Assert.False(result.Frozen);
        Assert.NotEmpty(result.Blockers);
        Assert.Null(result.Path);
        var files = Directory.Exists(store.DirectoryPath)
            ? Directory.GetFiles(store.DirectoryPath, "baseline-*.json")
            : [];
        Assert.Empty(files);
    }

    [Fact]
    public async Task Baselines_are_immutable_hashed_and_chained()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var firstGraph = await ScanAsync(temp);
        var store = new TraceBaselineStore(temp.Root);

        var first = await store.FreezeAsync(firstGraph, "rev-1", DateTimeOffset.UnixEpoch);
        Assert.True(first.Frozen);
        Assert.NotNull(first.Baseline);
        Assert.True(TraceBaselineHasher.Verify(first.Baseline));

        var restored = TraceBaselineStore.Deserialize(TraceBaselineStore.Serialize(first.Baseline));
        Assert.Equal(first.Baseline!.BaselineId, restored.BaselineId);
        Assert.Equal(first.Baseline.ContentHash, restored.ContentHash);
        Assert.Equal(first.Baseline.Nodes.Count, restored.Nodes.Count);
        Assert.Equal(first.Baseline.Processes.Count, restored.Processes.Count);

        temp.WriteFile("swe.md", Block(
            Node(
                "SWE-001",
                "SoftwareRequirement",
                title: "Revised software requirement",
                links: Links(("implements", "SWEARCH-001"), ("verified_by", "SWETEST-001"))),
            Node("SWEARCH-001", "SoftwareArchitecture", links: Links(
                ("implements", "SWEDD-001"),
                ("verified_by", "SWEINT-001"))),
            Node("SWEDD-001", "SoftwareDetailedDesign", links: Links(("implements", "CODE-001"))),
            Node("CODE-001", "CodeUnit", links: Links(("verified_by", "UT-001"))),
            Node("SWEINT-001", "SoftwareIntegrationTest"),
            Node("SWETEST-001", "SoftwareQualificationTest")));
        var secondGraph = await ScanAsync(temp);

        var second = await store.FreezeAsync(secondGraph, "rev-2", DateTimeOffset.UnixEpoch.AddMinutes(1));
        Assert.True(second.Frozen);
        Assert.Equal(first.Baseline.BaselineId, second.Baseline!.PreviousBaselineId);
        Assert.Equal(first.Baseline.ContentHash, second.Baseline.PreviousHash);
        Assert.NotEqual(first.Baseline.ContentHash, second.Baseline.ContentHash);

        var chain = await store.VerifyChainAsync();
        Assert.True(chain.IsValid);
        Assert.Empty(chain.Problems);

        var tampered = second.Baseline with
        {
            Nodes = [.. second.Baseline.Nodes.Select(node =>
                node.Id == "SWE-001" ? node with { Title = "Tampered" } : node)]
        };
        Assert.False(TraceBaselineHasher.Verify(tampered));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.SaveAsync(second.Baseline with { SourceRevision = "rewritten" }));
        Assert.True(TraceBaselineHasher.Verify(first.Baseline));
    }

    [Fact]
    public async Task Impact_expands_changed_nodes_into_the_downstream_closure()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var baselineGraph = await ScanAsync(temp);
        var store = new TraceBaselineStore(temp.Root);
        var frozen = await store.FreezeAsync(baselineGraph, "rev-1", DateTimeOffset.UnixEpoch);
        Assert.True(frozen.Frozen);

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
        var fresh = await ScanAsync(temp);
        var current = TraceReconciler.Reconcile(baselineGraph, fresh);
        var report = TraceImpactAnalyzer.Compare(frozen.Baseline!, current);

        Assert.Contains(report.Changes, change =>
            change.NodeId == "SYS-001" && change.Kind == TraceChangeKind.Changed);
        Assert.Contains(report.Impacted, item => item.Node.Id == "SYSARCH-001");
        Assert.Contains(report.Impacted, item => item.Node.Id == "CODE-001");
        Assert.Contains(report.Impacted, item => item.Node.Id == "SWEARCH-001" && item.SuspectPath);
        Assert.NotEmpty(report.SuspectRelations);
        Assert.True(report.AffectedCount > report.Changes.Count);
    }

    [Fact]
    public async Task Impact_reports_added_and_removed_nodes_and_relations()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var baselineGraph = await ScanAsync(temp);
        var baseline = TraceBaselineFactory.Create(baselineGraph, "rev-1", null, DateTimeOffset.UnixEpoch);

        temp.WriteFile("swe.md", Block(
            Node("SWE-001", "SoftwareRequirement", links: Links(
                ("implements", "SWEARCH-001"),
                ("verified_by", "SWETEST-001"))),
            Node("SWEARCH-001", "SoftwareArchitecture", links: Links(
                ("implements", "SWEDD-001"),
                ("verified_by", "SWEINT-001"))),
            Node("SWEDD-001", "SoftwareDetailedDesign", links: Links(("implements", "CODE-001"))),
            Node("CODE-001", "CodeUnit", links: Links(("verified_by", "NEW-TEST-001"))),
            Node("SWEINT-001", "SoftwareIntegrationTest"),
            Node("SWETEST-001", "SoftwareQualificationTest")));
        temp.WriteFile("ut.md", Block(Node("NEW-TEST-001", "UnitTest")));
        var current = await ScanAsync(temp);
        var report = TraceImpactAnalyzer.Compare(baseline, current);

        Assert.Contains(report.Changes, change =>
            change.NodeId == "UT-001" && change.Kind == TraceChangeKind.Removed);
        Assert.Contains(report.Changes, change =>
            change.NodeId == "NEW-TEST-001" && change.Kind == TraceChangeKind.Added);
        Assert.Contains(report.AddedRelations, relation => relation.To == "NEW-TEST-001");
        Assert.Contains(report.RemovedRelations, relation => relation.To == "UT-001");
    }

    [Fact]
    public async Task Evidence_package_seals_snapshot_assessment_and_manifest_hashes()
    {
        using var temp = new TempDirectory();
        WriteChain(temp);
        var graph = await ScanAsync(temp);
        var baselineStore = new TraceBaselineStore(temp.Root);
        var frozen = await baselineStore.FreezeAsync(graph, "rev-1", DateTimeOffset.UnixEpoch);
        Assert.True(frozen.Frozen);

        var store = new TraceEvidenceStore(temp.Root);
        var package = await store.CreateAsync(
            graph,
            "rev-1",
            frozen.Baseline,
            DateTimeOffset.UnixEpoch);

        Assert.True(Directory.Exists(package.DirectoryPath));
        Assert.Equal(
            ["assessment.json", "manifest.json", "manifest.sha256", "snapshot.json"],
            Directory.GetFiles(package.DirectoryPath)
                .Select(Path.GetFileName)
                .OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(frozen.Baseline!.BaselineId, package.Manifest.BaselineId);
        Assert.Equal(frozen.Baseline.ContentHash, package.Manifest.BaselineHash);
        Assert.Equal(TraceAssessmentStatus.Ready, package.Manifest.Status);

        var verified = await TraceEvidenceStore.VerifyAsync(package.DirectoryPath);
        Assert.True(verified.IsValid);
        Assert.Empty(verified.Problems);

        var second = await store.CreateAsync(graph, "rev-1", frozen.Baseline, DateTimeOffset.UnixEpoch);
        Assert.NotEqual(package.DirectoryPath, second.DirectoryPath);
        Assert.True(Directory.Exists(package.DirectoryPath));

        await File.AppendAllTextAsync(
            Path.Combine(package.DirectoryPath, "assessment.json"),
            "\n",
            new UTF8Encoding(false));
        var tampered = await TraceEvidenceStore.VerifyAsync(package.DirectoryPath);
        Assert.False(tampered.IsValid);
        Assert.Contains(tampered.Problems, problem => problem.Contains("assessment.json"));
    }

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static TraceGraph Build(params string[] nodes)
    {
        var scan = new TraceScanResult
        {
            RootPath = "/virtual",
            Revision = "rev-1",
            Declarations = [.. nodes.Select((node, index) => Parse(node, index + 1))]
        };
        return TraceGraphBuilder.Build(scan);
    }

    private static TraceDeclaration Parse(string json, int line)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var links = new List<TraceLinkDeclaration>();
        if (root.TryGetProperty("links", out var linksElement))
        {
            foreach (var link in linksElement.EnumerateArray())
            {
                Assert.True(TraceRelationLabels.TryParseDeclaration(link.GetProperty("type").GetString(), out var kind));
                links.Add(new TraceLinkDeclaration(kind, link.GetProperty("target").GetString()!));
            }
        }

        return new TraceDeclaration
        {
            Id = TraceIdentity.Normalize(root.GetProperty("id").GetString()),
            Kind = Enum.Parse<TraceNodeKind>(root.GetProperty("kind").GetString()!),
            Title = root.TryGetProperty("title", out var title) ? title.GetString()! : string.Empty,
            Links = links,
            Source = new TraceSourceLocation($"/virtual/trace-{line}.md", line),
            Revision = "rev-1"
        };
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
