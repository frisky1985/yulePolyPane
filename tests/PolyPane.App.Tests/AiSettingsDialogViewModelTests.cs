using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.App.Tests;

/// <summary>
/// The AI dialog asks for a provider first and fills the endpoint and model from the built-in
/// catalogue. These tests pin that behaviour plus the two cases that still need a typed address.
/// </summary>
public sealed class AiSettingsDialogViewModelTests
{
    private static AiSettingsDialogViewModel Create(
        AiSettingsDraft? draft = null,
        Func<AiProjectConfig, string?, CancellationToken, Task<AiProbeResult>>? probe = null) =>
        new(draft ?? new AiSettingsDraft(), probe);

    [Fact]
    public void Choosing_a_provider_fills_the_endpoint_and_the_model()
    {
        var viewModel = Create();

        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "deepseek");

        Assert.True(viewModel.IsProviderChosen);
        Assert.Equal("https://api.deepseek.com/v1", viewModel.BaseUrl);
        Assert.Equal("deepseek-chat", viewModel.Model);
        Assert.False(viewModel.IsAdvancedOpen);
        Assert.Equal("DeepSeek 深度求索", viewModel.ChosenProviderName);
    }

    [Fact]
    public void The_chosen_provider_is_written_to_the_saved_draft()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "zhipu");
        viewModel.ApiKey = "sk-test";

        var draft = viewModel.TryCreateDraft();

        Assert.NotNull(draft);
        Assert.Equal("zhipu", draft!.Provider);
        Assert.Equal("https://open.bigmodel.cn/api/paas/v4", draft.BaseUrl);
        Assert.Equal("glm-4.5", draft.Model);
    }

    [Theory]
    [InlineData("azure")]
    [InlineData("ark")]
    [InlineData("custom")]
    public void Providers_with_an_account_detail_in_the_url_open_the_advanced_fields(string providerId)
    {
        var viewModel = Create();

        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == providerId);

        Assert.True(viewModel.IsAdvancedOpen);
    }

    [Fact]
    public void Ordinary_providers_keep_the_advanced_fields_closed()
    {
        var viewModel = Create();

        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");

        Assert.False(viewModel.IsAdvancedOpen);
        Assert.Equal("https://api.openai.com/v1", viewModel.BaseUrl);
        Assert.Equal("gpt-4o", viewModel.Model);
    }

    [Fact]
    public void A_local_endpoint_can_be_saved_without_a_key()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "ollama");

        var draft = viewModel.TryCreateDraft();

        Assert.NotNull(draft);
        Assert.Equal(string.Empty, draft!.ApiKey);
    }

    [Fact]
    public void A_remote_endpoint_still_requires_a_key()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");

        var draft = viewModel.TryCreateDraft();

        Assert.Null(draft);
        Assert.Contains("API key", viewModel.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public void An_existing_configuration_reopens_on_its_provider()
    {
        var viewModel = Create(new AiSettingsDraft
        {
            BaseUrl = "https://api.moonshot.cn/v1",
            Model = "moonshot-v1-32k",
            HasStoredKey = true
        });

        Assert.True(viewModel.IsProviderChosen);
        Assert.Equal("月之暗面 Kimi", viewModel.ChosenProviderName);
        Assert.Equal("moonshot-v1-32k", viewModel.Model);
    }

    [Fact]
    public void Searching_narrows_the_list_and_keeps_group_headers_on_the_first_row()
    {
        var viewModel = Create();

        viewModel.ProviderFilter = "qwen";

        Assert.Contains(viewModel.VisibleProviders, option => option.Id == "dashscope");
        Assert.DoesNotContain(viewModel.VisibleProviders, option => option.Id == "openai");
        Assert.True(viewModel.VisibleProviders[0].IsGroupStart);
        Assert.Contains("match", viewModel.ProviderCountText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test_reports_a_successful_probe()
    {
        var viewModel = Create(probe: (_, _, _) => Task.FromResult(new AiProbeResult("deepseek-chat", 412)));
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "deepseek");
        viewModel.ApiKey = "sk-test";

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(viewModel.TestFailed);
        Assert.Contains("deepseek-chat", viewModel.TestResult, StringComparison.Ordinal);
        Assert.Contains("412", viewModel.TestResult, StringComparison.Ordinal);
        Assert.False(viewModel.IsTesting);
    }

    [Fact]
    public async Task Test_surfaces_the_service_error()
    {
        var viewModel = Create(probe: (_, _, _) =>
            Task.FromException<AiProbeResult>(new AiApiException(401, "AI request failed (401 Unauthorized): bad key")));
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");
        viewModel.ApiKey = "sk-wrong";

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(viewModel.TestFailed);
        Assert.Contains("401", viewModel.TestResult, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test_uses_the_stored_key_when_the_box_is_empty()
    {
        string? seen = null;
        var viewModel = Create(
            new AiSettingsDraft
            {
                Provider = "openai",
                BaseUrl = "https://api.openai.com/v1",
                Model = "gpt-4o",
                HasStoredKey = true,
                StoredKeyReader = _ => Task.FromResult<string?>("sk-stored")
            },
            (_, key, _) =>
            {
                seen = key;
                return Task.FromResult(new AiProbeResult("gpt-4o", 200));
            });

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.Equal("sk-stored", seen);
        Assert.False(viewModel.TestFailed);
    }

    [Fact]
    public void Changing_the_provider_brings_the_picker_back()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");

        viewModel.ChangeProviderCommand.Execute(null);

        Assert.False(viewModel.IsProviderChosen);
        Assert.Equal("https://api.openai.com/v1", viewModel.BaseUrl);
    }

    [Fact]
    public void The_draft_carries_the_project_scope_by_default()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");
        viewModel.ApiKey = "sk-test";

        Assert.Equal(AiKeyScope.Project, viewModel.TryCreateDraft()!.KeyScope);
    }

    [Fact]
    public void Choosing_the_session_scope_unchecks_the_shared_scope()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");
        viewModel.ApiKey = "sk-test";
        viewModel.ShareAcrossProjects = true;

        viewModel.SaveForSessionOnly = true;

        Assert.False(viewModel.ShareAcrossProjects);
        Assert.Equal(AiKeyScope.Session, viewModel.TryCreateDraft()!.KeyScope);
        Assert.Contains("memory only", viewModel.KeyScopeHint, StringComparison.Ordinal);
    }

    [Fact]
    public void Choosing_the_shared_scope_unchecks_the_session_scope()
    {
        var viewModel = Create();
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");
        viewModel.ApiKey = "sk-test";
        viewModel.SaveForSessionOnly = true;

        viewModel.ShareAcrossProjects = true;

        Assert.False(viewModel.SaveForSessionOnly);
        Assert.Equal(AiKeyScope.Shared, viewModel.TryCreateDraft()!.KeyScope);
        Assert.Contains("every project", viewModel.KeyScopeHint, StringComparison.Ordinal);
    }

    [Fact]
    public void The_session_scope_requires_a_typed_key()
    {
        var viewModel = Create(new AiSettingsDraft { HasStoredKey = true });
        viewModel.SelectedProviderOption = viewModel.ProviderOptions.First(option => option.Id == "openai");

        viewModel.SaveForSessionOnly = true;

        Assert.Null(viewModel.TryCreateDraft());
        Assert.Contains("for this session", viewModel.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public void Reopening_restores_the_scope_that_is_in_use()
    {
        var viewModel = Create(new AiSettingsDraft { HasStoredKey = true, KeyScope = AiKeyScope.Shared });

        Assert.True(viewModel.ShareAcrossProjects);
        Assert.False(viewModel.SaveForSessionOnly);
        Assert.Equal("Shared", viewModel.StoredKeyBadge);
    }

    /// <summary>
    /// Smoke test only: the headless harness does not run real layout, so this proves the XAML
    /// loads and the picker is bound, not that the dialog looks right.
    /// </summary>
    [AvaloniaFact]
    public void The_dialog_loads_the_provider_picker()
    {
        var viewModel = Create();
        var dialog = new AiSettingsDialog(viewModel);
        dialog.Show();

        try
        {
            var list = dialog.FindControl<ListBox>("ProviderList");

            Assert.NotNull(list);
            Assert.Equal(AiProviderCatalog.All.Count, list!.ItemCount);

            list.SelectedItem = viewModel.ProviderOptions.First(option => option.Id == "deepseek");
            Assert.True(viewModel.IsProviderChosen);
            Assert.Equal("deepseek-chat", viewModel.Model);
        }
        finally
        {
            dialog.Close();
        }
    }
}
