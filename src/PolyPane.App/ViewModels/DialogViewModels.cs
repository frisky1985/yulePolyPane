using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

    /// <summary>Catalogue id of the chosen provider, stored as readability metadata only.</summary>
    public string Provider { get; init; } = string.Empty;

    /// <summary>Where the key currently lives, and where a new one should go.</summary>
    public AiKeyScope KeyScope { get; init; } = AiKeyScope.Project;

    /// <summary>
    /// Reads the already stored key so <c>Test</c> works before the user retypes it.
    /// Null when no key store is available in this context.
    /// </summary>
    public Func<CancellationToken, Task<string?>>? StoredKeyReader { get; init; }
}

/// <summary>One row of the built-in provider picker.</summary>
public sealed partial class AiProviderOptionViewModel : ObservableObject
{
    public AiProviderOptionViewModel(AiProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Provider = provider;
        AccentBrush = new SolidColorBrush(Color.Parse(provider.Accent));
    }

    public AiProvider Provider { get; }

    public string Id => Provider.Id;
    public string Name => Provider.Name;
    public string Group => Provider.Group;
    public string BaseUrl => Provider.BaseUrl;
    public string Note => Provider.Note;
    public string Initial => Provider.Initial;
    public IBrush AccentBrush { get; }
    public string Summary => $"{Provider.BaseUrl} · {Provider.Models.FirstOrDefault() ?? "custom model"}";

    public bool HasNote => Provider.Note.Length > 0;

    /// <summary>Set by the view model so each group prints its title once.</summary>
    [ObservableProperty]
    private bool _isGroupStart;

    [ObservableProperty]
    private bool _isSelected;

