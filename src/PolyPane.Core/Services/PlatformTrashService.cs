using System.Globalization;
using System.Text;

namespace PolyPane.Core.Services;

public sealed class PlatformTrashService : ITrashService
{
    public Task MoveToTrashAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            throw new FileNotFoundException("The item to move to trash does not exist.", fullPath);
        }

        if (OperatingSystem.IsWindows())
        {
            MoveToWindowsRecycleBin(fullPath);
        }
        else if (OperatingSystem.IsLinux())
        {
            MoveToLinuxTrash(fullPath);
        }
        else if (OperatingSystem.IsMacOS())
        {
            MoveToMacTrash(fullPath);
        }
        else
        {
            throw new PlatformNotSupportedException("The system trash is not supported on this platform.");
        }

        return Task.CompletedTask;
    }

    private static void MoveToWindowsRecycleBin(string path)
    {
        const Microsoft.VisualBasic.FileIO.UIOption uiOption = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
        const Microsoft.VisualBasic.FileIO.RecycleOption recycleOption = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
        const Microsoft.VisualBasic.FileIO.UICancelOption cancelOption = Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException;
        if (Directory.Exists(path))
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, uiOption, recycleOption, cancelOption);
        }
        else
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, uiOption, recycleOption, cancelOption);
        }
    }

    private static void MoveToLinuxTrash(string path)
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(dataHome) || !Path.IsPathRooted(dataHome))
        {
            dataHome = Path.Combine(GetHomeDirectory(), ".local", "share");
        }

        var trashDirectory = Path.Combine(dataHome, "Trash");
        var filesDirectory = Path.Combine(trashDirectory, "files");
        var infoDirectory = Path.Combine(trashDirectory, "info");
        Directory.CreateDirectory(filesDirectory);
        Directory.CreateDirectory(infoDirectory);

        var isDirectory = Directory.Exists(path);
        var name = GetItemName(path);
        for (var index = 0; ; index++)
        {
            var candidateName = GetCandidateName(name, isDirectory, index);
            var destination = Path.Combine(filesDirectory, candidateName);
            var infoPath = Path.Combine(infoDirectory, candidateName + ".trashinfo");
            if (File.Exists(destination) || Directory.Exists(destination) || File.Exists(infoPath))
            {
                continue;
            }

            try
            {
                WriteTrashInfo(infoPath, path);
            }
            catch (IOException) when (File.Exists(infoPath))
            {
                continue;
            }

            try
            {
                MoveDirect(path, destination, isDirectory);
                return;
            }
            catch
            {
                File.Delete(infoPath);
                throw;
            }
        }
    }

    private static void MoveToMacTrash(string path)
    {
        var trashDirectory = Path.Combine(GetHomeDirectory(), ".Trash");
        Directory.CreateDirectory(trashDirectory);
        var isDirectory = Directory.Exists(path);
        var name = GetItemName(path);
        for (var index = 0; ; index++)
        {
            var destination = Path.Combine(trashDirectory, GetCandidateName(name, isDirectory, index));
            if (!File.Exists(destination) && !Directory.Exists(destination))
            {
                MoveDirect(path, destination, isDirectory);
                return;
            }
        }
    }

    private static void WriteTrashInfo(string infoPath, string originalPath)
    {
        using var stream = new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.WriteLine("[Trash Info]");
        writer.WriteLine("Path=" + EncodeTrashPath(originalPath));
        writer.WriteLine("DeletionDate=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
    }

    private static string EncodeTrashPath(string path) =>
        Uri.EscapeDataString(path).Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    private static string GetHomeDirectory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            throw new IOException("The user home directory could not be determined.");
        }

        return home;
    }

    private static string GetItemName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new IOException("The root path cannot be moved to trash.");
        }

        return name;
    }

    private static string GetCandidateName(string name, bool isDirectory, int index)
    {
        if (index == 0)
        {
            return name;
        }

        var extension = isDirectory ? string.Empty : Path.GetExtension(name);
        var stem = isDirectory || extension.Length == 0 ? name : name[..^extension.Length];
        return $"{stem} ({index}){extension}";
    }

    private static void MoveDirect(string source, string destination, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }
}
