using PolyPane.Core.Models;
using PolyPane.Core.Services;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FileOperationServiceTests
{
    private static FileOperationService CreateService(ITrashService? trash = null) =>
        new(new FileSystemService(), trash ?? new UnusedTrashService());

    [Fact]
    public async Task CopyAsync_CopiesFileAndReportsProgress()
    {
        using var temp = new TempDirectory();
        var source = temp.WriteFile("source/file.txt", "new contents");
        var destinationDirectory = temp.CreateDirectory("destination");
        var progress = new ListProgress();
        var service = CreateService();

        var result = await service.CopyAsync([source], destinationDirectory, progress: progress);

        var destination = Path.Combine(destinationDirectory, "file.txt");
        Assert.True(result.Success);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal("new contents", await File.ReadAllTextAsync(destination));
        Assert.Equal("new contents", await File.ReadAllTextAsync(source));
        Assert.True(result.IsUndoable);
        Assert.NotEmpty(progress.Values);
        Assert.Equal(1, progress.Values[^1].ProcessedItems);
    }

    [Fact]
    public async Task CopyAsync_CopiesDirectoriesRecursively_AndUndoRedoRestoresTheCopy()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("source/folder");
        temp.WriteFile("source/folder/nested/data.txt", "data");
        var destinationDirectory = temp.CreateDirectory("destination");
        var service = CreateService();

        var result = await service.CopyAsync([source], destinationDirectory);
        var copied = Path.Combine(destinationDirectory, "folder");

        Assert.True(result.Success);
        Assert.Equal("data", await File.ReadAllTextAsync(Path.Combine(copied, "nested", "data.txt")));

        var undo = await service.UndoAsync();
        Assert.True(undo.Success);
        Assert.False(Directory.Exists(copied));
        Assert.True(Directory.Exists(source));
        Assert.True(service.CanRedo);
        Assert.NotNull(service.RedoDescription);

        var redo = await service.RedoAsync();
        Assert.True(redo.Success);
        Assert.Equal("data", await File.ReadAllTextAsync(Path.Combine(copied, "nested", "data.txt")));
        Assert.True(service.CanUndo);
    }

    [Fact]
    public async Task CopyAsync_SkipsSymbolicLinksAndCollectsAnError()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("source/folder");
        temp.WriteFile("source/folder/regular.txt", "regular");
        var outside = temp.WriteFile("outside.txt", "outside");
        var link = Path.Combine(source, "link.txt");
        try
        {
            File.CreateSymbolicLink(link, outside);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
        {
            return;
        }

        var destinationDirectory = temp.CreateDirectory("destination");
        var service = CreateService();
        var result = await service.CopyAsync([source], destinationDirectory);

        Assert.Contains(result.Errors, error => error.Path == link);
        Assert.True(File.Exists(Path.Combine(destinationDirectory, "folder", "regular.txt")));
        Assert.False(File.Exists(Path.Combine(destinationDirectory, "folder", "link.txt")));
        Assert.Equal("outside", await File.ReadAllTextAsync(outside));
    }

    [Fact]
    public async Task CopyAsync_DefaultConflictSkipsWithoutChangingEitherFile()
    {
        using var temp = new TempDirectory();
        var source = temp.WriteFile("source/file.txt", "new");
        var destinationDirectory = temp.CreateDirectory("destination");
        var destination = temp.WriteFile("destination/file.txt", "old");
        var service = CreateService();

        var result = await service.CopyAsync([source], destinationDirectory);

        Assert.Equal(1, result.Skipped);
        Assert.Equal("old", await File.ReadAllTextAsync(destination));
        Assert.Equal("new", await File.ReadAllTextAsync(source));
        Assert.False(result.IsUndoable);
        Assert.False(service.CanUndo);
    }

    [Fact]
    public async Task CopyAsync_RenameConflictGeneratesUniqueNamesAndApplyToAllUsesOneDecision()
    {
        using var temp = new TempDirectory();
        var first = temp.WriteFile("first/file.txt", "first");
        var second = temp.WriteFile("second/file.txt", "second");
        var destinationDirectory = temp.CreateDirectory("destination");
        var original = temp.WriteFile("destination/file.txt", "original");
        var resolver = new DelegateConflictResolver(_ => new ConflictDecision(ConflictAction.Rename, ApplyToAll: true));
        var service = CreateService();

        var result = await service.CopyAsync([first, second], destinationDirectory, resolver);

        Assert.True(result.Success);
        Assert.Equal(1, resolver.CallCount);
        Assert.Equal("original", await File.ReadAllTextAsync(original));
        Assert.Equal("first", await File.ReadAllTextAsync(Path.Combine(destinationDirectory, "file (1).txt")));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(destinationDirectory, "file (2).txt")));
        Assert.Equal(2, result.Succeeded);

        var undo = await service.UndoAsync();
        Assert.True(undo.Success);
        Assert.True(File.Exists(original));
        Assert.False(File.Exists(Path.Combine(destinationDirectory, "file (1).txt")));
        Assert.False(File.Exists(Path.Combine(destinationDirectory, "file (2).txt")));
    }

    [Fact]
    public async Task CopyAsync_OverwriteReplacesDestinationAndIsNotUndoable()
    {
        using var temp = new TempDirectory();
        var source = temp.WriteFile("source/file.txt", "new");
        var destinationDirectory = temp.CreateDirectory("destination");
        var destination = temp.WriteFile("destination/file.txt", "old");
        var resolver = new DelegateConflictResolver(_ => new ConflictDecision(ConflictAction.Overwrite));
        var service = CreateService();

        var result = await service.CopyAsync([source], destinationDirectory, resolver);

        Assert.True(result.Success);
        Assert.Equal("new", await File.ReadAllTextAsync(destination));
        Assert.False(result.IsUndoable);
        Assert.False(service.CanUndo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransferAsync_OverwriteWhenSourceAndDestinationAreSameDoesNotDeleteSource(bool move)
    {
        using var temp = new TempDirectory();
        var source = temp.WriteFile("file.txt", "contents");
        var resolver = new DelegateConflictResolver(_ => new ConflictDecision(ConflictAction.Overwrite));
        var service = CreateService();

        var result = move
            ? await service.MoveAsync([source], temp.Root, resolver)
            : await service.CopyAsync([source], temp.Root, resolver);

        Assert.NotEmpty(result.Errors);
        Assert.Equal("contents", await File.ReadAllTextAsync(source));
    }

    [Fact]
    public async Task CopyAsync_CancelConflictReturnsCancelled()
    {
        using var temp = new TempDirectory();
        var source = temp.WriteFile("source/file.txt", "new");
        var destinationDirectory = temp.CreateDirectory("destination");
        var destination = temp.WriteFile("destination/file.txt", "old");
        var resolver = new DelegateConflictResolver(_ => new ConflictDecision(ConflictAction.Cancel));
        var service = CreateService();

        var result = await service.CopyAsync([source], destinationDirectory, resolver);

        Assert.True(result.Cancelled);
        Assert.Equal("old", await File.ReadAllTextAsync(destination));
    }

    [Fact]
    public async Task CopyAsync_RejectsCopyingDirectoryIntoItselfOrChildDirectory()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("source");
        temp.WriteFile("source/data.txt", "data");
        var child = temp.CreateDirectory("source/child");
        var service = CreateService();

        var intoItself = await service.CopyAsync([source], source);
        var intoChild = await service.CopyAsync([source], child);

        Assert.NotEmpty(intoItself.Errors);
        Assert.NotEmpty(intoChild.Errors);
        Assert.False(Directory.Exists(Path.Combine(source, "source")));
        Assert.False(Directory.Exists(Path.Combine(child, "source")));
    }

    [Fact]
    public async Task CopyAsync_ReportsMissingSourceAndSupportsCancellation()
    {
        using var temp = new TempDirectory();
        var destination = temp.CreateDirectory("destination");
        var missing = Path.Combine(temp.Root, "missing.txt");
        var service = CreateService();

        var missingResult = await service.CopyAsync([missing], destination);
        Assert.Contains(missingResult.Errors, error => error.Path == missing);

        var source = temp.WriteFile("source.txt", "source");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await service.CopyAsync([source], destination, cancellationToken: cancellation.Token);
        Assert.True(cancelled.Cancelled);
        Assert.False(File.Exists(Path.Combine(destination, "source.txt")));
    }

    [Fact]
    public async Task MoveAsync_MovesDirectoryRecursively_AndUndoRedoRestoreBothLocations()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("source/folder");
        temp.WriteFile("source/folder/nested/data.txt", "data");
        var destinationDirectory = temp.CreateDirectory("destination");
        var destination = Path.Combine(destinationDirectory, "folder");
        var service = CreateService();

        var result = await service.MoveAsync([source], destinationDirectory);

        Assert.True(result.Success);
        Assert.False(Directory.Exists(source));
        Assert.Equal("data", await File.ReadAllTextAsync(Path.Combine(destination, "nested", "data.txt")));

        var undo = await service.UndoAsync();
        Assert.True(undo.Success);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(destination));

        var redo = await service.RedoAsync();
        Assert.True(redo.Success);
        Assert.False(Directory.Exists(source));
        Assert.True(Directory.Exists(destination));
    }

    [Fact]
    public async Task MoveAsync_RejectsMovingDirectoryIntoItsOwnChild()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("source");
        var child = temp.CreateDirectory("source/child");
        var service = CreateService();

        var result = await service.MoveAsync([source], child);

        Assert.NotEmpty(result.Errors);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(child, "source")));
    }

    [Fact]
    public async Task RenameAsync_RenamesAndSupportsUndoRedo()
    {
        using var temp = new TempDirectory();
        var original = temp.WriteFile("old.txt", "contents");
        var service = CreateService();

        var result = await service.RenameAsync(original, "new.txt");
        var renamed = Path.Combine(temp.Root, "new.txt");

        Assert.True(result.Success);
        Assert.False(File.Exists(original));
        Assert.Equal("contents", await File.ReadAllTextAsync(renamed));

        var undo = await service.UndoAsync();
        Assert.True(undo.Success);
        Assert.True(File.Exists(original));
        Assert.False(File.Exists(renamed));

        var redo = await service.RedoAsync();
        Assert.True(redo.Success);
        Assert.False(File.Exists(original));
        Assert.True(File.Exists(renamed));
    }

    [Fact]
    public async Task RenameAndCreate_RejectUnsafeNames()
    {
        using var temp = new TempDirectory();
        var file = temp.WriteFile("file.txt");
        var service = CreateService();
        var invalidNames = new[] { "bad/name", "bad\\name", Path.Combine(temp.Root, "rooted"), ".", "..", " " };

        foreach (var name in invalidNames)
        {
            Assert.NotEmpty((await service.RenameAsync(file, name)).Errors);
            Assert.NotEmpty((await service.CreateDirectoryAsync(temp.Root, name)).Errors);
            Assert.NotEmpty((await service.CreateFileAsync(temp.Root, name)).Errors);
        }

        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task CreateDirectoryAsync_SupportsUndoRedo_AndFailedUndoKeepsHistory()
    {
        using var temp = new TempDirectory();
        var service = CreateService();
        var path = Path.Combine(temp.Root, "created");

        var result = await service.CreateDirectoryAsync(temp.Root, "created");
        Assert.True(result.Success);
        Assert.True(Directory.Exists(path));

        await File.WriteAllTextAsync(Path.Combine(path, "external.txt"), "keep");
        var failedUndo = await service.UndoAsync();
        Assert.False(failedUndo.Success);
        Assert.True(service.CanUndo);
        Assert.True(Directory.Exists(path));

        File.Delete(Path.Combine(path, "external.txt"));
        var undo = await service.UndoAsync();
        Assert.True(undo.Success);
        Assert.False(Directory.Exists(path));

        var redo = await service.RedoAsync();
        Assert.True(redo.Success);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public async Task CreateFileAsync_CreatesEmptyFileAndSupportsUndoRedo()
    {
        using var temp = new TempDirectory();
        var service = CreateService();
        var path = Path.Combine(temp.Root, "created.txt");

        var result = await service.CreateFileAsync(temp.Root, "created.txt");

        Assert.True(result.Success);
        Assert.True(File.Exists(path));
        Assert.Equal(0, new FileInfo(path).Length);

        Assert.True((await service.UndoAsync()).Success);
        Assert.False(File.Exists(path));
        Assert.True((await service.RedoAsync()).Success);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task DeleteAsync_PermanentDeletesFilesAndDirectoriesWithoutUndoHistory()
    {
        using var temp = new TempDirectory();
        var file = temp.WriteFile("file.txt", "file");
        var directory = temp.CreateDirectory("folder");
        temp.WriteFile("folder/nested.txt", "nested");
        var service = CreateService();

        var result = await service.DeleteAsync([file, directory], permanent: true);

        Assert.True(result.Success);
        Assert.Equal(2, result.Succeeded);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(directory));
        Assert.False(result.IsUndoable);
        Assert.False(service.CanUndo);
    }

    [Fact]
    public async Task DeleteAsync_UsesInjectedTrashServiceWhenNotPermanent()
    {
        using var temp = new TempDirectory();
        var file = temp.WriteFile("file.txt", "file");
        var trash = new RecordingTrashService(Path.Combine(temp.Root, "fake-trash"));
        var service = CreateService(trash);

        var result = await service.DeleteAsync([file], permanent: false);

        Assert.True(result.Success);
        Assert.Equal(file, Assert.Single(trash.Paths));
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Assert.Single(trash.TrashedPaths)));
        Assert.False(result.IsUndoable);
    }
}
