using Avalonia.Media.Imaging;
using PolyPane.App.Models;
using PolyPane.App.Services;
using PolyPane.Core.Models;

namespace PolyPane.App.ViewModels;

public sealed class FileItemViewModel
{
    private Bitmap? _systemIcon;
    private bool _systemIconLoaded;
    private string? _defaultProgram;
    private bool _defaultProgramLoaded;

    public FileItemViewModel(FileEntry entry)
    {
        Entry = entry;
    }

    public FileEntry Entry { get; }
    public string Name => Entry.Name;
    public string FullPath => Entry.FullPath;
    public bool IsDirectory => Entry.IsDirectory;
    public long Size => Entry.Size;
    public string SizeText => Entry.IsDirectory ? string.Empty : DisplayText.Bytes(Entry.Size);
    public string ModifiedText => Entry.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public DateTimeOffset Modified => Entry.LastWriteTimeUtc;
    public string TypeText => DisplayText.ItemType(Entry);
    public bool IsHidden => Entry.IsHidden;

    public Bitmap? SystemIcon
    {
        get
        {
            if (!_systemIconLoaded)
            {
                _systemIcon = FileAssociationService.Shared.GetIcon(Entry);
                _systemIconLoaded = true;
            }

            return _systemIcon;
        }
    }

    public bool HasSystemIcon => SystemIcon is not null;
    public bool ShowFolderGlyph => IsDirectory && !HasSystemIcon;
    public bool ShowFileGlyph => !IsDirectory && !HasSystemIcon;

    public string? DefaultProgram
    {
        get
        {
            if (!_defaultProgramLoaded)
            {
                _defaultProgram = FileAssociationService.Shared.GetDefaultProgram(Entry);
                _defaultProgramLoaded = true;
            }

            return _defaultProgram;
        }
    }

    public string DetailsToolTip => DefaultProgram is { Length: > 0 } program
        ? $"{FullPath}\nOpen with: {program}"
        : FullPath;
}
