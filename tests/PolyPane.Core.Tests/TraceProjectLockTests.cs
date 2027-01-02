using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceProjectLockTests
{
    private static string LockPath(TempDirectory temp) => TraceProjectLock.PathOf(temp.Root);

    private static void WriteHolder(TempDirectory temp, string actor, int processId, string machine, DateTimeOffset at)
    {
        temp.WriteFile(
            ".polypane/trace/.lock",
            $$"""
              {"actor":"{{actor}}","purpose":"confirm SYSR-001","processId":{{processId}},"machine":"{{machine}}","at":"{{at.ToUniversalTime():O}}"}
              """);
    }

    [Fact]
    public async Task A_second_writer_is_told_who_holds_the_lock()
    {
        using var temp = new TempDirectory();
        using var first = await TraceProjectLock.AcquireAsync(temp.Root, "zhang", "confirm SYSR-001");
        Assert.True(File.Exists(LockPath(temp)));

        var conflict = await Assert.ThrowsAsync<TraceProjectLockException>(
            () => TraceProjectLock.AcquireAsync(temp.Root, "li", "confirm SYSR-001", TimeSpan.FromMilliseconds(200)));

        Assert.Equal("zhang", conflict.Holder?.Actor);
        Assert.Equal("confirm SYSR-001", conflict.Holder?.Purpose);
        Assert.Contains("zhang", conflict.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was written for li", conflict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Releasing_the_lock_removes_the_file()
    {
        using var temp = new TempDirectory();
        var token = await TraceProjectLock.AcquireAsync(temp.Root, "zhang", "confirm SYSR-001");
        token.Dispose();

        Assert.False(File.Exists(LockPath(temp)));
    }

    [Fact]
    public async Task A_lock_left_by_a_dead_process_is_broken_and_reported()
    {
        using var temp = new TempDirectory();
        WriteHolder(temp, "zhang", int.MaxValue, Environment.MachineName, DateTimeOffset.UtcNow);

        using var token = await TraceProjectLock.AcquireAsync(temp.Root, "li", "confirm SYSR-001");

        Assert.True(token.BrokeStaleLock);
        Assert.Equal("li", TraceProjectLock.ReadHolder(temp.Root)?.Actor);
    }

    [Fact]
    public async Task A_lock_held_by_another_machine_is_not_broken()
    {
        using var temp = new TempDirectory();
        WriteHolder(temp, "zhang", int.MaxValue, "build-agent-02", DateTimeOffset.UtcNow);

        var conflict = await Assert.ThrowsAsync<TraceProjectLockException>(
            () => TraceProjectLock.AcquireAsync(temp.Root, "li", "confirm SYSR-001", TimeSpan.FromMilliseconds(200)));

        Assert.Equal("build-agent-02", conflict.Holder?.Machine);
        Assert.Contains("build-agent-02", conflict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_foreign_lock_past_its_limit_is_broken()
    {
        using var temp = new TempDirectory();
        WriteHolder(temp, "zhang", 4242, "build-agent-02", DateTimeOffset.UtcNow.AddHours(-7));

        using var token = await TraceProjectLock.AcquireAsync(temp.Root, "li", "confirm SYSR-001");

        Assert.True(token.BrokeStaleLock);
    }

    [Fact]
    public async Task An_empty_lock_file_freshly_created_is_respected()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".polypane/trace/.lock", string.Empty);
        File.SetLastWriteTimeUtc(LockPath(temp), DateTime.UtcNow);

        await Assert.ThrowsAsync<TraceProjectLockException>(
            () => TraceProjectLock.AcquireAsync(temp.Root, "li", "confirm SYSR-001", TimeSpan.FromMilliseconds(150)));
    }

    [Fact]
    public async Task An_empty_lock_file_older_than_the_limit_is_broken()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(".polypane/trace/.lock", string.Empty);
        File.SetLastWriteTimeUtc(LockPath(temp), DateTime.UtcNow.AddMinutes(-5));

        using var token = await TraceProjectLock.AcquireAsync(temp.Root, "li", "confirm SYSR-001");

        Assert.True(token.BrokeStaleLock);
    }

    [Fact]
    public async Task A_writer_inside_a_held_scope_does_not_take_the_lock_again()
    {
        using var temp = new TempDirectory();

        var heldInsideScope = await TraceProjectLock.RunAsync(
            temp.Root,
            "zhang",
            "confirm SYSR-001",
            async () =>
            {
                using var nested = await TraceProjectLock.AcquireAsync(
                    temp.Root,
                    "zhang",
                    "audit requirement.confirm");
                return File.Exists(LockPath(temp));
            });

        Assert.True(heldInsideScope);
        Assert.False(File.Exists(LockPath(temp)));
    }
}
