using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public interface IFileOperationService
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    string? UndoDescription { get; }
    string? RedoDescription { get; }
    Task<OperationResult> CopyAsync(IReadOnlyList<string> sources, string destinationDirectory, IConflictResolver? conflictResolver = null, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<OperationResult> MoveAsync(IReadOnlyList<string> sources, string destinationDirectory, IConflictResolver? conflictResolver = null, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteAsync(IReadOnlyList<string> paths, bool permanent, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<OperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default);
    Task<OperationResult> CreateDirectoryAsync(string parentPath, string name, CancellationToken cancellationToken = default);
    Task<OperationResult> CreateFileAsync(string parentPath, string name, CancellationToken cancellationToken = default);
    Task<OperationResult> UndoAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<OperationResult> RedoAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
}
