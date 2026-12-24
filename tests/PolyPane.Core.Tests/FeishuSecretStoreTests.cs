using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class FeishuSecretStoreTests
{
    [Fact]
    public async Task File_secret_round_trips_with_owner_only_permissions()
    {
        using var temp = new TempDirectory();
        var store = new FileFeishuSecretStore(temp.Root);

        await store.SetSecretAsync("cli_test", "app-secret");

        Assert.Equal("app-secret", await store.GetSecretAsync("cli_test"));
        var path = FileFeishuSecretStore.GetPath(temp.Root);
        Assert.Equal(Path.Combine(temp.Root, ".polypane", "trace", "feishu-secret"), path);
        Assert.True(File.Exists(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        Assert.Null(store.PermissionWarning);

        await store.RemoveSecretAsync("cli_test");

        Assert.False(File.Exists(path));
        Assert.Null(await store.GetSecretAsync("cli_test"));
    }

    [Fact]
    public async Task File_store_keeps_reading_but_warns_about_loose_permissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var store = new FileFeishuSecretStore(temp.Root);
        await store.SetSecretAsync("cli_test", "app-secret");
        var path = FileFeishuSecretStore.GetPath(temp.Root);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        Assert.Equal("app-secret", await store.GetSecretAsync("cli_test"));
        var warning = Assert.IsType<string>(store.PermissionWarning);
        Assert.Contains("chmod 600", warning, StringComparison.Ordinal);
        Assert.Contains(path, warning, StringComparison.Ordinal);

        await store.GetSecretAsync("cli_test");
        Assert.Equal(warning, store.PermissionWarning);
    }

    [Fact]
    public async Task Environment_store_reads_the_configured_variable_and_rejects_writes()
    {
        var previous = Environment.GetEnvironmentVariable(EnvironmentFeishuSecretStore.VariableName);
        try
        {
            Environment.SetEnvironmentVariable(EnvironmentFeishuSecretStore.VariableName, "from-env");
            var store = new EnvironmentFeishuSecretStore();

            Assert.Equal("from-env", await store.GetSecretAsync("cli_test"));
            await Assert.ThrowsAsync<NotSupportedException>(() => store.SetSecretAsync("cli_test", "x"));
            await Assert.ThrowsAsync<NotSupportedException>(() => store.RemoveSecretAsync("cli_test"));

            Environment.SetEnvironmentVariable(EnvironmentFeishuSecretStore.VariableName, null);
            Assert.Null(await store.GetSecretAsync("cli_test"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvironmentFeishuSecretStore.VariableName, previous);
        }
    }

    [Fact]
    public async Task Layered_store_reads_from_the_first_source_and_writes_to_the_last()
    {
        using var temp = new TempDirectory();
        var environment = new InMemoryFeishuSecretStore();
        await environment.SetSecretAsync("cli_test", "from-env");
        var file = new FileFeishuSecretStore(temp.Root);
        await file.SetSecretAsync("cli_test", "from-file");
        var layered = new LayeredFeishuSecretStore(environment, file);

        Assert.Equal("from-env", await layered.GetSecretAsync("cli_test"));

        await layered.SetSecretAsync("cli_test", "written");
        Assert.Equal("written", await file.GetSecretAsync("cli_test"));
        Assert.Equal("from-env", await environment.GetSecretAsync("cli_test"));

        await layered.RemoveSecretAsync("cli_test");
        Assert.Null(await file.GetSecretAsync("cli_test"));
        Assert.Equal("from-env", await layered.GetSecretAsync("cli_test"));
    }

    [Fact]
    public void Project_secret_store_follows_the_platform_rule()
    {
        using var temp = new TempDirectory();

        var store = FeishuSecretStores.CreateForProject(temp.Root);

        if (OperatingSystem.IsWindows())
        {
            Assert.IsType<DpapiFeishuSecretStore>(store);
        }
        else
        {
            Assert.IsType<LayeredFeishuSecretStore>(store);
        }
    }
}
