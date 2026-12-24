using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceSyncFreshnessTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_missing_sync_is_stale_and_reported_as_never_synced()
    {
        Assert.True(TraceSyncFreshness.IsStale(null, Now, TraceSyncFreshness.DefaultThreshold));
        Assert.Equal("never synced", TraceSyncFreshness.Describe(null, Now, TraceSyncFreshness.DefaultThreshold));
    }

    [Fact]
    public void A_recent_sync_is_fresh()
    {
        var last = Now.AddMinutes(-20);

        Assert.False(TraceSyncFreshness.IsStale(last, Now, TraceSyncFreshness.DefaultThreshold));
        Assert.Equal("synced 20 min ago", TraceSyncFreshness.Describe(last, Now, TraceSyncFreshness.DefaultThreshold));
    }

    [Fact]
    public void A_sync_older_than_the_threshold_is_stale()
    {
        var last = Now.AddDays(-3);

        Assert.True(TraceSyncFreshness.IsStale(last, Now, TraceSyncFreshness.DefaultThreshold));
        Assert.Equal("stale: last sync 3 d ago", TraceSyncFreshness.Describe(last, Now, TraceSyncFreshness.DefaultThreshold));
    }

    [Fact]
    public void Hours_are_used_between_one_and_two_days()
    {
        var last = Now.AddHours(-30);

        Assert.Equal("stale: last sync 30 h ago", TraceSyncFreshness.Describe(last, Now, TraceSyncFreshness.DefaultThreshold));
    }

    [Fact]
    public void A_future_timestamp_is_treated_as_just_now()
    {
        var last = Now.AddMinutes(5);

        Assert.False(TraceSyncFreshness.IsStale(last, Now, TraceSyncFreshness.DefaultThreshold));
        Assert.Equal("synced 1 min ago", TraceSyncFreshness.Describe(last, Now, TraceSyncFreshness.DefaultThreshold));
    }
}
