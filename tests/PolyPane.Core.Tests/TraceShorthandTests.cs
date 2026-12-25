using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceShorthandTests
{
    [Fact]
    public async Task Shorthand_links_accept_all_three_orders_and_kind_aliases()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            # Short declarations

            ```polypane
            {"id":"SYS-001","kind":"system requirement","title":"Brake","links":["SYSA-001 allocated_to","verified_by SYSQ-001","SYS-001 -> allocated_to -> SWAR-001"]}
            ```

            ```polypane
            {"id":"SYSA-001","kind":"sys3"}
            ```

            ```polypane
            {"id":"SWAR-001","kind":"Software Architecture"}
            ```

            ```polypane
            {"id":"SYSQ-001","kind":"SYS.5"}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        Assert.Empty(scan.Diagnostics);
        Assert.Equal(
            TraceNodeKind.SystemRequirement,
            Assert.Single(scan.Declarations, item => item.Id == "SYS-001").Kind);
        Assert.Equal(
            TraceNodeKind.SystemArchitecture,
            Assert.Single(scan.Declarations, item => item.Id == "SYSA-001").Kind);
        Assert.Equal(
            TraceNodeKind.SoftwareArchitecture,
            Assert.Single(scan.Declarations, item => item.Id == "SWAR-001").Kind);
        Assert.Equal(
            TraceNodeKind.SystemQualificationTest,
            Assert.Single(scan.Declarations, item => item.Id == "SYSQ-001").Kind);

        var relations = TraceGraphBuilder.Build(scan).Relations;
        Assert.Equal(3, relations.Count);
        Assert.Contains(relations, relation => relation.To == "SYSA-001" && relation.Kind == TraceRelationKind.AllocatedTo);
        Assert.Contains(relations, relation => relation.To == "SYSQ-001" && relation.Kind == TraceRelationKind.VerifiedBy);
        Assert.Contains(relations, relation => relation.To == "SWAR-001" && relation.Kind == TraceRelationKind.AllocatedTo);
    }

    [Fact]
    public async Task Shorthand_link_without_a_relation_is_reported_and_dropped()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","links":["SYSA-001"]}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var declaration = Assert.Single(scan.Declarations);
        Assert.Empty(declaration.Links);
        Assert.Contains(
            scan.Diagnostics,
            diagnostic => diagnostic.Code == TraceDiagnosticCode.UnknownRelationKind);
    }

    [Fact]
    public async Task Object_links_keep_parsing_unchanged()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","links":[{"type":"allocated_to","target":"SYSA-001"}]}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        Assert.Empty(scan.Diagnostics);
        var link = Assert.Single(Assert.Single(scan.Declarations).Links);
        Assert.Equal(TraceRelationKind.AllocatedTo, link.Kind);
        Assert.Equal("SYSA-001", link.Target);
    }

    [Theory]
    [InlineData("code", TraceNodeKind.CodeUnit)]
    [InlineData("unit test", TraceNodeKind.UnitTest)]
    [InlineData("stakeholder", TraceNodeKind.StakeholderRequirement)]
    [InlineData("hwe2", TraceNodeKind.HardwareArchitecture)]
    [InlineData("SWE-4", TraceNodeKind.UnitTest)]
    [InlineData("software_detailed_design", TraceNodeKind.SoftwareDetailedDesign)]
    [InlineData("SoftwareIntegrationTest", TraceNodeKind.SoftwareIntegrationTest)]
    public void Kind_aliases_resolve_to_the_same_enum(string text, TraceNodeKind expected)
    {
        Assert.True(TraceNodeKindLabels.TryParse(text, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("requirement")]
    [InlineData("design")]
    [InlineData("SUP.1")]
    [InlineData("")]
    public void Ambiguous_or_foreign_kind_names_are_rejected(string text) =>
        Assert.False(TraceNodeKindLabels.TryParse(text, out _));
}
