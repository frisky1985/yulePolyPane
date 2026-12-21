namespace PolyPane.Core.Models;

public sealed record FileEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required bool IsDirectory { get; init; }
    public long Size { get; init; }
    public DateTimeOffset LastWriteTimeUtc { get; init; }
    public string Extension { get; init; } = string.Empty;
    public bool IsHidden { get; init; }
    public bool IsSymbolicLink { get; init; }
    public string? Error { get; init; }
}

public sealed record DirectoryListing
{
    public required string Path { get; init; }
    public required IReadOnlyList<FileEntry> Entries { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
