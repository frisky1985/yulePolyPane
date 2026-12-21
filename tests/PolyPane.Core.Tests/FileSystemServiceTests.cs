using PolyPane.Core.Services;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FileSystemServiceTests
{
    [Fact]
    public async Task ListAsync_FiltersHiddenEntriesAndReadsMetadata()
    {
        using var temp = new TempDirectory();
        var visible = temp.WriteFile("visible.txt", "contents");
        temp.WriteFile(".hidden.txt", "secret");
        temp.CreateDirectory(".hidden-directory");
        temp.CreateDirectory("folder");
        var service = new FileSystemService();

        var listing = await service.ListAsync(temp.Root, includeHidden: false);

        Assert.Equal(Path.GetFullPath(temp.Root), listing.Path);
        Assert.Contains(listing.Entries, entry => entry.FullPath == visible && !entry.IsDirectory && entry.Size == 8);
        Assert.Contains(listing.Entries, entry => entry.Name == "folder" && entry.IsDirectory);
        Assert.DoesNotContain(listing.Entries, entry => entry.Name.StartsWith(".", StringComparison.Ordinal));
        Assert.Empty(listing.Warnings);

        var allEntries = await service.ListAsync(temp.Root, includeHidden: true);
        Assert.Contains(allEntries.Entries, entry => entry.Name == ".hidden.txt" && entry.IsHidden);
        Assert.Contains(allEntries.Entries, entry => entry.Name == ".hidden-directory" && entry.IsHidden);
    }

    [Fact]
    public async Task SearchAsync_IsRecursiveCaseInsensitiveAndHonorsMaxResults()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("one/Needle.TXT");
        temp.WriteFile("two/deeper/needle.txt");
        temp.WriteFile("two/other.txt");
        var service = new FileSystemService();

        var matches = await service.SearchAsync(temp.Root, "nEeDlE", includeHidden: false, maxResults: 1);

        Assert.Single(matches);
        Assert.Contains("needle", matches[0].Name, StringComparison.OrdinalIgnoreCase);

        var allMatches = await service.SearchAsync(temp.Root, "NEEDLE", includeHidden: false, maxResults: 10);
        Assert.Equal(2, allMatches.Count);

        var none = await service.SearchAsync(temp.Root, "needle", includeHidden: false, maxResults: 0);
        Assert.Empty(none);
    }

    [Fact]
    public async Task SearchAsync_DoesNotRecurseIntoHiddenDirectoriesOrSymbolicLinks()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("root/.hidden/needle-hidden.txt");
        temp.WriteFile("outside/needle-outside.txt");
        var root = Path.Combine(temp.Root, "root");
        var link = Path.Combine(root, "linked-directory");
        try
        {
            Directory.CreateSymbolicLink(link, Path.Combine(temp.Root, "outside"));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
        {
            return;
        }

        var service = new FileSystemService();
        var matches = await service.SearchAsync(root, "needle", includeHidden: false);

        Assert.Empty(matches);

        var includingHidden = await service.SearchAsync(root, "needle", includeHidden: true);
        Assert.DoesNotContain(includingHidden, entry => entry.FullPath.StartsWith(link + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        Assert.DoesNotContain(includingHidden, entry => entry.Name == "needle-outside.txt");

        var rootedAtLink = await service.SearchAsync(link, "needle", includeHidden: true);
        Assert.Empty(rootedAtLink);
    }

    [Fact]
    public async Task SearchAsync_SupportsCancellation()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("file.txt");
        var service = new FileSystemService();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SearchAsync(temp.Root, "file", includeHidden: false, cancellationToken: cancellation.Token));
    }

    [Fact]
    public void PathHelpers_UseDotNetPathsAndRecognizeFilesAndDirectories()
    {
        using var temp = new TempDirectory();
        var file = temp.WriteFile("folder/file.txt");
        var service = new FileSystemService();

        Assert.Equal(Path.GetFullPath(file), service.GetFullPath(file));
        Assert.Equal(Path.GetFullPath(Path.GetDirectoryName(file)!), service.GetParentPath(file));
        Assert.True(service.Exists(file));
        Assert.True(service.Exists(Path.GetDirectoryName(file)!));
        Assert.False(service.Exists(Path.Combine(temp.Root, "missing")));
    }
}
