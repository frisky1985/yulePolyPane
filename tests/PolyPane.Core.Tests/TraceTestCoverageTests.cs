using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceTestCoverageTests
{
    [Fact]
    public async Task Results_classify_each_requirement()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SYS-001","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"verified_by","target":"SYSQ-001"}]}
            {"id":"SYS-002","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"verified_by","target":"SYSQ-002"}]}
            {"id":"SYS-003","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"verified_by","target":"SYSQ-003"}]}
            {"id":"SYS-004","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"verified_by","target":"SYSQ-004"}]}
            {"id":"SYS-005","kind":"SystemRequirement","processes":["SYS.2"]}
            {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"pass","executed_at":"2026-12-20","environment":"hil-bench"}}
            {"id":"SYSQ-002","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"fail"}}
            {"id":"SYSQ-003","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"blocked"}}
            {"id":"SYSQ-004","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"not_run"}}
            """);

        var coverage = TraceTestCoverage.Build(graph);

        Assert.Equal(5, coverage.Total);
        Assert.Equal(1, coverage.Covered);
        Assert.Equal(1, coverage.Failed);
        Assert.Equal(1, coverage.Blocked);
        Assert.Equal(1, coverage.NotRun);
        Assert.Equal(1, coverage.Uncovered);
        Assert.Equal(TraceCoverageState.Covered, State(coverage, "SYS-001"));
        Assert.Equal(TraceCoverageState.Failed, State(coverage, "SYS-002"));
        Assert.Equal(TraceCoverageState.Blocked, State(coverage, "SYS-003"));
        Assert.Equal(TraceCoverageState.NotRun, State(coverage, "SYS-004"));
        Assert.Equal(TraceCoverageState.Uncovered, State(coverage, "SYS-005"));
        Assert.Equal(["SYSQ-001"], coverage.Entries.Single(entry => entry.RequirementId == "SYS-001").TestIds);
        Assert.Empty(coverage.Entries.Single(entry => entry.RequirementId == "SYS-005").TestIds);
    }

    [Fact]
    public async Task A_pass_anywhere_wins_and_failures_are_reported_before_blocked_runs()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SWE-001","kind":"SoftwareRequirement","processes":["SWE.1"],"links":[{"type":"verified_by","target":"SWEQ-001"},{"type":"verified_by","target":"SWEQ-002"}]}
            {"id":"SWE-002","kind":"SoftwareRequirement","processes":["SWE.1"],"links":[{"type":"verified_by","target":"SWEQ-001"},{"type":"verified_by","target":"SWEQ-003"}]}
            {"id":"SWEQ-001","kind":"SoftwareQualificationTest","processes":["SWE.6"],"attributes":{"result":"pass"}}
            {"id":"SWEQ-002","kind":"SoftwareQualificationTest","processes":["SWE.6"],"attributes":{"result":"fail"}}
            {"id":"SWEQ-003","kind":"SoftwareQualificationTest","processes":["SWE.6"],"attributes":{"result":"blocked"}}
            """);

        var coverage = TraceTestCoverage.Build(graph);

        var mixed = Assert.Single(coverage.Entries, entry => entry.RequirementId == "SWE-001");
        Assert.Equal(TraceCoverageState.Covered, mixed.State);
        Assert.Equal(["SWEQ-001", "SWEQ-002"], mixed.TestIds);

        var failedOverBlocked = Assert.Single(coverage.Entries, entry => entry.RequirementId == "SWE-002");
        Assert.Equal(TraceCoverageState.Covered, failedOverBlocked.State);
    }

    [Fact]
    public async Task A_requirement_without_a_result_on_its_test_counts_as_not_run()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"CODE-001","kind":"CodeUnit","processes":["SWE.3"],"links":[{"type":"verified_by","target":"UT-001"}]}
            {"id":"UT-001","kind":"UnitTest","processes":["SWE.4"]}
            """);

        var coverage = TraceTestCoverage.Build(graph);

        Assert.Equal(TraceCoverageState.NotRun, State(coverage, "CODE-001"));
        Assert.Equal(0, coverage.Uncovered);
        Assert.Contains(graph.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingTestResult);
    }

    [Fact]
    public async Task Result_attributes_on_items_that_are_not_tests_do_not_count()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SYS-001","kind":"SystemRequirement","processes":["SYS.2"],"attributes":{"result":"pass"},"links":[{"type":"verified_by","target":"SYSQ-001"}]}
            {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"fail"}}
            """);

        var coverage = TraceTestCoverage.Build(graph);

        Assert.Equal(TraceCoverageState.Failed, State(coverage, "SYS-001"));
        Assert.Equal(1, coverage.Failed);
    }

    [Fact]
    public async Task An_unsupported_result_value_is_reported_and_treated_as_not_recorded()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SYS-001","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"verified_by","target":"SYSQ-001"}]}
            {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"flaky"}}
            """);

        var coverage = TraceTestCoverage.Build(graph);

        Assert.Equal(TraceCoverageState.NotRun, State(coverage, "SYS-001"));
        Assert.Contains(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue &&
                          diagnostic.NodeId == "SYSQ-001");
        Assert.Equal(TraceTestOutcome.NotRecorded, TraceTestCoverage.OutcomeOf(FindTest(graph, "SYSQ-001")));
    }

    [Fact]
    public async Task An_unparseable_execution_date_is_reported_but_kept()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"pass","executed_at":"last tuesday"}}
            """);

        Assert.True(graph.TryGetNode("SYSQ-001", out var node));
        Assert.Equal("last tuesday", node.GetAttribute(TraceAttributeNames.ExecutedAt));
        Assert.Contains(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue &&
                          diagnostic.NodeId == "SYSQ-001");
    }

    [Fact]
    public async Task An_overlong_environment_is_trimmed_and_reported()
    {
        using var temp = new TempDirectory();
        var environment = new string('x', TraceAttributeNames.EnvironmentMaxLength + 20);
        var graph = await ScanAsync(temp,
            "{\"id\":\"SYSQ-001\",\"kind\":\"SystemQualificationTest\",\"processes\":[\"SYS.5\"]," +
            "\"attributes\":{\"result\":\"pass\",\"environment\":\"" + environment + "\"}}");

        Assert.True(graph.TryGetNode("SYSQ-001", out var node));
        Assert.Equal(TraceAttributeNames.EnvironmentMaxLength, node.GetAttribute(TraceAttributeNames.Environment)!.Length);
        Assert.Contains(
            graph.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue &&
                          diagnostic.Message.Contains("environment", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_defect_outside_the_graph_is_reported_as_a_dangling_reference()
    {
        using var temp = new TempDirectory();
        var failing = await ScanAsync(temp, """
            {"id":"PRB-001","kind":"Problem","attributes":{"result":"fail","defect":"PRB-999"}}
            """);
        var linked = await ScanAsync(temp, """
            {"id":"PRB-001","kind":"Problem","attributes":{"result":"fail","defect":"PRB-002"}}
            {"id":"PRB-002","kind":"Problem","links":[{"type":"affects","target":"PRB-001"}]}
            """);

        Assert.Contains(
            failing.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.DanglingTarget &&
                          diagnostic.Message.Contains("PRB-999", StringComparison.Ordinal));
        Assert.DoesNotContain(
            linked.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.DanglingTarget);
    }

    [Fact]
    public async Task The_missing_result_rule_can_be_disabled_per_project()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"]}
            """);
        Assert.Contains(graph.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingTestResult);

        var tailored = TraceRuleTailoring.Apply(
            graph,
            TraceRuleConfiguration.Default.With(
                TraceDiagnosticCode.MissingTestResult,
                enabled: false,
                severity: null));

        Assert.DoesNotContain(tailored.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingTestResult);
        Assert.Contains(
            TraceRuleCatalog.All,
            definition => definition.Code == TraceDiagnosticCode.MissingTestResult);
    }

    [Fact]
    public async Task The_item_table_shows_the_result_only_for_test_items()
    {
        using var temp = new TempDirectory();
        var graph = await ScanAsync(temp, """
            {"id":"SYS-001","kind":"SystemRequirement","processes":["SYS.2"],"attributes":{"result":"pass"},"links":[{"type":"verified_by","target":"SYSQ-001"}]}
            {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"result":"pass"}}
            """);

        var rows = TraceTable.Build(graph);

        Assert.Equal(string.Empty, rows.Single(row => row.Id == "SYS-001").Result);
        Assert.Equal("pass", rows.Single(row => row.Id == "SYSQ-001").Result);
        Assert.Equal(
            ["SYSQ-001"],
            TraceTable.Apply(rows, new TraceTableQuery
                {
                    Search = "pass",
                    Column = TraceTableColumn.Result
                })
                .Where(row => row.Result.Length > 0)
                .Select(row => row.Id));
    }

    private static TraceNode FindTest(TraceGraph graph, string id)
    {
        Assert.True(graph.TryGetNode(id, out var node), $"'{id}' is missing from the graph.");
        return node;
    }

    private static TraceCoverageState State(TraceTestCoverage coverage, string requirementId) =>
        coverage.Entries.Single(entry => entry.RequirementId == requirementId).State;

    private static async Task<TraceGraph> ScanAsync(TempDirectory temp, string blocks)
    {
        var builder = new System.Text.StringBuilder("# Trace\n\n");
        foreach (var line in blocks.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            builder.Append("```polypane\n").Append(line).Append("\n```\n\n");
        }

        await File.WriteAllTextAsync(Path.Combine(temp.Root, "trace.md"), builder.ToString());
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }
}
