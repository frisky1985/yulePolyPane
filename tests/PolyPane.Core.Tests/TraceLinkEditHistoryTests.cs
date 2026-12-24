using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceLinkEditHistoryTests
{
    [Fact]
    public async Task Undo_restores_the_text_from_before_the_edit()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        var before = """
            # Requirements

            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """;
        await File.WriteAllTextAsync(file, before);
        var result = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");
        var path = TraceLinkEditHistory.GetPath(temp.Root);
        await TraceLinkEditHistory.AppendAsync(path, TraceLinkEditSnapshot.From(result, DateTimeOffset.UtcNow));

        var undo = await TraceLinkEditHistory.UndoLastAsync(temp.Root);

        Assert.True(undo.Restored);
        Assert.Equal(before, await File.ReadAllTextAsync(file));
        Assert.Empty(await TraceLinkEditHistory.LoadAsync(path));
        Assert.False(await TraceLinkEditHistory.CanUndoAsync(temp.Root));
    }

    [Fact]
    public async Task Undo_refuses_to_overwrite_an_edit_made_after_the_snapshot()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(file, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """);
        var result = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");
        await TraceLinkEditHistory.AppendAsync(
            TraceLinkEditHistory.GetPath(temp.Root),
            TraceLinkEditSnapshot.From(result, DateTimeOffset.UtcNow));
        await File.AppendAllTextAsync(file, "\nHand written note.\n");

        var undo = await TraceLinkEditHistory.UndoLastAsync(temp.Root);

        Assert.False(undo.Restored);
        Assert.Contains("changed after that edit", undo.Message, StringComparison.Ordinal);
        Assert.Contains("Hand written note.", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Undo_without_history_reports_nothing_to_do()
    {
        using var temp = new TempDirectory();

        var undo = await TraceLinkEditHistory.UndoLastAsync(temp.Root);

        Assert.False(undo.Restored);
        Assert.Contains("no link edit", undo.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_newest_twenty_snapshots_are_kept()
    {
        using var temp = new TempDirectory();
        var path = TraceLinkEditHistory.GetPath(temp.Root);

        for (var index = 0; index < TraceLinkEditHistory.MaxEntries + 5; index++)
        {
            await TraceLinkEditHistory.AppendAsync(path, new TraceLinkEditSnapshot
            {
                Id = index.ToString(),
                At = DateTimeOffset.UnixEpoch.AddMinutes(index),
                NodeId = $"SWER-{index:000}",
                Relation = "verified_by",
                Target = "SWEQ-001",
                BeforeText = "before",
                AfterText = "after"
            });
        }

        var entries = await TraceLinkEditHistory.LoadAsync(path);

        Assert.Equal(TraceLinkEditHistory.MaxEntries, entries.Count);
        Assert.Equal(
            (TraceLinkEditHistory.MaxEntries + 4).ToString(),
            entries[^1].Id);
    }
}
