using PolyPane.Core.Models;
using PolyPane.Core.Services;

namespace PolyPane.Core.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "PolyPane.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string CreateDirectory(string relativePath)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public string WriteFile(string relativePath, string contents = "")
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class DelegateConflictResolver : IConflictResolver
{
    private readonly Func<FileConflict, ConflictDecision> _resolve;

    public DelegateConflictResolver(Func<FileConflict, ConflictDecision> resolve)
    {
        _resolve = resolve;
    }

    public int CallCount { get; private set; }

    public ValueTask<ConflictDecision> ResolveAsync(FileConflict conflict, CancellationToken cancellationToken = default)
    {
        CallCount++;
        return ValueTask.FromResult(_resolve(conflict));
    }
}

internal sealed class RecordingTrashService : ITrashService
{
    private readonly string _trashDirectory;

    public RecordingTrashService(string trashDirectory)
    {
        _trashDirectory = trashDirectory;
        Directory.CreateDirectory(_trashDirectory);
    }

    public List<string> Paths { get; } = [];
    public List<string> TrashedPaths { get; } = [];

    public Task MoveToTrashAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Paths.Add(path);
        var destination = Path.Combine(_trashDirectory, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(path));
        if (Directory.Exists(path))
        {
            Directory.Move(path, destination);
        }
        else
        {
            File.Move(path, destination);
        }

        TrashedPaths.Add(destination);
        return Task.CompletedTask;
    }
}

internal sealed class UnusedTrashService : ITrashService
{
    public Task MoveToTrashAsync(string path, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This test did not expect to use the trash service.");
}

internal sealed class ListProgress : IProgress<OperationProgress>
{
    public List<OperationProgress> Values { get; } = [];

    public void Report(OperationProgress value) => Values.Add(value);
}
