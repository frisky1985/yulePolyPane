using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceImportPatchTests
{
    private const string Source = """
        # Requirements

        ```polypane
        {"id":"SYS-001","kind":"SystemRequirement","title":"Brake","processes":["SYS.2"],"attributes":{"owner":"张伟","status":"approved"},"links":[]}
        ```

        ```polypane
        {"id":"SYS-002","kind":"SystemRequirement","title":"Steer","processes":["SYS.2"],"attributes":{"status":"draft"},"links":[]}
        ```

        ```polypane
        {"id":"SYSA-001","kind":"SystemArchitecture","title":"Chassis"}
        ```
        """;

    [Fact]
    public async Task Apply_appends_new_items_and_rewrites_existing_blocks()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "project");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "requirements.md"), Source);
        var graph = await ScanAsync(root);

        var import = Import(
            Item("SYS-001", "Brake force", "李娜", "in_review", "test", "fail",
                new TraceLinkDeclaration(TraceRelationKind.AllocatedTo, "SYSA-001")),
            Item("SYS-003", "Parking brake"));
        var plan = TraceImportPatcher.Plan(import, graph, root, "imports/spec.md");

        Assert.Equal(1, plan.Appended);
        Assert.Equal(1, plan.Rewritten);
        Assert.Contains("SYS-003", plan.AppendMarkdown, StringComparison.Ordinal);

        var result = await TraceImportPatcher.ApplyAsync(plan);

        Assert.True(result.Changed);
        Assert.Equal(1, result.Appended);
        Assert.Equal(1, result.Rewritten);
        Assert.Empty(result.Skipped);
        var appended = await File.ReadAllTextAsync(Path.Combine(root, "imports", "spec.md"));
        Assert.Contains("```polypane", appended, StringComparison.Ordinal);
        Assert.Contains("\"SYS-003\"", appended, StringComparison.Ordinal);

        var rewritten = await File.ReadAllTextAsync(Path.Combine(root, "requirements.md"));
        Assert.Contains("\"title\":\"Brake force\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"owner\":\"李娜\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"in_review\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"verification\":\"test\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"result\":\"fail\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("allocated_to", rewritten, StringComparison.Ordinal);

        var rescan = await ScanAsync(root);
        Assert.True(rescan.TryGetNode("SYS-001", out var node));
        Assert.Equal("Brake force", node.Title);
        Assert.Contains(rescan.Relations, relation =>
            relation.From == "SYS-001" && relation.To == "SYSA-001" && relation.Kind == TraceRelationKind.AllocatedTo);
        Assert.True(rescan.TryGetNode("SYS-003", out _));
    }

    [Fact]
    public async Task Missing_items_are_left_in_the_markdown_untouched()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "project");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "requirements.md"), Source);
        var graph = await ScanAsync(root);

        var plan = TraceImportPatcher.Plan(
            Import(Item("SYS-001", "Brake force")),
            graph,
            root,
            "imports/spec.md");
        await TraceImportPatcher.ApplyAsync(plan);

        var text = await File.ReadAllTextAsync(Path.Combine(root, "requirements.md"));
        Assert.Contains("\"SYS-002\"", text, StringComparison.Ordinal);
        Assert.Contains("\"SYSA-001\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_skips_a_declaration_that_disappeared_from_the_file()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "project");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "requirements.md");
        await File.WriteAllTextAsync(path, Source);
        var graph = await ScanAsync(root);

        var plan = TraceImportPatcher.Plan(
            Import(Item("SYS-001", "Brake force")),
            graph,
            root,
            "imports/spec.md");
        await File.WriteAllTextAsync(path, """
            ```polypane
            {"id":"SYS-002","kind":"SystemRequirement","title":"Steer"}
            ```
            """);

        var result = await TraceImportPatcher.ApplyAsync(plan);

        Assert.False(result.Changed);
        var skipped = Assert.Single(result.Skipped);
        Assert.Contains("SYS-001", skipped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_is_empty_once_the_markdown_matches_the_file()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Root, "project");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "requirements.md"), Source);
        var graph = await ScanAsync(root);
        var import = Import(Item("SYS-001", "Brake force"));

        await TraceImportPatcher.ApplyAsync(TraceImportPatcher.Plan(import, graph, root, "imports/spec.md"));
        var rescan = await ScanAsync(root);

        Assert.True(TraceImportPatcher.Plan(import, rescan, root, "imports/spec.md").IsEmpty);
    }

    private static async Task<TraceGraph> ScanAsync(string root)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(root);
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
        string title,
        string owner = "",
        string status = "",
        string verification = "",
        string result = "",
        params TraceLinkDeclaration[] links) => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = title,
        Owner = owner,
        Status = status,
        Verification = verification,
        Result = result,
        Links = links
    };
}
