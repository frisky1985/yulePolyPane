using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceRuleTailoringTests
{
    [Fact]
    public void Catalog_covers_every_tailorable_rule_code()
    {
        var ruleCodes = Enum.GetValues<TraceDiagnosticCode>()
            .Where(TraceRules.IsRuleCode)
            .ToList();

        Assert.Equal(ruleCodes.Count, TraceRuleCatalog.All.Count);
        foreach (var code in ruleCodes)
        {
            Assert.NotNull(TraceRuleCatalog.Find(code));
        }

        Assert.Equal(TraceRuleConfiguration.Default.EnabledCount, TraceRuleCatalog.All.Count);
        Assert.Equal(0, TraceRuleConfiguration.Default.DisabledCount);
        Assert.False(TraceRuleConfiguration.Default.HasOverrides);
    }

    [Fact]
    public void Disabling_a_rule_removes_only_its_findings()
    {
        var graph = Graph(Node("SYS-001", TraceNodeKind.SystemRequirement));
        Assert.Contains(graph.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.IsolatedNode);
        Assert.Contains(graph.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingAllocation);

        var configuration = TraceRuleConfiguration.Default
            .With(TraceDiagnosticCode.IsolatedNode, enabled: false, severity: null);
        var tailored = TraceRuleTailoring.Apply(graph, configuration);

        Assert.DoesNotContain(tailored.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.IsolatedNode);
        Assert.Contains(tailored.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingAllocation);
        Assert.Contains(tailored.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingUpstreamTrace);
        Assert.Single(tailored.Nodes);
    }

    [Fact]
    public void Severity_override_changes_findings_and_process_status()
    {
        var graph = Graph(Node("SYS-001", TraceNodeKind.SystemRequirement));
        var configuration = TraceRuleConfiguration.Default
            .With(
                TraceDiagnosticCode.MissingVerification,
                enabled: true,
                severity: TraceDiagnosticSeverity.Error);
        var tailored = TraceRuleTailoring.Apply(graph, configuration);

        var finding = Assert.Single(
            tailored.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.MissingVerification);
        Assert.Equal(TraceDiagnosticSeverity.Error, finding.Severity);

        var report = TraceAssurance.Assess(tailored);
        var sys2 = Assert.Single(report.Processes, process => process.Process == "SYS.2");
        Assert.Equal(TraceAssessmentStatus.Blocked, sys2.Status);
        Assert.True(report.ErrorCount > 0);
    }

    [Fact]
    public void Override_does_not_touch_structural_diagnostics()
    {
        var structural = new TraceDiagnostic
        {
            Code = TraceDiagnosticCode.InvalidJson,
            Severity = TraceDiagnosticSeverity.Error,
            Message = "block is not valid JSON"
        };
        var graph = new TraceGraph(
            [Node("SYS-001", TraceNodeKind.SystemRequirement)],
            [],
            [structural]);
        var configuration = TraceRuleConfiguration.Default
            .With(TraceDiagnosticCode.IsolatedNode, enabled: false, severity: null);

        var tailored = TraceRuleTailoring.Apply(graph, configuration);

        Assert.Contains(tailored.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidJson);
        Assert.DoesNotContain(tailored.Diagnostics, diagnostic => diagnostic.Code == TraceDiagnosticCode.IsolatedNode);
    }

    [Fact]
    public void Default_configuration_returns_the_same_graph()
    {
        var graph = Graph(Node("SYS-001", TraceNodeKind.SystemRequirement));

        Assert.Same(graph, TraceRuleTailoring.Apply(graph, TraceRuleConfiguration.Default));
        Assert.Same(graph, TraceRuleTailoring.Apply(graph, null));
    }

    [Fact]
    public async Task Configuration_round_trips_and_reset_removes_the_file()
    {
        using var temp = new TempDirectory();
        var store = new TraceRuleConfigurationStore(temp.Root);
        var configuration = TraceRuleConfiguration.Default
            .With(TraceDiagnosticCode.IsolatedNode, enabled: false, severity: null)
            .With(
                TraceDiagnosticCode.MissingVerification,
                enabled: true,
                severity: TraceDiagnosticSeverity.Error);

        await store.SaveAsync(configuration);

        Assert.True(File.Exists(store.FilePath));
        var json = await File.ReadAllTextAsync(store.FilePath);
        Assert.Contains("\"IsolatedNode\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Error\"", json, StringComparison.Ordinal);

        var loaded = await store.LoadAsync();
        Assert.False(loaded.IsEnabled(TraceDiagnosticCode.IsolatedNode));
        Assert.Equal(TraceDiagnosticSeverity.Error, loaded.SeverityFor(TraceDiagnosticCode.MissingVerification));
        Assert.Equal(2, loaded.Settings.Count);
        Assert.Equal(TraceRuleCatalog.All.Count - 1, loaded.EnabledCount);

        await store.SaveAsync(TraceRuleConfiguration.Default);
        Assert.False(File.Exists(store.FilePath));
        Assert.Equal(
            TraceRuleCatalog.All.Count,
            (await store.LoadAsync()).EnabledCount);
    }

    [Fact]
    public async Task Missing_configuration_file_means_defaults()
    {
        using var temp = new TempDirectory();
        var configuration = await new TraceRuleConfigurationStore(temp.Root).LoadAsync();

        Assert.False(configuration.HasOverrides);
        Assert.Equal(TraceRuleCatalog.All.Count, configuration.EnabledCount);
    }

    [Fact]
    public void Unknown_rule_code_is_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(() => TraceRuleConfiguration.Deserialize(
            """
            {
              "rules": {
                "NoSuchRule": { "enabled": false }
              }
            }
            """));

        Assert.Contains("NoSuchRule", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_severity_is_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(() => TraceRuleConfiguration.Deserialize(
            """
            {
              "rules": {
                "MissingVerification": { "severity": "fatal" }
              }
            }
            """));

        Assert.Contains("severity", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_setting_is_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(() => TraceRuleConfiguration.Deserialize(
            """
            {
              "rules": {
                "MissingVerification": { "enabledd": false }
              }
            }
            """));

        Assert.Contains("enabledd", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Broken_configuration_surfaces_from_the_store()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".polypane/trace/config.json", "{ not json");

        await Assert.ThrowsAsync<InvalidDataException>(
            () => new TraceRuleConfigurationStore(temp.Root).LoadAsync());
    }

    private static TraceGraph Graph(params TraceNode[] nodes) => new(nodes, []);

    private static TraceNode Node(string id, TraceNodeKind kind) => new()
    {
        Id = id,
        Kind = kind,
        Title = id,
        Source = new TraceSourceLocation("spec.md", 1),
        Revision = "sha256:abc"
    };
}
