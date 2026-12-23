using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceInlineReferenceEditorTests
{
    private const string Document =
        "# Doc\n" +
        "\n" +
        "```polypane\n" +
        "{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\"}\n" +
        "```\n" +
        "\n" +
        "Body text.\n";

    [Fact]
    public void Add_inserts_a_related_line_after_the_owning_block()
    {
        var updated = TraceInlineReferenceEditor.Add(Document, 3, "SYS-002");

        Assert.Equal(
            "# Doc\n\n```polypane\n{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\"}\n```\n\nRelated: [[SYS-002]]\n\nBody text.\n",
            updated);
    }

    [Fact]
    public void Add_appends_to_the_existing_related_line()
    {
        var once = TraceInlineReferenceEditor.Add(Document, 3, "SYS-002");
        var twice = TraceInlineReferenceEditor.Add(once, 3, "SYS-003");

        Assert.Contains("Related: [[SYS-002]], [[SYS-003]]", twice, StringComparison.Ordinal);
        Assert.Equal(once.Replace("[[SYS-002]]", "[[SYS-002]], [[SYS-003]]", StringComparison.Ordinal), twice);
    }

    [Fact]
    public void Add_is_idempotent_for_the_same_target()
    {
        var once = TraceInlineReferenceEditor.Add(Document, 3, "SYS-002");

        Assert.Equal(once, TraceInlineReferenceEditor.Add(once, 3, "SYS-002"));
    }

    [Fact]
    public void Add_without_an_owning_block_appends_to_the_end_of_the_document()
    {
        var updated = TraceInlineReferenceEditor.Add(Document, 0, "SYS-002");

        Assert.Equal(Document + "\nRelated: [[SYS-002]]\n", updated);
    }

    [Fact]
    public void Add_normalizes_the_target_id()
    {
        var updated = TraceInlineReferenceEditor.Add(Document, 3, "  sys-002  ");

        Assert.Contains("[[sys-002]]", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_preserves_windows_line_endings()
    {
        var crlf = Document.Replace("\n", "\r\n", StringComparison.Ordinal);

        var updated = TraceInlineReferenceEditor.Add(crlf, 3, "SYS-002");

        Assert.Contains("\r\nRelated: [[SYS-002]]\r\n", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", updated.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_drops_the_related_line_when_it_holds_a_single_reference()
    {
        var added = TraceInlineReferenceEditor.Add(Document, 3, "SYS-002");
        var reference = Reference("SYS-002", line: 7);

        Assert.Equal(Document, TraceInlineReferenceEditor.Remove(added, reference));
    }

    [Fact]
    public void Remove_keeps_the_other_references_in_the_related_line()
    {
        var added = TraceInlineReferenceEditor.Add(
            TraceInlineReferenceEditor.Add(Document, 3, "SYS-002"), 3, "SYS-003");
        var single = TraceInlineReferenceEditor.Add(Document, 3, "SYS-002");

        var removed = TraceInlineReferenceEditor.Remove(added, Reference("SYS-003", line: 7));

        Assert.Equal(single, removed);
    }

    [Fact]
    public void Remove_strips_a_reference_from_prose_without_leaving_a_gap()
    {
        var document =
            "# Doc\n\n```polypane\n{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\"}\n```\n\n" +
            "Body text sees [[SYS-002]] here.\n";

        var removed = TraceInlineReferenceEditor.Remove(document, Reference("SYS-002", line: 7));

        Assert.Equal(
            "# Doc\n\n```polypane\n{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\"}\n```\n\n" +
            "Body text sees here.\n",
            removed);
    }

    [Fact]
    public void Remove_ignores_a_reference_that_is_no_longer_there()
    {
        Assert.Equal(Document, TraceInlineReferenceEditor.Remove(Document, Reference("SYS-002", line: 7)));
    }

    [Fact]
    public void Add_rejects_a_blank_target()
    {
        Assert.Throws<ArgumentException>(() => TraceInlineReferenceEditor.Add(Document, 3, "  "));
    }

    private static TraceInlineReference Reference(string target, int line) => new()
    {
        TargetId = target,
        OwnerId = "SYS-001",
        RawText = $"[[{target}]]",
        Source = new TraceSourceLocation("/tmp/doc.md", line)
    };
}
