using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceTemplateTests
{
    [Fact]
    public async Task Item_template_round_trips_through_the_markdown_scanner()
    {
        using var temp = new TempDirectory();
        var markdown = TraceMarkdownTemplates.RenderItem(new TraceItemTemplateRequest
        {
            Id = "SYSR-042",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Driver braking <safe>",
            Owner = "alice",
            Verification = "test",
            Body = "The system shall apply service braking.\n\nSee [[STKH-001]].",
            Links = [new TraceLinkDeclaration(TraceRelationKind.AllocatedTo, "SYSA-001")]
        });
        temp.WriteFile("requirements/sys.2/SYSR-042.md", markdown);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);

        var item = Assert.Single(scan.Declarations);
        Assert.Equal("SYSR-042", item.Id);
        Assert.Equal(TraceNodeKind.SystemRequirement, item.Kind);
        Assert.Equal("Driver braking <safe>", item.Title);
        Assert.Equal(["SYS.2"], item.Processes);
        Assert.Equal("alice", item.GetAttribute(TraceAttributeNames.Owner));
        Assert.Equal("draft", item.GetAttribute(TraceAttributeNames.Status));
        Assert.Equal("test", item.GetAttribute(TraceAttributeNames.Verification));
        var link = Assert.Single(item.Links);
        Assert.Equal(TraceRelationKind.AllocatedTo, link.Kind);
        Assert.Equal("SYSA-001", link.Target);
        Assert.Contains("The system shall apply service braking.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Document_template_round_trips_through_the_document_scanner()
    {
        using var temp = new TempDirectory();
        var markdown = TraceMarkdownTemplates.RenderDocument(new TraceDocumentTemplateRequest
        {
            Id = "DOC-SRS",
            Title = "Software requirements specification",
            Owner = "alice",
            Links = ["SYSR-042"]
        });
        temp.WriteFile("documents/DOC-SRS.md", markdown);

        var scan = await new SupDocumentScanner().ScanAsync(temp.Root);

        var document = Assert.Single(scan.Documents);
        Assert.Equal("DOC-SRS", document.Id);
        Assert.Equal("Software requirements specification", document.Title);
        Assert.Equal("0.1.0", document.Version);
        Assert.Equal(SupDocumentStatus.Draft, document.Status);
        Assert.Equal("alice", document.Owner);
        Assert.Equal("SYSR-042", Assert.Single(document.Links));
        Assert.Contains("## Review record", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writer_uses_default_paths_and_appends_without_replacing_existing_prose()
    {
        using var temp = new TempDirectory();
        var writer = new TraceTemplateWriter(temp.Root);
        var first = await writer.CreateItemAsync(new TraceItemTemplateRequest
        {
            Id = "SYSR-042",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "First requirement",
            Body = "First body."
        });
        var second = await writer.CreateItemAsync(new TraceItemTemplateRequest
        {
            Id = "SYSR-043",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Second requirement",
            Body = "Second body.",
            RelativePath = first.Path
        });

        Assert.False(first.Appended);
        Assert.True(second.Appended);
        Assert.Equal(first.Path, second.Path);
        Assert.EndsWith("requirements/sys.2/SYSR-042.md", first.Path.Replace('\\', '/'), StringComparison.Ordinal);
        var markdown = await File.ReadAllTextAsync(first.Path);
        Assert.Contains("First body.", markdown, StringComparison.Ordinal);
        Assert.Contains("Second body.", markdown, StringComparison.Ordinal);
        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        Assert.Equal(2, scan.Declarations.Count);
    }

    [Fact]
    public async Task Writer_rejects_a_duplicate_id_without_changing_the_source()
    {
        using var temp = new TempDirectory();
        var writer = new TraceTemplateWriter(temp.Root);
        var created = await writer.CreateItemAsync(new TraceItemTemplateRequest
        {
            Id = "SYSR-042",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Original",
            Body = "Do not overwrite."
        });
        var before = await File.ReadAllTextAsync(created.Path);

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CreateItemAsync(new TraceItemTemplateRequest
        {
            Id = "sysr-042",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Duplicate"
        }));

        Assert.Equal(before, await File.ReadAllTextAsync(created.Path));
    }

    [Fact]
    public async Task Writer_rejects_unsafe_paths_and_missing_required_fields()
    {
        using var temp = new TempDirectory();
        var writer = new TraceTemplateWriter(temp.Root);

        await Assert.ThrowsAsync<ArgumentException>(() => writer.CreateDocumentAsync(new TraceDocumentTemplateRequest
        {
            Id = "DOC-ESC",
            Title = "Escape",
            RelativePath = "../outside.md"
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.CreateItemAsync(new TraceItemTemplateRequest
        {
            Id = "SYSR-042",
            Kind = TraceNodeKind.SystemRequirement,
            Title = " "
        }));

        Assert.False(File.Exists(Path.Combine(temp.Root, "..", "outside.md")));
    }

    [Fact]
    public async Task Document_writer_creates_a_loadable_markdown_file()
    {
        using var temp = new TempDirectory();
        var result = await new TraceTemplateWriter(temp.Root).CreateDocumentAsync(new TraceDocumentTemplateRequest
        {
            Id = "DOC-REVIEW",
            Title = "Review checklist"
        });

        Assert.EndsWith("documents/DOC-REVIEW.md", result.Path.Replace('\\', '/'), StringComparison.Ordinal);
        var scan = await new SupDocumentScanner().ScanAsync(temp.Root);
        Assert.Equal("DOC-REVIEW", Assert.Single(scan.Documents).Id);
    }

    [Fact]
    public void A_typed_name_keeps_the_module_folder_and_only_replaces_the_file_name()
    {
        var generated = "documents/sys.1/DOC-SYS1-001.md";

        // A typed .txt is normalized: everything PolyPane manages is Markdown, and a .txt would be
        // written and then never scanned.
        Assert.Equal("documents/sys.1/my-notes.md", TraceMarkdownTemplates.KeepFolder(generated, "my-notes.txt"));
        Assert.Equal("documents/sys.1/my-notes.md", TraceMarkdownTemplates.KeepFolder(generated, "my-notes"));
        Assert.Equal("documents/sys.1/other.md", TraceMarkdownTemplates.KeepFolder(generated, "elsewhere/deeper/other.md"));
        Assert.Equal(generated, TraceMarkdownTemplates.KeepFolder(generated, "  "));
    }

    [Fact]
    public void Document_defaults_into_the_module_folder_when_a_process_is_set()
    {
        var path = TraceMarkdownTemplates.DefaultDocumentPath(new TraceDocumentTemplateRequest
        {
            Id = "DOC-SYS1-001",
            Title = "Review record",
            Process = "SYS.1"
        });

        Assert.Equal("documents/sys.1/DOC-SYS1-001.md", path);
    }

    [Fact]
    public void An_unknown_document_process_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => TraceMarkdownTemplates.DefaultDocumentPath(
            new TraceDocumentTemplateRequest
            {
                Id = "DOC-UNKNOWN",
                Title = "Review record",
                Process = "SYS.99"
            }));
    }
}
