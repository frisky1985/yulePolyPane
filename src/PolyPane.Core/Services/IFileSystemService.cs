using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public interface IFileSystemService
{
    Task<DirectoryListing> ListAsync(string path, bool includeHidden, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FileEntry>> SearchAsync(string rootPath, string query, bool includeHidden, int maxResults = 1000, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
    string GetFullPath(string path);
    string? GetParentPath(string path);
    bool Exists(string path);
}
