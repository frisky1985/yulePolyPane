using CommunityToolkit.Mvvm.ComponentModel;
using PolyPane.App.Models;
using PolyPane.Core.Models;

namespace PolyPane.App.ViewModels;

public sealed partial class InputDialogViewModel : ObservableObject
{
    public InputDialogViewModel(string title, string prompt, string initialValue)
    {
        Title = title;
        Prompt = prompt;
        Value = initialValue;
    }

    public string Title { get; }
    public string Prompt { get; }

    [ObservableProperty]
    private string _value;
}

public sealed class MessageDialogViewModel
{
    public MessageDialogViewModel(string title, string message, string confirmText, string cancelText)
    {
        Title = title;
        Message = message;
        ConfirmText = confirmText;
        CancelText = cancelText;
    }

    public string Title { get; }
    public string Message { get; }
    public string ConfirmText { get; }
    public string CancelText { get; }
}

public sealed partial class ConflictDialogViewModel : ObservableObject
{
    public ConflictDialogViewModel(FileConflict conflict)
    {
        Conflict = conflict;
        SourcePath = conflict.SourcePath;
        DestinationPath = conflict.DestinationPath;
        ItemKind = conflict.IsDirectory ? "Folder" : "File";
        NewName = SuggestName(conflict.SourcePath, conflict.IsDirectory);
    }

    public FileConflict Conflict { get; }
    public string SourcePath { get; }
    public string DestinationPath { get; }
    public string ItemKind { get; }

    [ObservableProperty]
    private string _newName;

    [ObservableProperty]
    private bool _applyToAll;

    [ObservableProperty]
    private string? _validationMessage;

    private static string SuggestName(string path, bool isDirectory)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (isDirectory || string.IsNullOrEmpty(name))
        {
            return name + " - copy";
        }

        var extension = Path.GetExtension(name);
        return $"{Path.GetFileNameWithoutExtension(name)} - copy{extension}";
    }
}

public sealed partial class TargetDialogViewModel : ObservableObject
{
    public TargetDialogViewModel(IReadOnlyList<PaneTarget> targets)
    {
        Targets = targets;
        SelectedTarget = targets.FirstOrDefault();
    }

    public IReadOnlyList<PaneTarget> Targets { get; }

    [ObservableProperty]
    private PaneTarget? _selectedTarget;
}
