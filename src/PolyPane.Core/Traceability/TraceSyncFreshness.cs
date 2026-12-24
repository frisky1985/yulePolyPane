namespace PolyPane.Core.Traceability;

/// <summary>
/// Describes how old the last connector sync is. The app uses it to flag a snapshot that
/// has gone stale, so "synced once, months ago" cannot be mistaken for "up to date".
/// </summary>
public static class TraceSyncFreshness
{
    public static readonly TimeSpan DefaultThreshold = TimeSpan.FromHours(24);

    public static bool IsStale(DateTimeOffset? lastSyncAt, DateTimeOffset now, TimeSpan threshold) =>
        lastSyncAt is null || now - lastSyncAt.Value >= threshold;

    /// <summary>Returns text such as <c>stale: last sync 3 d ago</c> or <c>synced 20 min ago</c>.</summary>
    public static string Describe(DateTimeOffset? lastSyncAt, DateTimeOffset now, TimeSpan threshold)
    {
        if (lastSyncAt is null)
        {
            return "never synced";
        }

        var age = now - lastSyncAt.Value;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        var text = age.TotalMinutes < 60
            ? $"{Math.Max(1, (int)age.TotalMinutes)} min"
            : age.TotalHours < 48
                ? $"{(int)age.TotalHours} h"
                : $"{(int)age.TotalDays} d";
        return IsStale(lastSyncAt, now, threshold)
            ? $"stale: last sync {text} ago"
            : $"synced {text} ago";
    }
}
