using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceLinkEditorTests
{
    [Fact]
    public async Task Adding_a_link_only_rewrites_the_matching_block()
    {
        using var temp = new TempDirectory();
        var file = await WriteFileAsync(temp, """
            # Requirements

            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","processes":["SWE.1"],"links":[]}
            ```

            ```polypane
            {"id":"SWER-002","kind":"SoftwareRequirement","processes":["SWE.1"],"links":[]}
            ```
            """);

        var result = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");

        Assert.True(result.Changed);
        var text = await File.ReadAllTextAsync(file);
        Assert.Contains(
            "{\"id\":\"SWER-001\",\"kind\":\"SoftwareRequirement\",\"processes\":[\"SWE.1\"],\"links\":[{\"type\":\"verified_by\",\"target\":\"SWEQ-001\"}]}",
            text);
        Assert.Contains(
            "{\"id\":\"SWER-002\",\"kind\":\"SoftwareRequirement\",\"processes\":[\"SWE.1\"],\"links\":[]}",
            text);
        Assert.Contains("# Requirements", text);
    }

    [Fact]
    public async Task Adding_the_same_link_twice_reports_no_change()
    {
        using var temp = new TempDirectory();
        var file = await WriteFileAsync(temp, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[{"type":"verified_by","target":"SWEQ-001"}]}
            ```
            """);
        var before = await File.ReadAllTextAsync(file);

        var result = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");

        Assert.False(result.Changed);
        Assert.Equal(before, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Removing_a_link_keeps_the_other_links()
    {
        using var temp = new TempDirectory();
        var file = await WriteFileAsync(temp, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[{"type":"implements","target":"CODE-001"},{"type":"verified_by","target":"SWEQ-001"}]}
            ```
            """);

        var result = await TraceLinkEditor.RemoveAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");

        Assert.True(result.Changed);
        var text = await File.ReadAllTextAsync(file);
        Assert.Contains(
            "{\"id\":\"SWER-001\",\"kind\":\"SoftwareRequirement\",\"links\":[{\"type\":\"implements\",\"target\":\"CODE-001\"}]}",
            text);
        Assert.DoesNotContain("SWEQ-001", text);
    }

    [Fact]
    public async Task Removing_a_link_that_does_not_exist_reports_no_change()
    {
        using var temp = new TempDirectory();
        var file = await WriteFileAsync(temp, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """);

        var result = await TraceLinkEditor.RemoveAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");

        Assert.False(result.Changed);
    }

    [Fact]
    public async Task An_unknown_id_is_rejected_without_touching_the_file()
    {
        using var temp = new TempDirectory();
        var file = await WriteFileAsync(temp, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """);
        var before = await File.ReadAllTextAsync(file);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TraceLinkEditor.AddAsync(file, "SWER-999", TraceRelationKind.VerifiedBy, "SWEQ-001"));

        Assert.Contains("SWER-999", exception.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Windows_line_endings_are_preserved_and_a_multi_line_block_is_collapsed()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        var original = "# Requirements\r\n\r\n```polypane\r\n{\r\n  \"id\": \"SWER-001\",\r\n  \"kind\": \"SoftwareRequirement\",\r\n  \"links\": []\r\n}\r\n```\r\n";
        await File.WriteAllTextAsync(file, original);

        var result = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");

        Assert.True(result.Changed);
        var text = await File.ReadAllTextAsync(file);
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        Assert.Contains("\"target\":\"SWEQ-001\"", text);
        Assert.EndsWith("```\r\n", text);
    }

    [Fact]
    public async Task The_edited_block_is_readable_by_the_scanner()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(file, """
            # Requirements

            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","processes":["SWE.1"],"links":[{"type":"implements","target":"CODE-001"}]}
            ```

            ```polypane
            {"id":"UNIT-001","kind":"UnitTest","processes":["SWE.4"],"links":[]}
            ```
            """);

        await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "UNIT-001");
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var declaration = Assert.Single(scan.Declarations, item => item.Id == "SWER-001");
        Assert.Contains(declaration.Links,
            link => link.Kind == TraceRelationKind.VerifiedBy && link.Target == "UNIT-001");
        Assert.Contains(declaration.Links,
            link => link.Kind == TraceRelationKind.Implements && link.Target == "CODE-001");
        Assert.Empty(scan.Diagnostics);
    }

    private static async Task<string> WriteFileAsync(TempDirectory temp, string content)
    {
        var file = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(file, content);
        return file;
    }
}
