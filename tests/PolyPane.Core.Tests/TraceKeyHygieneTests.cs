using System.Diagnostics;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// A committed private key makes every signature reproducible by anyone with a clone, while the UI keeps
/// saying "verified". These tests pin the guard that catches it.
/// </summary>
public sealed class TraceKeyHygieneTests
{
    private static void Git(string root, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
    }

    [Theory]
    [InlineData(".polypane/trace/keys/")]
    [InlineData(".polypane/trace/keys")]
    [InlineData("/.polypane/trace/keys/")]
    [InlineData(".polypane")]
    [InlineData("*.pem")]
    public void An_ignore_rule_that_covers_the_key_directory_is_recognised(string entry)
    {
        Assert.True(TraceKeyHygiene.Covers($"bin/\n{entry}\n"));
    }

    [Fact]
    public void An_unrelated_ignore_file_does_not_count_as_covering_the_key()
    {
        Assert.False(TraceKeyHygiene.Covers("bin/\nobj/\n# .polypane/trace/keys/\n"));
        Assert.False(TraceKeyHygiene.Covers(string.Empty));
    }

    [Fact]
    public void Creating_a_key_appends_the_ignore_rule_once()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".gitignore", "bin/\nobj/\n");
        var store = new TraceApprovalStore(temp.Root);

        using var key = store.CreateLocalKey("zhang");
        var first = File.ReadAllText(Path.Combine(temp.Root, ".gitignore"));
        Assert.Contains(TraceKeyHygiene.IgnoreEntry, first, StringComparison.Ordinal);

        using var second = store.CreateLocalKey("zhang");
        var after = File.ReadAllText(Path.Combine(temp.Root, ".gitignore"));
        Assert.Equal(first, after);
    }

    [Fact]
    public void A_project_without_an_ignore_file_is_left_alone()
    {
        using var temp = new TempDirectory();
        var store = new TraceApprovalStore(temp.Root);

        using var key = store.CreateLocalKey("zhang");

        Assert.False(File.Exists(Path.Combine(temp.Root, ".gitignore")));
    }

    [Fact]
    public async Task A_key_that_is_not_tracked_but_ignored_reports_clean()
    {
        using var temp = new TempDirectory();
        Git(temp.Root, "init");
        temp.WriteFile(".gitignore", "bin/\n");
        using var key = new TraceApprovalStore(temp.Root).CreateLocalKey("zhang");

        var report = await TraceKeyHygiene.CheckAsync(temp.Root);

        Assert.True(report.HasLocalKey);
        Assert.True(report.GitAvailable);
        Assert.True(report.IsIgnored);
        Assert.False(report.IsTracked);
        Assert.True(report.IsClean);
        Assert.Empty(report.Text);
    }

    [Fact]
    public async Task A_committed_private_key_is_reported_as_exposed()
    {
        using var temp = new TempDirectory();
        Git(temp.Root, "init");
        using var key = new TraceApprovalStore(temp.Root).CreateLocalKey("zhang");
        Git(temp.Root, "add", "-f", ".polypane/trace/keys/local.pem");

        var report = await TraceKeyHygiene.CheckAsync(temp.Root);

        Assert.True(report.IsTracked);
        Assert.True(report.IsExposed);
        Assert.Contains("tracked by git", report.Text, StringComparison.Ordinal);

        var gate = await TraceGate.RunAsync(temp.Root);
        var finding = Assert.Single(gate.Findings, item => item.Code == "key.exposed");
        Assert.True(finding.IsError);
    }
}
