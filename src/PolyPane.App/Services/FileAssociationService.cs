using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Media.Imaging;
using PolyPane.Core.Models;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;

namespace PolyPane.App.Services;

public sealed class FileAssociationService
{
    public static FileAssociationService Shared { get; } = new();

    private readonly ConcurrentDictionary<string, AvaloniaBitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string?> _programs = new(StringComparer.OrdinalIgnoreCase);

    private FileAssociationService()
    {
    }

    public AvaloniaBitmap? GetIcon(FileEntry entry)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var extension = Path.GetExtension(entry.Name);
        var cacheKey = entry.IsDirectory
            ? "<directory>"
            : extension is ".exe" or ".ico" or ".lnk" || string.IsNullOrEmpty(extension)
                ? entry.FullPath
                : extension;

        return _icons.GetOrAdd(cacheKey, _ => OperatingSystem.IsWindows() ? LoadIcon(entry.FullPath) : null);
    }

    public string? GetDefaultProgram(FileEntry entry)
    {
        if (!OperatingSystem.IsWindows() || entry.IsDirectory)
        {
            return null;
        }

        var extension = Path.GetExtension(entry.Name);
        if (string.IsNullOrEmpty(extension))
        {
            return null;
        }

        return _programs.GetOrAdd(extension, key => OperatingSystem.IsWindows() ? LoadDefaultProgram(key) : null);
    }

    [SupportedOSPlatform("windows")]
    private static AvaloniaBitmap? LoadIcon(string path)
    {
        var info = new ShellFileInfo();
        var handle = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), IconFlags);

        try
        {
            if (handle == IntPtr.Zero || info.Icon == IntPtr.Zero)
            {
                return null;
            }

            using var icon = (Icon)Icon.FromHandle(info.Icon).Clone();
            using var image = icon.ToBitmap();
            using var stream = new MemoryStream();
            image.Save(stream, ImageFormat.Png);
            stream.Position = 0;
            return new AvaloniaBitmap(stream);
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (info.Icon != IntPtr.Zero)
            {
                DestroyIcon(info.Icon);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? LoadDefaultProgram(string extension)
    {
        uint length = 0;
        var result = AssocQueryString(AssociationFlags.Default, AssociationString.FriendlyAppName, extension, null, null, ref length);
        if (result != 1 || length == 0)
        {
            return null;
        }

        var buffer = new System.Text.StringBuilder((int)length);
        result = AssocQueryString(AssociationFlags.Default, AssociationString.FriendlyAppName, extension, null, buffer, ref length);
        return result == 0 ? buffer.ToString() : null;
    }

    private const uint IconFlags = 0x000000100 | 0x000000001;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern uint AssocQueryString(AssociationFlags flags, AssociationString value, string association, string? extra, System.Text.StringBuilder? output, ref uint length);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [Flags]
    private enum AssociationFlags : uint
    {
        Default = 0
    }

    private enum AssociationString : uint
    {
        FriendlyAppName = 4
    }
}
