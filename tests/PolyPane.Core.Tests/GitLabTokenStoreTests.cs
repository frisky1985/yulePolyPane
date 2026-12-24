using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GitLabTokenStoreTests
{
    [Fact]
    public async Task The_token_file_round_trips_and_is_owner_only()
    {
        using var temp = new TempDirectory();
        var store = new FileGitLabTokenStore(temp.Root);

        await store.SetTokenAsync("  glpat-secret  ");

        Assert.Equal("glpat-secret", await store.GetTokenAsync());
        Assert.True(File.Exists(FileGitLabTokenStore.GetPath(temp.Root)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(FileGitLabTokenStore.GetPath(temp.Root)));
        }

        await store.RemoveTokenAsync();

        Assert.Null(await store.GetTokenAsync());
        Assert.False(File.Exists(FileGitLabTokenStore.GetPath(temp.Root)));
    }

    [Fact]
    public async Task The_environment_store_is_read_only()
    {
        var store = new EnvironmentGitLabTokenStore();

        await Assert.ThrowsAsync<NotSupportedException>(() => store.SetTokenAsync("token"));
        await Assert.ThrowsAsync<NotSupportedException>(() => store.RemoveTokenAsync());
    }

    [Fact]
    public async Task The_environment_store_reads_and_trims_the_variable()
    {
        var previous = Environment.GetEnvironmentVariable(EnvironmentGitLabTokenStore.VariableName);
        try
        {
            Environment.SetEnvironmentVariable(EnvironmentGitLabTokenStore.VariableName, "  glpat-env  ");
            var store = new EnvironmentGitLabTokenStore();

            Assert.Equal("glpat-env", await store.GetTokenAsync());
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvironmentGitLabTokenStore.VariableName, previous);
        }
    }

    [Fact]
    public async Task The_layered_store_reads_the_first_hit_and_writes_the_last()
    {
        var first = new InMemoryGitLabTokenStore("first");
        var second = new InMemoryGitLabTokenStore("second");
        var layered = new LayeredGitLabTokenStore(first, second);

        Assert.Equal("first", await layered.GetTokenAsync());

        await layered.SetTokenAsync("written");
        Assert.Equal("written", await second.GetTokenAsync());
        Assert.Equal("first", await first.GetTokenAsync());
    }

    [Fact]
    public void A_config_without_a_project_or_kinds_lists_its_problems()
    {
        var problems = new GitLabProjectConfig().Validate();

        Assert.Contains(problems, problem => problem.Contains("project", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("label", StringComparison.Ordinal));
    }

    [Fact]
    public void A_config_with_a_non_http_url_is_rejected()
    {
        var problems = (GitLabSyncTests.CreateConfig() with { BaseUrl = "gitlab.example.com" }).Validate();

        Assert.Contains(problems, problem => problem.Contains("URL", StringComparison.Ordinal));
    }

    [Fact]
    public void An_instance_under_a_sub_path_keeps_its_prefix()
    {
        var config = GitLabSyncTests.CreateConfig() with { BaseUrl = "https://host/gitlab/" };

        Assert.Equal("https://host/gitlab/api/v4/", GitLabEndpoints.ResolveRoot(config).AbsoluteUri);
    }
}
