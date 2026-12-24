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

    [Fact]
    public async Task List_returns_the_newest_snapshot_first()
    {
        using var temp = new TempDirectory();
        var path = TraceLinkEditHistory.GetPath(temp.Root);
        foreach (var id in new[] { "first", "second", "third" })
        {
            await TraceLinkEditHistory.AppendAsync(path, new TraceLinkEditSnapshot
            {
                Id = id,
                At = DateTimeOffset.UnixEpoch,
                NodeId = "SWER-001",
                Relation = "verified_by",
                Target = "SWEQ-001",
                BeforeText = id,
                AfterText = id
            });
        }

        var entries = await TraceLinkEditHistory.ListAsync(temp.Root);

        Assert.Equal(new[] { "third", "second", "first" }, entries.Select(entry => entry.Id));
    }

    [Fact]
    public async Task Undo_by_id_restores_the_named_snapshot()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        var before = """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """;
        await File.WriteAllTextAsync(file, before);
        var result = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");
        var snapshot = await TraceLinkEditHistory.AppendAsync(
            TraceLinkEditHistory.GetPath(temp.Root),
            TraceLinkEditSnapshot.From(result, DateTimeOffset.UtcNow));

        var undo = await TraceLinkEditHistory.UndoAsync(temp.Root, snapshot.Id);

        Assert.True(undo.Restored);
        Assert.Equal(before, await File.ReadAllTextAsync(file));
        Assert.Empty(await TraceLinkEditHistory.ListAsync(temp.Root));
    }

    [Fact]
    public async Task Undo_by_id_refuses_an_older_edit_of_the_same_file()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(file, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """);
        var first = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");
        var firstSnapshot = await TraceLinkEditHistory.AppendAsync(
            TraceLinkEditHistory.GetPath(temp.Root),
            TraceLinkEditSnapshot.From(first, DateTimeOffset.UtcNow));
        var second = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWIT-001");
        await TraceLinkEditHistory.AppendAsync(
            TraceLinkEditHistory.GetPath(temp.Root),
            TraceLinkEditSnapshot.From(second, DateTimeOffset.UtcNow));

        var undo = await TraceLinkEditHistory.UndoAsync(temp.Root, firstSnapshot.Id);

        Assert.False(undo.Restored);
        Assert.Contains("newer edit", undo.Message, StringComparison.Ordinal);
        Assert.Contains("SWIT-001", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Undo_by_id_with_an_unknown_snapshot_reports_it()
    {
        using var temp = new TempDirectory();

        var undo = await TraceLinkEditHistory.UndoAsync(temp.Root, "missing");

        Assert.False(undo.Restored);
        Assert.Contains("no longer in the history", undo.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undo_many_restores_every_named_snapshot_across_files()
    {
        using var temp = new TempDirectory();
        var first = Path.Combine(temp.Root, "requirements.md");
        var second = Path.Combine(temp.Root, "tests.md");
        var block = """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """;
        await File.WriteAllTextAsync(first, block);
        await File.WriteAllTextAsync(second, block);
        var firstEdit = await TraceLinkEditor.AddAsync(first, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");
        var secondEdit = await TraceLinkEditor.AddAsync(second, "SWER-001", TraceRelationKind.VerifiedBy, "SWIT-001");
        var path = TraceLinkEditHistory.GetPath(temp.Root);
        await TraceLinkEditHistory.AppendAsync(path, TraceLinkEditSnapshot.From(firstEdit, DateTimeOffset.UtcNow));
        await TraceLinkEditHistory.AppendAsync(path, TraceLinkEditSnapshot.From(secondEdit, DateTimeOffset.UtcNow));
        var ids = (await TraceLinkEditHistory.ListAsync(temp.Root)).Select(entry => entry.Id).ToList();

        var undo = await TraceLinkEditHistory.UndoManyAsync(temp.Root, ids);

        Assert.True(undo.Restored);
        Assert.Contains("Rolled back 2 edit(s)", undo.Message, StringComparison.Ordinal);
        Assert.Equal(block, await File.ReadAllTextAsync(first));
        Assert.Equal(block, await File.ReadAllTextAsync(second));
        Assert.Empty(await TraceLinkEditHistory.ListAsync(temp.Root));
    }

    [Fact]
    public async Task Undo_many_skips_a_stale_snapshot_and_reports_it()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(file, """
            ```polypane
            {"id":"SWER-001","kind":"SoftwareRequirement","links":[]}
            ```
            """);
        var edit = await TraceLinkEditor.AddAsync(file, "SWER-001", TraceRelationKind.VerifiedBy, "SWEQ-001");
        var snapshot = await TraceLinkEditHistory.AppendAsync(
            TraceLinkEditHistory.GetPath(temp.Root),
            TraceLinkEditSnapshot.From(edit, DateTimeOffset.UtcNow));
        await File.AppendAllTextAsync(file, "\nHand written note.\n");

        var undo = await TraceLinkEditHistory.UndoManyAsync(temp.Root, [snapshot.Id]);

        Assert.False(undo.Restored);
        Assert.Contains("changed after that edit", undo.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undo_many_without_ids_reports_nothing_selected()
    {
        using var temp = new TempDirectory();

        var undo = await TraceLinkEditHistory.UndoManyAsync(temp.Root, []);

        Assert.False(undo.Restored);
        Assert.Contains("No snapshots", undo.Message, StringComparison.Ordinal);
    }
}
