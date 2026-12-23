using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceAttributeEditorTests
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
    public void SetValues_adds_an_attributes_object_and_preserves_the_surrounding_document()
    {
        var updated = TraceAttributeEditor.SetValues(
            Document,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" });

        Assert.Equal(
            "# Doc\n\n```polypane\n{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\",\"attributes\":{\"owner\":\"alice\"}}\n```\n\nBody text.\n",
            updated);
    }

    [Fact]
    public void SetValues_writes_several_attributes_and_updates_existing_ones()
    {
        var once = TraceAttributeEditor.SetValues(
            Document,
            "SYS-001",
            new Dictionary<string, string?>
            {
                [TraceAttributeNames.Owner] = "alice",
                [TraceAttributeNames.Status] = "draft"
            });
        var twice = TraceAttributeEditor.SetValues(
            once,
            "SYS-001",
            new Dictionary<string, string?>
            {
                [TraceAttributeNames.Status] = "approved",
                [TraceAttributeNames.Verification] = "test"
            });

        Assert.Contains("\"attributes\":{\"owner\":\"alice\",\"status\":\"approved\",\"verification\":\"test\"}", twice);
    }

    [Fact]
    public void SetValues_removes_the_object_when_the_last_attribute_is_cleared()
    {
        var added = TraceAttributeEditor.SetValues(
            Document,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" });

        var cleared = TraceAttributeEditor.SetValues(
            added,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "  " });

        Assert.Equal(Document, cleared);
    }

    [Fact]
    public void SetValues_is_idempotent_for_unchanged_values()
    {
        var updated = TraceAttributeEditor.SetValues(
            Document,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" });

        Assert.Equal(updated, TraceAttributeEditor.SetValues(
            updated,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" }));
    }

    [Fact]
    public void SetValues_preserves_windows_line_endings()
    {
        var crlf = Document.Replace("\n", "\r\n", StringComparison.Ordinal);

        var updated = TraceAttributeEditor.SetValues(
            crlf,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" });

        Assert.Contains("\r\n```\r\n\r\nBody text.\r\n", updated);
        Assert.DoesNotContain("\n", updated.Replace("\r\n", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void SetValues_keeps_a_pretty_printed_block_readable()
    {
        var pretty =
            "# Doc\n\n```polypane\n{\n  \"id\": \"SYS-001\",\n  \"kind\": \"SystemRequirement\"\n}\n```\n";

        var updated = TraceAttributeEditor.SetValues(
            pretty,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" });

        Assert.Contains("\"owner\": \"alice\"", updated);
        Assert.Contains("\n  \"kind\": \"SystemRequirement\"", updated);
    }

    [Fact]
    public void SetValues_keeps_non_ascii_values_readable()
    {
        var updated = TraceAttributeEditor.SetValues(
            Document,
            "SYS-001",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "张三" });

        Assert.Contains("\"owner\":\"张三\"", updated);
    }

    [Fact]
    public void SetValues_targets_the_block_with_the_matching_id()
    {
        var document =
            "```polypane\n{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\"}\n```\n" +
            "```polypane\n{\"id\":\"SYS-002\",\"kind\":\"SystemRequirement\"}\n```\n";

        var updated = TraceAttributeEditor.SetValues(
            document,
            "sys-002",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "bob" });

        Assert.Equal(
            "```polypane\n{\"id\":\"SYS-001\",\"kind\":\"SystemRequirement\"}\n```\n" +
            "```polypane\n{\"id\":\"SYS-002\",\"kind\":\"SystemRequirement\",\"attributes\":{\"owner\":\"bob\"}}\n```\n",
            updated);
    }

    [Fact]
    public void SetValues_rejects_an_id_without_a_block()
    {
        Assert.Throws<InvalidOperationException>(() => TraceAttributeEditor.SetValues(
            Document,
            "SYS-404",
            new Dictionary<string, string?> { [TraceAttributeNames.Owner] = "alice" }));
    }
}
