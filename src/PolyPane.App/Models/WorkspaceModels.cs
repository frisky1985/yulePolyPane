using PolyPane.Core.Models;

namespace PolyPane.App.Models;

internal sealed record PaneDragPayload(int SourcePaneId, IReadOnlyList<string> Paths);

public sealed record PaneTarget(int PaneId, string Title, string CurrentPath);

internal sealed record ClipboardPayload(IReadOnlyList<string> Paths, bool IsCut);

internal static class DisplayText
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }

    public static string ItemType(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            return "File folder";
        }

        var extension = entry.Extension.TrimStart('.');
        return string.IsNullOrWhiteSpace(extension) ? "File" : $"{extension.ToUpperInvariant()} file";
    }
}
