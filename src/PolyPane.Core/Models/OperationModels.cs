namespace PolyPane.Core.Models;

public enum ConflictAction
{
    Skip,
    Overwrite,
    Rename,
    Cancel
}

public sealed record ConflictDecision(ConflictAction Action, string? NewName = null, bool ApplyToAll = false);

public sealed record FileConflict
{
    public required string SourcePath { get; init; }
    public required string DestinationPath { get; init; }
    public required bool IsDirectory { get; init; }
}

public interface IConflictResolver
{
    ValueTask<ConflictDecision> ResolveAsync(FileConflict conflict, CancellationToken cancellationToken = default);
}

public sealed record OperationProgress
{
    public required string CurrentPath { get; init; }
    public int TotalItems { get; init; }
    public int ProcessedItems { get; init; }
    public long TotalBytes { get; init; }
    public long ProcessedBytes { get; init; }
    public string? Status { get; init; }
}

public sealed record OperationError(string Path, string Message);

public sealed record OperationResult
{
    public required Guid OperationId { get; init; }
    public int Succeeded { get; init; }
    public int Skipped { get; init; }
    public IReadOnlyList<OperationError> Errors { get; init; } = [];
    public bool Cancelled { get; init; }
    public bool IsUndoable { get; init; }
    public string? Message { get; init; }
    public bool Success => Errors.Count == 0 && !Cancelled;
}