    public bool Matches(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        var needle = filter.Trim();
        return Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
               Id.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
               Provider.BaseUrl.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
               Provider.Models.Any(model => model.Contains(needle, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed partial class AiSettingsDialogViewModel : ObservableObject
{
    private readonly bool _hasStoredKey;
    private readonly Func<AiProjectConfig, string?, CancellationToken, Task<AiProbeResult>> _probe;
    private readonly Func<CancellationToken, Task<string?>>? _storedKeyReader;
    private AiProvider? _provider;
    private bool _applyingProvider;

    public AiSettingsDialogViewModel(
        AiSettingsDraft draft,
        Func<AiProjectConfig, string?, CancellationToken, Task<AiProbeResult>>? probe = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _hasStoredKey = draft.HasStoredKey;
        _storedKeyReader = draft.StoredKeyReader;
        _probe = probe ?? AiConnectionProbe.ProbeAsync;
        BaseUrl = draft.BaseUrl;
        Model = draft.Model;

        foreach (var provider in AiProviderCatalog.All)
        {
            ProviderOptions.Add(new AiProviderOptionViewModel(provider));
        }

        var matched = AiProviderCatalog.Match(draft.Provider, draft.BaseUrl);
        if (matched is not null)
        {
            ApplyProvider(matched, keepEndpoint: true);
        }

        // A session or shared key is what the user chose last time; reopen on the same answer
        // instead of silently downgrading to the project slot.
        SaveForSessionOnly = draft.KeyScope == AiKeyScope.Session;
        ShareAcrossProjects = draft.KeyScope == AiKeyScope.Shared;

        RefreshProviderFilter();
        RefreshModelOptions();
    }

    public string Title => "AI settings";

    public ObservableCollection<AiProviderOptionViewModel> ProviderOptions { get; } = [];

    /// <summary>Providers left after filtering; the picker binds to this.</summary>
    public ObservableCollection<AiProviderOptionViewModel> VisibleProviders { get; } = [];

    public ObservableCollection<string> ModelOptions { get; } = [];

    public string StoredKeyBadge => !_hasStoredKey
        ? "Not stored"
        : ChosenScope switch
        {
            AiKeyScope.Session => "Session only",
            AiKeyScope.Shared => "Shared",
            _ => "Stored"
        };

    /// <summary>The scope a saved key would use right now.</summary>
    public AiKeyScope ChosenScope => SaveForSessionOnly
        ? AiKeyScope.Session
        : ShareAcrossProjects ? AiKeyScope.Shared : AiKeyScope.Project;

    public string KeyScopeHint => ChosenScope switch
    {
        AiKeyScope.Session => "Kept in memory only. PolyPane forgets it when the process exits; a key already stored for this project is left untouched.",
        AiKeyScope.Shared => $"Kept in {AiKeyStores.DescribeProtection()} once for every project on this machine. A project that stores its own key still wins.",
        _ => $"Kept in {AiKeyStores.DescribeProtection()} for this project only."
    };

    public string EndpointHint =>
        $"Saved to .polypane/trace/ai.json. The key is kept in {AiKeyStores.DescribeProtection()} and never written to the project.";

    public bool IsProviderChosen => _provider is not null;

    public bool HasTestResult => TestResult.Length > 0;

    public bool HasModelOptions => ModelOptions.Count > 0;

    public string ChosenProviderName => _provider?.Name ?? string.Empty;

    public string ChosenProviderSummary => _provider is null
        ? string.Empty
        : string.IsNullOrWhiteSpace(BaseUrl) ? "custom endpoint" : $"{BaseUrl} · {Model}";

    public string Initial => _provider?.Initial ?? "?";

    public IBrush AccentBrush => new SolidColorBrush(Color.Parse(_provider?.Accent ?? "#8a8a8a"));

    public string ProviderFilterHint => "Search providers — deepseek, qwen, local…";

    [ObservableProperty]
    private string _baseUrl = string.Empty;

    [ObservableProperty]
    private string _model = string.Empty;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _providerFilter = string.Empty;

    [ObservableProperty]
    private string _providerCountText = string.Empty;

    [ObservableProperty]
    private AiProviderOptionViewModel? _selectedProviderOption;

    [ObservableProperty]
    private string? _selectedModelOption;

    [ObservableProperty]
    private bool _isAdvancedOpen;

    [ObservableProperty]
    private string _errorText = string.Empty;

    [ObservableProperty]
    private string _testResult = string.Empty;

    [ObservableProperty]
    private bool _testFailed;

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    private bool _saveForSessionOnly;

    [ObservableProperty]
    private bool _shareAcrossProjects;

    partial void OnSaveForSessionOnlyChanged(bool value)
    {
        if (value)
        {
            ShareAcrossProjects = false;
        }

        OnPropertyChanged(nameof(KeyScopeHint));
        OnPropertyChanged(nameof(StoredKeyBadge));
    }

    partial void OnShareAcrossProjectsChanged(bool value)
    {
        if (value)
        {
            SaveForSessionOnly = false;
        }

        OnPropertyChanged(nameof(KeyScopeHint));
        OnPropertyChanged(nameof(StoredKeyBadge));
    }

    public string KeyHint => _hasStoredKey
        ? "A key is already stored. Leave this empty to keep it."
        : _provider is not null && Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback
            ? "This endpoint runs on this machine, so the key can stay empty."
            : "Stored in an owner-only file in your profile, never in the project.";

    partial void OnProviderFilterChanged(string value) => RefreshProviderFilter();

    partial void OnSelectedProviderOptionChanged(AiProviderOptionViewModel? value)
    {
        if (value is null || _applyingProvider)
        {
            return;
        }

        ApplyProvider(value.Provider, keepEndpoint: false);
    }

    partial void OnSelectedModelOptionChanged(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            Model = value;
        }
    }

    partial void OnBaseUrlChanged(string value)
    {
        OnPropertyChanged(nameof(ChosenProviderSummary));
        OnPropertyChanged(nameof(KeyHint));
    }

    partial void OnModelChanged(string value) => OnPropertyChanged(nameof(ChosenProviderSummary));

    partial void OnApiKeyChanged(string value) => OnPropertyChanged(nameof(CanSave));

    partial void OnTestResultChanged(string value) => OnPropertyChanged(nameof(HasTestResult));

    /// <summary>Fills endpoint and model from the catalogue, then leaves only the key to type.</summary>
    private void ApplyProvider(AiProvider provider, bool keepEndpoint)
    {
        _provider = provider;
        if (!keepEndpoint || string.IsNullOrWhiteSpace(BaseUrl))
        {
            BaseUrl = provider.BaseUrl;
        }

        if (!keepEndpoint || string.IsNullOrWhiteSpace(Model))
        {
            Model = provider.Models.FirstOrDefault() ?? string.Empty;
        }

        // Azure and Volcengine bake an account detail into the address, so those two open the
        // advanced fields instead of pretending a key is all that is missing.
        IsAdvancedOpen = provider.RequiresEndpoint;
        _applyingProvider = true;
        try
        {
            SelectedProviderOption = ProviderOptions.FirstOrDefault(option => option.Id == provider.Id);
            foreach (var option in ProviderOptions)
            {
                option.IsSelected = option.Id == provider.Id;
            }

            RefreshModelOptions();
            SelectedModelOption = provider.Models.Contains(Model) ? Model : null;
        }
        finally
        {
            _applyingProvider = false;
        }
        ProviderFilter = string.Empty;
        ErrorText = string.Empty;
        TestResult = string.Empty;
        TestFailed = false;
        OnPropertyChanged(nameof(IsProviderChosen));
        OnPropertyChanged(nameof(ChosenProviderName));
        OnPropertyChanged(nameof(ChosenProviderSummary));
        OnPropertyChanged(nameof(Initial));
        OnPropertyChanged(nameof(AccentBrush));
        OnPropertyChanged(nameof(KeyHint));
        OnPropertyChanged(nameof(CanSave));
    }

    /// <summary>Goes back to the picker without losing the typed endpoint.</summary>
    [RelayCommand]
    private void ChangeProvider()
    {
        _provider = null;
        SelectedProviderOption = null;
        SelectedModelOption = null;
        TestResult = string.Empty;
        TestFailed = false;
        RefreshProviderFilter();
        OnPropertyChanged(nameof(IsProviderChosen));
        OnPropertyChanged(nameof(ChosenProviderName));
        OnPropertyChanged(nameof(ChosenProviderSummary));
        OnPropertyChanged(nameof(CanSave));
    }

    [RelayCommand]
    private void SelectModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return;
        }

        Model = model;
        SelectedModelOption = model;
    }

    private void RefreshProviderFilter()
    {
        VisibleProviders.Clear();
        string? lastGroup = null;
        foreach (var option in ProviderOptions.Where(option => option.Matches(ProviderFilter)))
        {
            option.IsGroupStart = !string.Equals(option.Group, lastGroup, StringComparison.Ordinal);
            lastGroup = option.Group;
            VisibleProviders.Add(option);
        }

        ProviderCountText = VisibleProviders.Count == ProviderOptions.Count
            ? $"{ProviderOptions.Count} built in"
            : $"{VisibleProviders.Count} of {ProviderOptions.Count} match";
    }

    private void RefreshModelOptions()
    {
        ModelOptions.Clear();
        foreach (var model in _provider?.Models ?? [])
        {
            ModelOptions.Add(model);
        }

        OnPropertyChanged(nameof(HasModelOptions));
    }

    /// <summary>Save is allowed once an endpoint and model are present and a key is known.</summary>
    public bool CanSave =>
        Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out _) &&
        !string.IsNullOrWhiteSpace(Model) &&
        (ApiKey.Trim().Length > 0 || _hasStoredKey || EndsOnThisMachine);

