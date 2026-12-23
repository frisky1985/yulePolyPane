using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class DemoTraceProjectTests
{
    [Fact]
    public async Task DemoFiles_ProduceACompleteTraceGraphWithoutGaps()
    {
        using var temp = new TempDirectory();
        var directory = temp.CreateDirectory(DemoTraceProject.FolderName);
        foreach (var file in DemoTraceProject.CreateFiles())
        {
            await File.WriteAllTextAsync(Path.Combine(directory, file.Key), file.Value);
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(directory);
        var graph = TraceGraphBuilder.Build(scan);

        Assert.Equal(12, graph.Nodes.Count);
        Assert.Equal(12, graph.Relations.Count);
        Assert.DoesNotContain(graph.Diagnostics, diagnostic => diagnostic.Severity == TraceDiagnosticSeverity.Error);
        Assert.DoesNotContain(graph.Diagnostics, diagnostic => diagnostic.Code is
            TraceDiagnosticCode.MissingAllocation or
            TraceDiagnosticCode.MissingImplementation or
            TraceDiagnosticCode.MissingVerification or
            TraceDiagnosticCode.IsolatedNode);

        foreach (var process in new[] { "SYS.1", "SYS.2", "SYS.3", "SYS.4", "SYS.5", "SWE.1", "SWE.2", "SWE.3", "SWE.4", "SWE.5", "SWE.6" })
        {
            Assert.Contains(graph.Nodes, node => node.Processes.Contains(process, StringComparer.Ordinal));
        }

        Assert.Contains(graph.GetDirectDownstream("STKH-001"), path => path.End.Id == "SYSR-001");
        Assert.Contains(graph.GetDirectDownstream("CODE-001"), path => path.End.Id == "UT-001");
    }
}
