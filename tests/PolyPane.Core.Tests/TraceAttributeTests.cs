using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceAttributeTests
{
    [Fact]
    public async Task Scanner_reads_owner_status_and_verification_into_the_node()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            # Braking requirement

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","processes":["SYS.2"],"attributes":{"owner":"alice","status":"approved","verification":"test"}}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var declaration = Assert.Single(scan.Declarations);
        Assert.Equal("alice", declaration.GetAttribute(TraceAttributeNames.Owner));
        Assert.Equal("approved", declaration.GetAttribute(TraceAttributeNames.Status));
        Assert.Equal("test", declaration.GetAttribute(TraceAttributeNames.Verification));
        Assert.Empty(scan.Diagnostics);

        var node = Assert.Single(TraceGraphBuilder.Build(scan).Nodes);
        Assert.Equal("alice", node.GetAttribute("OWNER"));
        Assert.Equal("approved", node.GetAttribute("Status"));
    }

    [Fact]
    public async Task Scanner_warns_about_unknown_enum_values_but_keeps_them()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","attributes":{"status":"shipped","verification":"review"}}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var declaration = Assert.Single(scan.Declarations);
        Assert.Equal("shipped", declaration.GetAttribute(TraceAttributeNames.Status));
        Assert.Equal("review", declaration.GetAttribute(TraceAttributeNames.Verification));
        Assert.Equal(2, scan.Diagnostics.Count(diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue));
        Assert.All(
            scan.Diagnostics.Where(diagnostic => diagnostic.Code == TraceDiagnosticCode.InvalidAttributeValue),
            diagnostic => Assert.Equal(TraceDiagnosticSeverity.Warning, diagnostic.Severity));
    }

    [Fact]
    public async Task Scanner_keeps_unknown_attributes_and_converts_scalars_to_text()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","attributes":{"priority":3,"blocking":true,"owner":"alice"}}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var declaration = Assert.Single(scan.Declarations);
        Assert.Equal("3", declaration.GetAttribute("priority"));
        Assert.Equal("true", declaration.GetAttribute("blocking"));
        Assert.Equal(3, declaration.Attributes.Count);
        Assert.Empty(scan.Diagnostics);
    }

    [Fact]
    public async Task Scanner_treats_a_missing_attributes_object_as_empty()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), """
            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement"}
            ```
            """);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        Assert.Empty(Assert.Single(scan.Declarations).Attributes);
        Assert.Empty(scan.Diagnostics);
    }
}
