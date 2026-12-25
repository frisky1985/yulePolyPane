using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceImportDiffTests
{
    [Fact]
    public async Task Missing_items_are_limited_to_the_kinds_the_import_covers()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake"}
            ```

            ```polypane
            {"id":"SYS-002","kind":"SystemRequirement","title":"Steer"}
            ```

            ```polypane
            {"id":"SWE-001","kind":"SoftwareRequirement","title":"Driver"}
            ```
            """);

        var diff = TraceImportDiffer.Compare(Import(Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake")), graph);

        var change = Assert.Single(diff.Changes);
        Assert.Equal(TraceImportChangeCode.Missing, change.Code);
        Assert.Equal("SYS-002", change.Identifier);
    }

    [Fact]
    public async Task New_items_title_changes_and_kind_changes_are_reported()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake"}
            ```
            """);

        var diff = TraceImportDiffer.Compare(
            Import(
                Item("SYS-001", TraceNodeKind.SystemArchitecture, "Brake system"),
                Item("SYS-009", TraceNodeKind.SystemArchitecture, "New block")),
            graph);

        Assert.Equal(1, diff.Added);
        Assert.Equal(2, diff.Changed);
        Assert.Contains(diff.Changes, change => change.Detail.StartsWith("kind ", StringComparison.Ordinal));
        Assert.Contains(diff.Changes, change => change.Detail.StartsWith("title ", StringComparison.Ordinal));
        Assert.Contains("2 changed", diff.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Link_changes_are_reported_for_link_bearing_kinds()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake","links":["SYSA-001 allocated_to"]}
            ```

            ```polypane
            {"id":"SYS-002","kind":"SystemRequirement","title":"Steer"}
            ```

            ```polypane
            {"id":"SYSA-001","kind":"SystemArchitecture","title":"Chassis"}
            ```
            """);

        var unchanged = TraceImportDiffer.Compare(
            Import(
                Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake", links: [new TraceLinkDeclaration(TraceRelationKind.AllocatedTo, "SYSA-001")]),
                Item("SYS-002", TraceNodeKind.SystemRequirement, "Steer")),
            graph);
        Assert.True(unchanged.IsEmpty);
        Assert.Equal("no differences against the current graph", unchanged.Summary);

        var changed = TraceImportDiffer.Compare(
            Import(
                Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake", links: [new TraceLinkDeclaration(TraceRelationKind.VerifiedBy, "SYSQ-001")]),
                Item("SYS-002", TraceNodeKind.SystemRequirement, "Steer")),
            graph);
        Assert.Equal(1, changed.LinksAdded);
        Assert.Equal(1, changed.LinksRemoved);
    }

    [Fact]
    public async Task An_import_without_any_links_never_reports_link_removals()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake","links":["SYSA-001 allocated_to"]}
            ```

            ```polypane
            {"id":"SYSA-001","kind":"SystemArchitecture","title":"Chassis"}
            ```
            """);

        var diff = TraceImportDiffer.Compare(
            Import(Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake")),
            graph);

        Assert.Equal(0, diff.LinksRemoved);
        Assert.Equal(0, diff.LinksAdded);
        Assert.True(diff.IsEmpty);
    }

    [Fact]
    public async Task Owner_and_status_changes_are_reported()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake","attributes":{"owner":"张伟","status":"approved"}}
            ```
            """);

        var diff = TraceImportDiffer.Compare(
            Import(Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake", "李娜", "in_review")),
            graph);

        Assert.Equal(2, diff.Changed);
        Assert.Contains(diff.Changes, change =>
            change.Detail == "owner '张伟' → '李娜'");
        Assert.Contains(diff.Changes, change =>
            change.Detail == "status 'approved' → 'in_review'");
    }

    [Fact]
    public async Task Verification_and_result_changes_are_reported()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake","attributes":{"verification":"inspection","result":"pass"}}
            ```
            """);

        var diff = TraceImportDiffer.Compare(
            Import(Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake",
                verification: "test", result: "fail")),
            graph);

        Assert.Equal(2, diff.Changed);
        Assert.Contains(diff.Changes, change => change.Detail == "verification 'inspection' → 'test'");
        Assert.Contains(diff.Changes, change => change.Detail == "result 'pass' → 'fail'");
    }

    [Fact]
    public async Task An_import_without_attributes_never_reports_attribute_changes()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake","attributes":{"owner":"张伟","status":"approved"}}
            ```
            """);

        var diff = TraceImportDiffer.Compare(
            Import(Item("SYS-001", TraceNodeKind.SystemRequirement, "Brake")),
            graph);

        Assert.True(diff.IsEmpty);
    }

    [Fact]
    public async Task An_empty_import_reports_nothing()
    {
        using var temp = new TempDirectory();
        var graph = await BuildGraphAsync(temp, """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Brake"}
            ```
            """);

        var diff = TraceImportDiffer.Compare(Import(), graph);

        Assert.True(diff.IsEmpty);
        Assert.Empty(diff.Changes);
    }

    private static async Task<TraceGraph> BuildGraphAsync(TempDirectory temp, string markdown)
    {
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "items.md"), markdown);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        return TraceGraphBuilder.Build(scan);
    }

    private static TraceImportResult Import(params TraceImportItem[] items) => new()
    {
        SourceFileName = "spec.xlsx",
        Markdown = string.Empty,
        Items = items
    };

    private static TraceImportItem Item(
        string id,
        TraceNodeKind kind,
        string title,
        string owner = "",
        string status = "",
        string verification = "",
        string result = "",
        params TraceLinkDeclaration[] links) => new()
    {
        Id = id,
        Kind = kind,
        Title = title,
        Owner = owner,
        Status = status,
        Verification = verification,
        Result = result,
        Links = links
    };
}
