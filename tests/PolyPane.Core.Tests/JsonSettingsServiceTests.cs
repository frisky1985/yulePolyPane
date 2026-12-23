using System.Text.Json;
using PolyPane.Core.Models;
using PolyPane.Core.Services;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class JsonSettingsServiceTests
{
    [Fact]
    public async Task LoadAsync_CreatesDirectoryAndReturnsDefaultsWhenFileIsMissing()
    {
        using var temp = new TempDirectory();
        var directory = Path.Combine(temp.Root, "nested", "settings");
        var service = new JsonSettingsService(directory);

        var settings = await service.LoadAsync();

        Assert.True(Directory.Exists(directory));
        Assert.Equal(Path.GetFullPath(directory), service.SettingsDirectory);
        Assert.Equal(4, settings.Layout);
        Assert.Equal("System", settings.Theme);
        Assert.True(settings.ConfirmDelete);
        Assert.False(settings.ProcessView);
        Assert.Equal(0.5, settings.TwoPaneColumnRatio);
        Assert.Equal(0.5, settings.FourPaneColumnRatio);
        Assert.Equal(0.5, settings.FourPaneRowRatio);
        Assert.Empty(settings.Favorites);
    }

    [Fact]
    public async Task SaveAsync_RoundTripsSettingsAndLeavesNoTemporaryFiles()
    {
        using var temp = new TempDirectory();
        var directory = Path.Combine(temp.Root, "settings");
        var service = new JsonSettingsService(directory);
        var expected = new AppSettings
        {
            Layout = 2,
            Theme = "Light",
            ShowHidden = true,
            ConfirmDelete = false,
            ProcessView = true,
            TwoPaneColumnRatio = 0.35,
            FourPaneColumnRatio = 0.55,
            FourPaneRowRatio = 0.65,
            Favorites = [new FavoriteItem("Example", "/tmp/example")],
            Panes = [new PaneSettings { SelectedTabIndex = 1, Tabs = [new TabSettings { Path = "/tmp" }] }]
        };

        await service.SaveAsync(expected);
        var actual = await service.LoadAsync();

        Assert.Equal(2, actual.Layout);
        Assert.Equal("Light", actual.Theme);
        Assert.True(actual.ShowHidden);
        Assert.False(actual.ConfirmDelete);
        Assert.True(actual.ProcessView);
        Assert.Equal(0.35, actual.TwoPaneColumnRatio);
        Assert.Equal(0.55, actual.FourPaneColumnRatio);
        Assert.Equal(0.65, actual.FourPaneRowRatio);
        Assert.Equal(expected.Favorites, actual.Favorites);
        Assert.Equal(1, Assert.Single(actual.Panes).SelectedTabIndex);
        Assert.Equal("/tmp", Assert.Single(actual.Panes[0].Tabs).Path);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "settings.json")));
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
    }

    [Fact]
    public async Task LoadAsync_PreservesCorruptJsonAndReturnsDefaults()
    {
        using var temp = new TempDirectory();
        var service = new JsonSettingsService(temp.Root);
        var settingsPath = Path.Combine(temp.Root, "settings.json");
        const string corruptJson = "{ this is not valid json";
        await File.WriteAllTextAsync(settingsPath, corruptJson);

        var settings = await service.LoadAsync();

        Assert.Equal(4, settings.Layout);
        Assert.False(File.Exists(settingsPath));
        var backup = Assert.Single(Directory.GetFiles(temp.Root, "settings.json.corrupt-*"));
        Assert.Equal(corruptJson, await File.ReadAllTextAsync(backup));

        var next = await service.LoadAsync();
        Assert.Equal("System", next.Theme);
    }

    [Fact]
    public async Task SaveAsync_ReplacesAnExistingFileWithCompleteJson()
    {
        using var temp = new TempDirectory();
        var service = new JsonSettingsService(temp.Root);
        var settingsPath = Path.Combine(temp.Root, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{\"Theme\":\"Old\",\"Layout\":1}");

        await service.SaveAsync(new AppSettings { Theme = "New", Layout = 9 });

        var json = await File.ReadAllTextAsync(settingsPath);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("New", document.RootElement.GetProperty("Theme").GetString());
        Assert.Equal(9, document.RootElement.GetProperty("Layout").GetInt32());
        Assert.Single(Directory.GetFiles(temp.Root, "settings.json"));
        Assert.Empty(Directory.GetFiles(temp.Root, "settings.json.*.tmp"));
    }
}
