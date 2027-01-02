using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceGitAttributesTests
{
    [Fact]
    public void A_repository_gets_the_merge_guard_written_once()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Root, ".git"));

        var written = TraceGitAttributes.EnsureMergeGuard(temp.Root);

        Assert.NotNull(written);
        var text = File.ReadAllText(Path.Combine(temp.Root, ".gitattributes"));
        Assert.True(TraceGitAttributes.Covers(text));
        foreach (var entry in TraceGitAttributes.Entries)
        {
            Assert.Contains(entry, text, StringComparison.Ordinal);
        }

        Assert.Null(TraceGitAttributes.EnsureMergeGuard(temp.Root));
    }

    [Fact]
    public void Existing_rules_are_kept_when_the_guard_is_appended()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".gitattributes", "*.png binary\n");

        var written = TraceGitAttributes.EnsureMergeGuard(temp.Root);

        Assert.NotNull(written);
        var text = File.ReadAllText(Path.Combine(temp.Root, ".gitattributes"));
        Assert.StartsWith("*.png binary", text, StringComparison.Ordinal);
        Assert.True(TraceGitAttributes.Covers(text));
    }

    [Fact]
    public void A_folder_that_is_not_a_repository_is_left_alone()
    {
        using var temp = new TempDirectory();

        Assert.Null(TraceGitAttributes.EnsureMergeGuard(temp.Root));
        Assert.False(File.Exists(Path.Combine(temp.Root, ".gitattributes")));
    }

    [Fact]
    public void A_commented_out_rule_does_not_count_as_covered()
    {
        var text = "# .polypane/trace/audit/** -text -diff merge=binary\n"
                   + string.Join('\n', TraceGitAttributes.Entries.Skip(1));

        Assert.False(TraceGitAttributes.Covers(text));
        Assert.True(TraceGitAttributes.Covers(string.Join('\n', TraceGitAttributes.Entries)));
    }

    [Fact]
    public void The_lock_wait_can_be_raised_per_project()
    {
        using var temp = new TempDirectory();
        Assert.Equal(
            TimeSpan.FromMilliseconds(TraceProjectLockSettings.DefaultWaitMilliseconds),
            TraceProjectLockSettings.Read(temp.Root));

        temp.WriteFile(".polypane/trace/lock.json", """{"waitMilliseconds":5000}""");
        Assert.Equal(TimeSpan.FromSeconds(5), TraceProjectLockSettings.Read(temp.Root));

        temp.WriteFile(".polypane/trace/lock.json", """{"waitMilliseconds": 999999}""");
        Assert.Equal(TimeSpan.FromSeconds(120), TraceProjectLockSettings.Read(temp.Root));

        temp.WriteFile(".polypane/trace/lock.json", "not json");
        Assert.Equal(
            TimeSpan.FromMilliseconds(TraceProjectLockSettings.DefaultWaitMilliseconds),
            TraceProjectLockSettings.Read(temp.Root));
    }
}
