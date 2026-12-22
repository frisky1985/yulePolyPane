using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public interface IFileComparisonService
{
    Task<FileComparisonResult> CompareAsync(
        string leftPath,
        string rightPath,
        CancellationToken cancellationToken = default);
}
