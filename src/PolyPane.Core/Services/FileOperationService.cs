using System.Security;
using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public sealed class FileOperationService : IFileOperationService
{
    private readonly IFileSystemService _fileSystem;
    private readonly ITrashService _trashService;
    private readonly object _historyGate = new();
    private readonly Stack<HistoryEntry> _undo = new();
    private readonly Stack<HistoryEntry> _redo = new();

    public FileOperationService(IFileSystemService fileSystem, ITrashService trashService)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _trashService = trashService ?? throw new ArgumentNullException(nameof(trashService));
    }

    public bool CanUndo
    {
        get
        {
            lock (_historyGate)
            {
                return _undo.Count > 0;
            }
        }
    }

    public bool CanRedo
    {
        get
        {
            lock (_historyGate)
            {
                return _redo.Count > 0;
            }
        }
    }

    public string? UndoDescription
    {
        get
        {
            lock (_historyGate)
            {
                return _undo.Count > 0 ? _undo.Peek().Description : null;
            }
        }
    }

    public string? RedoDescription
    {
        get
        {
            lock (_historyGate)
            {
                return _redo.Count > 0 ? _redo.Peek().Description : null;
            }
        }
    }

    public Task<OperationResult> CopyAsync(
        IReadOnlyList<string> sources,
        string destinationDirectory,
        IConflictResolver? conflictResolver = null,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        TransferAsync(sources, destinationDirectory, move: false, conflictResolver, progress, cancellationToken);

    public Task<OperationResult> MoveAsync(
        IReadOnlyList<string> sources,
        string destinationDirectory,
        IConflictResolver? conflictResolver = null,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        TransferAsync(sources, destinationDirectory, move: true, conflictResolver, progress, cancellationToken);

    public async Task<OperationResult> DeleteAsync(
        IReadOnlyList<string> paths,
        bool permanent,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var operation = new OperationBuffer();
        var processed = 0;

        try
        {
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullPath = Path.GetFullPath(path);
                progress?.Report(new OperationProgress
                {
                    CurrentPath = fullPath,
                    TotalItems = paths.Count,
                    ProcessedItems = processed,
                    Status = permanent ? "Deleting" : "Moving to trash"
                });

                try
                {
                    if (!PathExists(fullPath))
                    {
                        operation.Errors.Add(new OperationError(fullPath, "The source does not exist."));
                    }
                    else if (permanent)
                    {
                        DeleteExisting(fullPath);
                        operation.Succeeded++;
                    }
                    else
                    {
                        await _trashService.MoveToTrashAsync(fullPath, cancellationToken).ConfigureAwait(false);
                        operation.Succeeded++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception) when (IsOperationException(exception))
                {
                    operation.Errors.Add(new OperationError(fullPath, exception.Message));
                }

                processed++;
                progress?.Report(new OperationProgress
                {
                    CurrentPath = fullPath,
                    TotalItems = paths.Count,
                    ProcessedItems = processed,
                    Status = permanent ? "Deleting" : "Moving to trash"
                });
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            operation.Errors.Add(new OperationError(string.Empty, exception.Message));
        }

        if (operation.Succeeded > 0)
        {
            ClearHistory();
        }

        return operation.ToResult();
    }

    public Task<OperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        var operation = new OperationBuffer();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateName(newName);
            var fullPath = Path.GetFullPath(path);
            if (!PathExists(fullPath))
            {
                operation.Errors.Add(new OperationError(fullPath, "The source does not exist."));
                return Task.FromResult(operation.ToResult());
            }

            var parent = Path.GetDirectoryName(fullPath)
                ?? throw new IOException("The root path cannot be renamed.");
            var destination = Path.Combine(parent, newName);
            if (PathExists(destination))
            {
                operation.Errors.Add(new OperationError(destination, "An item with the same name already exists."));
                return Task.FromResult(operation.ToResult());
            }

            var isDirectory = Directory.Exists(fullPath);
            MoveDirect(fullPath, destination, isDirectory);
            operation.Succeeded = 1;
            AddHistory(CreateMoveHistory(
                [new TransferRecord(fullPath, destination, isDirectory)],
                $"Rename {Path.GetFileName(fullPath)} to {newName}"));
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }
        catch (Exception exception) when (IsOperationException(exception) || exception is ArgumentException)
        {
            operation.Errors.Add(new OperationError(path, exception.Message));
        }

        return Task.FromResult(operation.ToResult(isUndoable: operation.Succeeded > 0));
    }

    public Task<OperationResult> CreateDirectoryAsync(string parentPath, string name, CancellationToken cancellationToken = default) =>
        CreateAsync(parentPath, name, isDirectory: true, cancellationToken);

    public Task<OperationResult> CreateFileAsync(string parentPath, string name, CancellationToken cancellationToken = default) =>
        CreateAsync(parentPath, name, isDirectory: false, cancellationToken);

    public Task<OperationResult> UndoAsync(
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        HistoryEntry? entry;
        lock (_historyGate)
        {
            entry = _undo.Count > 0 ? _undo.Peek() : null;
        }

        if (entry is null)
        {
            return Task.FromResult(new OperationResult
            {
                OperationId = Guid.NewGuid(),
                Message = "There is nothing to undo."
            });
        }

        var result = ExecuteHistoryAction(entry, entry.Undo, cancellationToken);
        if (result.Success)
        {
            lock (_historyGate)
            {
                if (_undo.Count > 0 && ReferenceEquals(_undo.Peek(), entry))
                {
                    _undo.Pop();
                    _redo.Push(entry);
                }
            }
        }

        progress?.Report(new OperationProgress
        {
            CurrentPath = entry.Description,
            TotalItems = 1,
            ProcessedItems = result.Success ? 1 : 0,
            Status = result.Success ? "Undone" : "Undo failed"
        });
        return Task.FromResult(result);
    }

    public Task<OperationResult> RedoAsync(
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        HistoryEntry? entry;
        lock (_historyGate)
        {
            entry = _redo.Count > 0 ? _redo.Peek() : null;
        }

        if (entry is null)
        {
            return Task.FromResult(new OperationResult
            {
                OperationId = Guid.NewGuid(),
                Message = "There is nothing to redo."
            });
        }

        var result = ExecuteHistoryAction(entry, entry.Redo, cancellationToken);
        if (result.Success)
        {
            lock (_historyGate)
            {
                if (_redo.Count > 0 && ReferenceEquals(_redo.Peek(), entry))
                {
                    _redo.Pop();
                    _undo.Push(entry);
                }
            }
        }

        progress?.Report(new OperationProgress
        {
            CurrentPath = entry.Description,
            TotalItems = 1,
            ProcessedItems = result.Success ? 1 : 0,
            Status = result.Success ? "Redone" : "Redo failed"
        });
        return Task.FromResult(result);
    }

    private async Task<OperationResult> TransferAsync(
        IReadOnlyList<string> sources,
        string destinationDirectory,
        bool move,
        IConflictResolver? conflictResolver,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var operation = new OperationBuffer();
        var records = new List<TransferRecord>();
        ConflictDecision? applyToAll = null;
        var processed = 0;
        long processedBytes = 0;
        var totalBytes = GetTotalBytes(sources);

        try
        {
            var fullDestinationDirectory = Path.GetFullPath(destinationDirectory);
            if (!Directory.Exists(fullDestinationDirectory))
            {
                operation.Errors.Add(new OperationError(fullDestinationDirectory, "The destination directory does not exist."));
                return operation.ToResult();
            }

            foreach (var source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullSource = Path.GetFullPath(source);
                progress?.Report(new OperationProgress
                {
                    CurrentPath = fullSource,
                    TotalItems = sources.Count,
                    ProcessedItems = processed,
                    TotalBytes = totalBytes,
                    ProcessedBytes = processedBytes,
                    Status = move ? "Moving" : "Copying"
                });

                var itemBytes = GetItemBytes(fullSource);
                try
                {
                    if (!PathExists(fullSource))
                    {
                        operation.Errors.Add(new OperationError(fullSource, "The source does not exist."));
                        continue;
                    }

                    var isDirectory = Directory.Exists(fullSource);
                    if (!move && IsSymbolicLink(fullSource))
                    {
                        operation.Errors.Add(new OperationError(fullSource, "Symbolic links are not copied."));
                        continue;
                    }

                    var sourceName = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullSource));
                    if (string.IsNullOrEmpty(sourceName))
                    {
                        operation.Errors.Add(new OperationError(fullSource, "The root path cannot be transferred."));
                        continue;
                    }

                    var destination = Path.Combine(fullDestinationDirectory, sourceName);
                    if (isDirectory && IsSameOrDescendant(destination, fullSource))
                    {
                        operation.Errors.Add(new OperationError(destination, "A directory cannot be copied or moved into itself or its child directory."));
                        continue;
                    }

                    var resolution = await ResolveConflictAsync(
                            fullSource,
                            destination,
                            isDirectory,
                            conflictResolver,
                            applyToAll,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (resolution.HadConflict)
                    {
                        if (resolution.Decision.ApplyToAll && applyToAll is null)
                        {
                            applyToAll = resolution.Decision;
                        }

                        if (resolution.Decision.Action == ConflictAction.Skip)
                        {
                            operation.Skipped++;
                            continue;
                        }

                        if (resolution.Decision.Action == ConflictAction.Cancel)
                        {
                            operation.Cancelled = true;
                            break;
                        }
                    }

                    destination = resolution.DestinationPath;
                    if (resolution.HadConflict && resolution.Decision.Action == ConflictAction.Overwrite)
                    {
                        operation.HadOverwrite = true;
                        if (PathsEqual(fullSource, destination))
                        {
                            operation.Errors.Add(new OperationError(fullSource, "The source and destination are the same item."));
                            continue;
                        }

                        DeleteExisting(destination);
                    }

                    var errorCount = operation.Errors.Count;
                    try
                    {
                        if (move)
                        {
                            MoveWithFallback(fullSource, destination, isDirectory, operation, cancellationToken);
                        }
                        else
                        {
                            CopyItem(fullSource, destination, isDirectory, operation, cancellationToken);
                        }
                    }
                    catch
                    {
                        if (!move && PathExists(destination))
                        {
                            records.Add(new TransferRecord(fullSource, destination, isDirectory));
                        }

                        throw;
                    }

                    if (move)
                    {
                        if (operation.Errors.Count == errorCount && !PathExists(fullSource) && PathExists(destination))
                        {
                            operation.Succeeded++;
                            records.Add(new TransferRecord(fullSource, destination, isDirectory));
                        }
                    }
                    else if (PathExists(destination))
                    {
                        records.Add(new TransferRecord(fullSource, destination, isDirectory));
                        if (operation.Errors.Count == errorCount)
                        {
                            operation.Succeeded++;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception) when (IsOperationException(exception) || exception is ArgumentException)
                {
                    operation.Errors.Add(new OperationError(fullSource, exception.Message));
                }
                finally
                {
                    processed++;
                    processedBytes += itemBytes;
                    progress?.Report(new OperationProgress
                    {
                        CurrentPath = fullSource,
                        TotalItems = sources.Count,
                        ProcessedItems = processed,
                        TotalBytes = totalBytes,
                        ProcessedBytes = processedBytes,
                        Status = move ? "Moving" : "Copying"
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }
        catch (Exception exception) when (IsOperationException(exception) || exception is ArgumentException)
        {
            operation.Errors.Add(new OperationError(destinationDirectory, exception.Message));
        }

        var isUndoable = records.Count > 0 && !operation.HadOverwrite;
        if (operation.HadOverwrite)
        {
            ClearHistory();
        }
        else if (isUndoable)
        {
            var snapshot = records.ToArray();
            AddHistory(move
                ? CreateMoveHistory(snapshot, $"Move {snapshot.Length} item(s)")
                : CreateCopyHistory(snapshot, $"Copy {snapshot.Length} item(s)"));
        }

        return operation.ToResult(isUndoable);
    }

    private static async Task<ConflictResolution> ResolveConflictAsync(
        string source,
        string destination,
        bool isDirectory,
        IConflictResolver? resolver,
        ConflictDecision? applyToAll,
        CancellationToken cancellationToken)
    {
        if (!PathExists(destination))
        {
            return new ConflictResolution(new ConflictDecision(ConflictAction.Skip), destination, HadConflict: false);
        }

        var decision = applyToAll is not null
            ? applyToAll with { NewName = null }
            : resolver is null
                ? new ConflictDecision(ConflictAction.Skip)
                : await resolver.ResolveAsync(new FileConflict
                {
                    SourcePath = source,
                    DestinationPath = destination,
                    IsDirectory = isDirectory
                }, cancellationToken).ConfigureAwait(false);

        if (decision.Action == ConflictAction.Rename)
        {
            var parent = Path.GetDirectoryName(destination)!;
            var requested = string.IsNullOrWhiteSpace(decision.NewName)
                ? destination
                : Path.Combine(parent, decision.NewName);
            ValidateName(decision.NewName is null ? Path.GetFileName(destination) : decision.NewName);
            destination = GetUniqueDestination(requested, isDirectory);
        }

        return new ConflictResolution(decision, destination, HadConflict: true);
    }

    private static string GetUniqueDestination(string destination, bool isDirectory)
    {
        if (!PathExists(destination))
        {
            return destination;
        }

        var parent = Path.GetDirectoryName(destination)!;
        var name = Path.GetFileName(destination);
        var extension = isDirectory ? string.Empty : Path.GetExtension(name);
        var stem = isDirectory ? name : name[..^extension.Length];
        if (!isDirectory && extension.Length == 0)
        {
            stem = name;
        }

        for (var index = 1; ; index++)
        {
            var candidate = Path.Combine(parent, $"{stem} ({index}){extension}");
            if (!PathExists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void CopyItem(
        string source,
        string destination,
        bool isDirectory,
        OperationBuffer operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (IsSymbolicLink(source))
            {
                operation.Errors.Add(new OperationError(source, "Symbolic links are not copied."));
                return;
            }

            if (!isDirectory)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination, overwrite: false);
                return;
            }

            Directory.CreateDirectory(destination);
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var childIsDirectory = Directory.Exists(child);
                CopyItem(child, Path.Combine(destination, Path.GetFileName(child)), childIsDirectory, operation, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            operation.Errors.Add(new OperationError(source, exception.Message));
        }
    }

    private static void MoveWithFallback(
        string source,
        string destination,
        bool isDirectory,
        OperationBuffer operation,
        CancellationToken cancellationToken)
    {
        try
        {
            MoveDirect(source, destination, isDirectory);
            return;
        }
        catch (IOException)
        {
            // Different volumes cannot always use rename; copy and delete instead.
        }

        var errorCount = operation.Errors.Count;
        CopyItem(source, destination, isDirectory, operation, cancellationToken);
        if (operation.Errors.Count != errorCount || !PathExists(destination))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            DeleteExisting(source);
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            operation.Errors.Add(new OperationError(source, exception.Message));
        }
    }

    private static void MoveDirect(string source, string destination, bool isDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (isDirectory)
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }

    private static HistoryEntry CreateCopyHistory(IReadOnlyList<TransferRecord> records, string description) =>
        new(description, token => UndoCopy(records, description, token), token => RedoCopy(records, description, token));

    private static HistoryEntry CreateMoveHistory(IReadOnlyList<TransferRecord> records, string description) =>
        new(description, token => UndoMove(records, description, token), token => RedoMove(records, description, token));

    private static OperationResult UndoCopy(IReadOnlyList<TransferRecord> records, string description, CancellationToken cancellationToken)
    {
        var operation = new OperationBuffer();
        try
        {
            foreach (var record in records.Reverse())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!PathExists(record.Destination))
                {
                    continue;
                }

                try
                {
                    DeleteExisting(record.Destination);
                    operation.Succeeded++;
                }
                catch (Exception exception) when (IsOperationException(exception))
                {
                    operation.Errors.Add(new OperationError(record.Destination, exception.Message));
                }
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }

        return operation.ToResult(message: $"Undo: {description}");
    }

    private static OperationResult RedoCopy(IReadOnlyList<TransferRecord> records, string description, CancellationToken cancellationToken)
    {
        var operation = new OperationBuffer();
        try
        {
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (PathExists(record.Destination))
                {
                    operation.Errors.Add(new OperationError(record.Destination, "The destination already exists."));
                    continue;
                }

                if (!PathExists(record.Source))
                {
                    operation.Errors.Add(new OperationError(record.Source, "The original source no longer exists."));
                    continue;
                }

                var errorCount = operation.Errors.Count;
                CopyItem(record.Source, record.Destination, record.IsDirectory, operation, cancellationToken);
                if (operation.Errors.Count == errorCount)
                {
                    operation.Succeeded++;
                }
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }

        return operation.ToResult(message: $"Redo: {description}");
    }

    private static OperationResult UndoMove(IReadOnlyList<TransferRecord> records, string description, CancellationToken cancellationToken) =>
        MoveHistory(records.Reverse().ToArray(), reverse: true, description, cancellationToken);

    private static OperationResult RedoMove(IReadOnlyList<TransferRecord> records, string description, CancellationToken cancellationToken) =>
        MoveHistory(records, reverse: false, description, cancellationToken);

    private static OperationResult MoveHistory(
        IReadOnlyList<TransferRecord> records,
        bool reverse,
        string description,
        CancellationToken cancellationToken)
    {
        var operation = new OperationBuffer();
        try
        {
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = reverse ? record.Destination : record.Source;
                var destination = reverse ? record.Source : record.Destination;
                var sourceExists = PathExists(source);
                var destinationExists = PathExists(destination);

                if (!sourceExists && destinationExists)
                {
                    continue;
                }

                if (!sourceExists)
                {
                    operation.Errors.Add(new OperationError(source, "The item required for the history operation no longer exists."));
                    continue;
                }

                if (destinationExists)
                {
                    operation.Errors.Add(new OperationError(destination, "The history destination already exists."));
                    continue;
                }

                var errorCount = operation.Errors.Count;
                MoveWithFallback(source, destination, record.IsDirectory, operation, cancellationToken);
                if (operation.Errors.Count == errorCount && !PathExists(source) && PathExists(destination))
                {
                    operation.Succeeded++;
                }
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }

        return operation.ToResult(message: $"{(reverse ? "Undo" : "Redo")}: {description}");
    }

    private static HistoryEntry CreateCreateHistory(string path, bool isDirectory)
    {
        var description = $"Create {(isDirectory ? "directory" : "file")} {Path.GetFileName(path)}";
        return new HistoryEntry(
            description,
            token => UndoCreate(path, isDirectory, description, token),
            token => RedoCreate(path, isDirectory, description, token));
    }

    private static OperationResult UndoCreate(string path, bool isDirectory, string description, CancellationToken cancellationToken)
    {
        var operation = new OperationBuffer();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PathExists(path))
            {
                if (isDirectory)
                {
                    Directory.Delete(path, recursive: false);
                }
                else
                {
                    File.Delete(path);
                }

                operation.Succeeded = 1;
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            operation.Errors.Add(new OperationError(path, exception.Message));
        }

        return operation.ToResult(message: $"Undo: {description}");
    }

    private static OperationResult RedoCreate(string path, bool isDirectory, string description, CancellationToken cancellationToken)
    {
        var operation = new OperationBuffer();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PathExists(path))
            {
                operation.Errors.Add(new OperationError(path, "The item already exists."));
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (isDirectory)
                {
                    Directory.CreateDirectory(path);
                }
                else
                {
                    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }

                operation.Succeeded = 1;
            }
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            operation.Errors.Add(new OperationError(path, exception.Message));
        }

        return operation.ToResult(message: $"Redo: {description}");
    }

    private static OperationResult ExecuteHistoryAction(
        HistoryEntry entry,
        Func<CancellationToken, OperationResult> action,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return action(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new OperationResult { OperationId = Guid.NewGuid(), Cancelled = true };
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            return new OperationResult
            {
                OperationId = Guid.NewGuid(),
                Errors = [new OperationError(entry.Description, exception.Message)]
            };
        }
    }

    private Task<OperationResult> CreateAsync(string parentPath, string name, bool isDirectory, CancellationToken cancellationToken)
    {
        var operation = new OperationBuffer();
        string path = string.Empty;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateName(name);
            var parent = Path.GetFullPath(parentPath);
            if (!Directory.Exists(parent))
            {
                operation.Errors.Add(new OperationError(parent, "The parent directory does not exist."));
                return Task.FromResult(operation.ToResult());
            }

            path = Path.Combine(parent, name);
            if (PathExists(path))
            {
                throw new IOException("An item with the same name already exists.");
            }

            if (isDirectory)
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }

            operation.Succeeded = 1;
            AddHistory(CreateCreateHistory(path, isDirectory));
        }
        catch (OperationCanceledException)
        {
            operation.Cancelled = true;
        }
        catch (Exception exception) when (IsOperationException(exception) || exception is ArgumentException)
        {
            operation.Errors.Add(new OperationError(string.IsNullOrEmpty(path) ? parentPath : path, exception.Message));
        }

        return Task.FromResult(operation.ToResult(isUndoable: operation.Succeeded > 0));
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name is "." or ".."
            || Path.IsPathRooted(name)
            || name.IndexOfAny(['/', '\\']) >= 0
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("The name must be a valid, non-rooted file name without path separators.", nameof(name));
        }
    }

    private static long GetTotalBytes(IReadOnlyList<string> sources)
    {
        long total = 0;
        foreach (var source in sources)
        {
            total += GetItemBytes(source);
        }

        return total;
    }

    private static long GetItemBytes(string path)
    {
        try
        {
            return File.Exists(path) && !IsSymbolicLink(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            return 0;
        }
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static bool PathsEqual(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsSameOrDescendant(string destination, string source)
    {
        var fullSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var fullDestination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (PathsEqual(fullSource, fullDestination))
        {
            return true;
        }

        var relative = Path.GetRelativePath(fullSource, fullDestination);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool IsSymbolicLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (IsOperationException(exception))
        {
            return false;
        }
    }

    private static void DeleteExisting(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: !IsSymbolicLink(path));
        }
        else
        {
            File.Delete(path);
        }
    }

    private void AddHistory(HistoryEntry entry)
    {
        lock (_historyGate)
        {
            _undo.Push(entry);
            _redo.Clear();
        }
    }

    private void ClearHistory()
    {
        lock (_historyGate)
        {
            _undo.Clear();
            _redo.Clear();
        }
    }

    private static bool IsOperationException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException;

    private sealed class OperationBuffer
    {
        public int Succeeded { get; set; }
        public int Skipped { get; set; }
        public List<OperationError> Errors { get; } = [];
        public bool Cancelled { get; set; }
        public bool HadOverwrite { get; set; }

        public OperationResult ToResult(bool isUndoable = false, string? message = null) => new()
        {
            OperationId = Guid.NewGuid(),
            Succeeded = Succeeded,
            Skipped = Skipped,
            Errors = Errors.ToArray(),
            Cancelled = Cancelled,
            IsUndoable = isUndoable,
            Message = message
        };
    }

    private sealed record TransferRecord(string Source, string Destination, bool IsDirectory);

    private sealed record ConflictResolution(ConflictDecision Decision, string DestinationPath, bool HadConflict);

    private sealed record HistoryEntry(
        string Description,
        Func<CancellationToken, OperationResult> Undo,
        Func<CancellationToken, OperationResult> Redo);
}