    private bool EndsOnThisMachine =>
        Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback;

    /// <summary>Sends one minimal request so a wrong key or model is caught before saving.</summary>
    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (IsTesting)
        {
            return;
        }

        var config = new AiProjectConfig { BaseUrl = BaseUrl.Trim(), Model = Model.Trim() };
        var problems = config.Validate();
        if (problems.Count > 0)
        {
            TestResult = string.Join(" ", problems);
            TestFailed = true;
            return;
        }

        IsTesting = true;
        TestFailed = false;
        TestResult = $"Testing {config.Model}…";
        try
        {
            var key = ApiKey.Trim();
            if (key.Length == 0 && _storedKeyReader is not null)
            {
                key = (await _storedKeyReader(CancellationToken.None).ConfigureAwait(true))?.Trim() ?? string.Empty;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var result = await _probe(
                    config,
                    key.Length == 0 ? null : key,
                    timeout.Token)
                .ConfigureAwait(true);
            TestResult = $"OK · {result.Model} answered in {result.ElapsedMilliseconds} ms";
            TestFailed = false;
        }
        catch (OperationCanceledException)
        {
            TestResult = "The endpoint did not answer within 20 seconds.";
            TestFailed = true;
        }
        catch (AiApiException exception)
        {
            TestResult = exception.Message;
            TestFailed = true;
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or ArgumentException)
        {
            TestResult = exception.Message;
            TestFailed = true;
        }
        finally
        {
            IsTesting = false;
        }
    }

    /// <summary>Returns null and fills <see cref="ErrorText"/> when the input is unusable.</summary>
    public AiSettingsDraft? TryCreateDraft()
    {
        var config = new AiProjectConfig
        {
            Provider = _provider?.Id ?? string.Empty,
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
        if (SaveForSessionOnly && key.Length == 0)
        {
            ErrorText = "Enter the key you want to use for this session.";
            return null;
        }

        if (key.Length == 0 && !_hasStoredKey && !AiEndpoints.IsLoopback(config))
        {
            ErrorText = "Enter the API key, or point the base URL at a model server on this machine.";
            return null;
        }

        ErrorText = string.Empty;
        return new AiSettingsDraft
        {
            Provider = config.Provider,
            BaseUrl = config.BaseUrl,
            Model = config.Model,
            ApiKey = key,
            HasStoredKey = _hasStoredKey,
            KeyScope = ChosenScope
        };
    }
}
