using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceSavedViewTests
{
    [Fact]
    public async Task Views_round_trip_with_filters_and_sort()
    {
        using var temp = new TempDirectory();
        var store = new TraceSavedViewStore(temp.Root);
        await store.SaveAsync(
        [
            new TraceSavedView
            {
                Name = "Open gaps",
                Search = "brake",
                Kind = TraceNodeKind.SystemRequirement,
                Process = "SYS.2",
                Column = TraceTableColumn.Title,
                Descending = true
            },
            new TraceSavedView { Name = "All items" }
        ]);

        var views = await store.LoadAsync();

        Assert.Equal(2, views.Count);
        Assert.Equal("All items", views[0].Name);
        var gaps = views[1];
        Assert.Equal("Open gaps", gaps.Name);
        Assert.Equal("brake", gaps.Search);
        Assert.Equal(TraceNodeKind.SystemRequirement, gaps.Kind);
        Assert.Equal("SYS.2", gaps.Process);
        Assert.Equal(TraceTableColumn.Title, gaps.Column);
        Assert.True(gaps.Descending);
        Assert.Equal(TraceTableColumn.Id, views[0].Column);
    }

    [Fact]
    public async Task Duplicate_names_are_rejected_case_insensitively()
    {
        using var temp = new TempDirectory();
        var store = new TraceSavedViewStore(temp.Root);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(
        [
            new TraceSavedView { Name = "Gaps" },
            new TraceSavedView { Name = "gaps" }
        ]));
    }

    [Fact]
    public async Task Invalid_json_and_unknown_fields_are_rejected()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".polypane/trace/views.json", "{ not json");
        var store = new TraceSavedViewStore(temp.Root);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());

        temp.WriteFile(".polypane/trace/views.json", """[{"name":"A","unknown":1}]""");
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        Assert.Contains("unknown", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_kind_and_process_are_rejected()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".polypane/trace/views.json", """[{"name":"A","kind":"NotAKind"}]""");
        var store = new TraceSavedViewStore(temp.Root);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());

        temp.WriteFile(".polypane/trace/views.json", """[{"name":"A","process":"NOPE"}]""");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
    }

    [Fact]
    public async Task Saving_an_empty_list_removes_the_file_and_missing_file_loads_empty()
    {
        using var temp = new TempDirectory();
        var store = new TraceSavedViewStore(temp.Root);
        Assert.Empty(await store.LoadAsync());

        await store.SaveAsync([new TraceSavedView { Name = "A" }]);
        Assert.True(File.Exists(store.FilePath));

        await store.SaveAsync([]);
        Assert.False(File.Exists(store.FilePath));
        Assert.Empty(await store.LoadAsync());
    }
}
