using CommunityToolkit.Mvvm.ComponentModel;
using PolyPane.App.Models;
using PolyPane.Core.Models;
using PolyPane.Core.Traceability;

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

/// <summary>
/// Values collected by the AI settings dialog. The key is handed to the encrypted key store
/// and never written to <c>ai.json</c>, logs or exports.
/// </summary>
public sealed record AiSettingsDraft
{
    public string BaseUrl { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string ApiKey { get; init; } = string.Empty;
    public bool HasStoredKey { get; init; }
}

public sealed partial class AiSettingsDialogViewModel : ObservableObject
{
    private readonly bool _hasStoredKey;

    public AiSettingsDialogViewModel(AiSettingsDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _hasStoredKey = draft.HasStoredKey;
        BaseUrl = draft.BaseUrl;
        Model = draft.Model;
    }

    public string Title => "AI settings";

    public string StoredKeyBadge => _hasStoredKey ? "Stored" : "Not stored";

    public string KeyHint => _hasStoredKey
        ? "A key is already stored. Leave this empty to keep it."
        : "Required unless the endpoint runs on this machine without authentication.";

    public string EndpointHint =>
        $"Saved to .polypane/trace/ai.json. The key is kept in {EncryptedAiKeyStore.ProtectionDescription} and never written to the project.";

    [ObservableProperty]
    private string _baseUrl;

    [ObservableProperty]
    private string _model;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _errorText = string.Empty;

    /// <summary>Returns null and fills <see cref="ErrorText"/> when the input is unusable.</summary>
    public AiSettingsDraft? TryCreateDraft()
    {
        var config = new AiProjectConfig
        {
            BaseUrl = BaseUrl.Trim(),
            Model = Model.Trim()
        };
        var problems = config.Validate();
        if (problems.Count > 0)
        {
            ErrorText = string.Join(" ", problems);
            return null;
        }

        var key = ApiKey.Trim();
        if (key.Length == 0 && !_hasStoredKey && !AiEndpoints.IsLoopback(config))
        {
            ErrorText = "Enter the API key, or point the base URL at a model server on this machine.";
            return null;
        }

        ErrorText = string.Empty;
        return new AiSettingsDraft
        {
            BaseUrl = config.BaseUrl,
            Model = config.Model,
            ApiKey = key,
            HasStoredKey = _hasStoredKey
        };
    }
}
