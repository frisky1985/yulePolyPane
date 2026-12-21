using System.Security;
using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public sealed class FileSystemService : IFileSystemService
{
    public Task<DirectoryListing> ListAsync(string path, bool includeHidden, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() => List(path, includeHidden, cancellationToken), cancellationToken);
    }

    public Task<IReadOnlyList<FileEntry>> SearchAsync(
        string rootPath,
        string query,
        bool includeHidden,
        int maxResults = 1000,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(query);
        return Task.Run(
            () => Search(rootPath, query, includeHidden, maxResults, progress, cancellationToken),
            cancellationToken);
    }

    public string GetFullPath(string path) => Path.GetFullPath(path);

    public string? GetParentPath(string path) => Directory.GetParent(GetFullPath(path))?.FullName;

    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static DirectoryListing List(string path, bool includeHidden, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var entries = new List<FileEntry>();
        var warnings = new List<string>();

        try
        {
            using var enumerator = new DirectoryInfo(fullPath).EnumerateFileSystemInfos().GetEnumerator();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileSystemInfo info;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        break;
                    }

                    info = enumerator.Current;
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    warnings.Add($"{fullPath}: {exception.Message}");
                    break;
                }

                try
                {
                    var entry = CreateEntry(info);
                    if (includeHidden || !entry.IsHidden)
                    {
                        entries.Add(entry);
                    }
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    var itemPath = GetPathWithoutReadingMetadata(info);
                    warnings.Add($"{itemPath}: {exception.Message}");
                    entries.Add(new FileEntry
                    {
                        Name = GetNameWithoutReadingMetadata(info),
                        FullPath = itemPath,
                        IsDirectory = info is DirectoryInfo,
                        Error = exception.Message
                    });
                }
            }
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            warnings.Add($"{fullPath}: {exception.Message}");
        }

        var ordered = entries
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new DirectoryListing { Path = fullPath, Entries = ordered, Warnings = warnings };
    }

    private static IReadOnlyList<FileEntry> Search(
        string rootPath,
        string query,
        bool includeHidden,
        int maxResults,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<FileEntry>();
        if (maxResults <= 0)
        {
            return results;
        }

        var root = Path.GetFullPath(rootPath);
        try
        {
            var rootInfo = new DirectoryInfo(root);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0 || rootInfo.LinkTarget is not null)
            {
                return results;
            }
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            return results;
        }

        var pending = new Stack<string>();
        pending.Push(root);
        var scanned = 0;

        while (pending.Count > 0 && results.Count < maxResults)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IEnumerator<string>? enumerator = null;
            try
            {
                enumerator = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            }
            catch (Exception exception) when (IsFileSystemException(exception))
            {
                progress?.Report(new OperationProgress
                {
                    CurrentPath = directory,
                    ProcessedItems = scanned,
                    Status = exception.Message
                });
                continue;
            }

            using (enumerator)
            {
                while (results.Count < maxResults)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string itemPath;
                    try
                    {
                        if (!enumerator.MoveNext())
                        {
                            break;
                        }

                        itemPath = enumerator.Current;
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        progress?.Report(new OperationProgress
                        {
                            CurrentPath = directory,
                            ProcessedItems = scanned,
                            Status = exception.Message
                        });
                        break;
                    }

                    FileEntry entry;
                    try
                    {
                        FileSystemInfo info = Directory.Exists(itemPath)
                            ? new DirectoryInfo(itemPath)
                            : new FileInfo(itemPath);
                        entry = CreateEntry(info);
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        progress?.Report(new OperationProgress
                        {
                            CurrentPath = itemPath,
                            ProcessedItems = scanned,
                            Status = exception.Message
                        });
                        continue;
                    }

                    scanned++;
                    progress?.Report(new OperationProgress
                    {
                        CurrentPath = entry.FullPath,
                        ProcessedItems = scanned,
                        Status = "Searching"
                    });

                    if (!includeHidden && entry.IsHidden)
                    {
                        continue;
                    }

                    if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(entry);
                    }

                    if (entry.IsDirectory && !entry.IsSymbolicLink)
                    {
                        pending.Push(entry.FullPath);
                    }
                }
            }
        }

        return results;
    }

    private static FileEntry CreateEntry(FileSystemInfo info)
    {
        var attributes = info.Attributes;
        var isDirectory = info is DirectoryInfo;
        var isHidden = info.Name.StartsWith(".", StringComparison.Ordinal)
            || (attributes & FileAttributes.Hidden) != 0;
        var isSymbolicLink = (attributes & FileAttributes.ReparsePoint) != 0
            || info.LinkTarget is not null;

        return new FileEntry
        {
            Name = info.Name,
            FullPath = info.FullName,
            IsDirectory = isDirectory,
            Size = info is FileInfo file ? file.Length : 0,
            LastWriteTimeUtc = info.LastWriteTimeUtc,
            Extension = isDirectory ? string.Empty : info.Extension,
            IsHidden = isHidden,
            IsSymbolicLink = isSymbolicLink
        };
    }

    private static string GetPathWithoutReadingMetadata(FileSystemInfo info)
    {
        try
        {
            return info.FullName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetNameWithoutReadingMetadata(FileSystemInfo info)
    {
        try
        {
            return info.Name;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool IsFileSystemException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException;
}
