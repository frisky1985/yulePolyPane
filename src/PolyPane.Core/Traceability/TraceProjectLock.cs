using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>Who holds the project lock and why. Written into the lock file itself.</summary>
public sealed record TraceLockHolder
{
    [JsonPropertyName("actor")]
    public required string Actor { get; init; }

    [JsonPropertyName("purpose")]
    public required string Purpose { get; init; }

    [JsonPropertyName("processId")]
    public required int ProcessId { get; init; }

    [JsonPropertyName("machine")]
    public required string Machine { get; init; }

    [JsonPropertyName("at")]
    public required DateTimeOffset At { get; init; }
}

public sealed class TraceProjectLockException : InvalidOperationException
{
    public TraceProjectLockException(string lockPath, TraceLockHolder? holder, string message)
        : base(message)
    {
        LockPath = lockPath;
        Holder = holder;
    }

    public string LockPath { get; }

    /// <summary>The holder that was found, when the lock file could be read.</summary>
    public TraceLockHolder? Holder { get; }
}

/// <summary>
/// The handle returned by <see cref="TraceProjectLock.AcquireAsync"/>. Disposing releases the file;
/// a nested acquisition inside an already held scope returns a token that releases nothing.
/// </summary>
public sealed class TraceProjectLockToken : IDisposable
{
    private readonly string? _projectRoot;
    private readonly FileStream? _stream;
    private bool _disposed;

    internal TraceProjectLockToken(string? projectRoot, FileStream? stream, TraceLockHolder holder, bool brokeStaleLock)
    {
        _projectRoot = projectRoot;
        _stream = stream;
        Holder = holder;
        BrokeStaleLock = brokeStaleLock;
    }

    public TraceLockHolder Holder { get; }

    /// <summary>True when this acquisition removed a lock whose owner was already gone.</summary>
    public bool BrokeStaleLock { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_projectRoot is null || _stream is null)
        {
            return;
        }

        TraceProjectLock.Release(_projectRoot, _stream);
    }
}

/// <summary>
/// One lock per project, because the audit chain is a single sequence shared by every writer.
/// Writers take it, do their read-modify-write, and let it go: two confirmations racing on the same
/// requirement would otherwise drop a decision and leave a chain that can never verify again.
///
/// The lock is a file created with <see cref="FileMode.CreateNew"/>. That is the only primitive
/// available here that is atomic without a daemon; it also keeps the evidence auditable, because a
/// stale file names the process that left it behind.
/// </summary>
public static class TraceProjectLock
{
    private static readonly AsyncLocal<HashSet<string>?> Held = new();

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    /// <summary>A lock older than this is broken even if its process still looks alive.</summary>
    private static readonly TimeSpan HungOwnerLimit = TimeSpan.FromMinutes(30);

    /// <summary>A lock file that is empty (crash between create and write) is broken after this.</summary>
    private static readonly TimeSpan EmptyFileLimit = TimeSpan.FromMinutes(2);

    /// <summary>Cross-machine holders cannot be probed, so they are only broken when clearly abandoned.</summary>
    private static readonly TimeSpan ForeignHolderLimit = TimeSpan.FromHours(6);

    public static string DirectoryOf(string projectRoot) =>
        Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace");

    public static string PathOf(string projectRoot) => Path.Combine(DirectoryOf(projectRoot), ".lock");

    /// <summary>Reads the current holder without taking the lock. Null when the file is absent or unreadable.</summary>
    public static TraceLockHolder? ReadHolder(string projectRoot)
    {
        var path = PathOf(projectRoot);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(text)
                ? null
                : JsonSerializer.Deserialize<TraceLockHolder>(text, SerializerOptions);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Takes the project lock, waiting at most <paramref name="wait"/> (1.5s by default). A holder
    /// that is gone is cleared and the acquisition succeeds, with
    /// <see cref="TraceProjectLockToken.BrokeStaleLock"/> set. Anything else throws with the holder
    /// in the message, because a caller who cannot write deserves to know who is in the way.
    ///
    /// Use this for a single write. An operation that calls other writers (a confirmation appends a
    /// record and extends the audit chain) has to use <see cref="RunAsync{T}"/> instead, because a
    /// scope opened here is not visible to the caller's continuation.
    /// </summary>
    public static async Task<TraceProjectLockToken> AcquireAsync(
        string projectRoot,
        string actor,
        string purpose,
        TimeSpan? wait = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);

        if (Held.Value?.Contains(root) == true)
        {
            return new TraceProjectLockToken(null, null, HolderOf(actor, purpose), brokeStaleLock: false);
        }

        var acquired = await AcquireFileAsync(root, actor, purpose, wait, cancellationToken).ConfigureAwait(false);
        return new TraceProjectLockToken(root, acquired.Stream, acquired.Holder, acquired.BrokeStaleLock);
    }

    /// <summary>
    /// Runs <paramref name="body"/> while holding the project lock, so writers it calls in turn are
    /// already inside the scope. The scope is registered on this method's own execution context,
    /// which is why nesting works here and not through <see cref="AcquireAsync"/>.
    /// </summary>
    public static async Task<T> RunAsync<T>(
        string projectRoot,
        string actor,
        string purpose,
        Func<Task<T>> body,
        TimeSpan? wait = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(body);
        var root = Path.GetFullPath(projectRoot);

        if (Held.Value?.Contains(root) == true)
        {
            return await body().ConfigureAwait(false);
        }

        var acquired = await AcquireFileAsync(root, actor, purpose, wait, cancellationToken).ConfigureAwait(false);
        var registration = Held.Value ??= new HashSet<string>(StringComparer.Ordinal);
        registration.Add(root);
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            registration.Remove(root);
            Release(root, acquired.Stream);
        }
    }

    private static async Task<(FileStream Stream, TraceLockHolder Holder, bool BrokeStaleLock)> AcquireFileAsync(
        string root,
        string actor,
        string purpose,
        TimeSpan? wait,
        CancellationToken cancellationToken)
    {
        var path = PathOf(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var deadline = DateTimeOffset.UtcNow + (wait ?? TraceProjectLockSettings.Read(root));
        var brokeStaleLock = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    // Sharing reads lets a waiting writer name the holder instead of guessing, while
                    // still refusing a second CreateNew on every platform.
                    FileShare.Read,
                    bufferSize: 512,
                    FileOptions.None);
                var mine = HolderOf(actor, purpose);
                try
                {
                    await stream
                        .WriteAsync(JsonSerializer.SerializeToUtf8Bytes(mine, SerializerOptions), cancellationToken)
                        .ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                    TryDelete(path);
                    throw;
                }

                return (stream, mine, brokeStaleLock);
            }
            catch (IOException)
            {
                // The lock is taken, or was taken and released between the attempt and this check.
                var exists = File.Exists(path);
                var holder = exists ? ReadHolder(root) : null;
                if (exists && TryBreakStale(path, holder, out _))
                {
                    brokeStaleLock = true;
                    continue;
                }

                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new TraceProjectLockException(path, holder, Describe(holder, actor));
                }

                await Task.Delay(40, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static void Release(string projectRoot, FileStream stream)
    {
        var root = Path.GetFullPath(projectRoot);
        Held.Value?.Remove(root);
        var path = PathOf(root);
        try
        {
            stream.Dispose();
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static TraceLockHolder HolderOf(string actor, string purpose) => new()
    {
        Actor = string.IsNullOrWhiteSpace(actor) ? Environment.UserName : actor.Trim(),
        Purpose = purpose,
        ProcessId = Environment.ProcessId,
        Machine = Environment.MachineName,
        At = DateTimeOffset.UtcNow
    };

    private static bool TryBreakStale(string path, TraceLockHolder? holder, out string reason)
    {
        reason = string.Empty;
        if (!File.Exists(path))
        {
            return true;
        }

        if (holder is null)
        {
            // The file exists but says nothing: a crash between create and write, or a foreign tool.
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < EmptyFileLimit)
            {
                return false;
            }

            reason = "the lock file was never filled in";
            return TryDelete(path);
        }

        var age = DateTimeOffset.UtcNow - holder.At.ToUniversalTime();
        if (string.Equals(holder.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            if (!IsProcessAlive(holder.ProcessId))
            {
                reason = $"process {holder.ProcessId} is gone";
                return TryDelete(path);
            }

            if (age > HungOwnerLimit)
            {
                reason = $"process {holder.ProcessId} held it for {age.TotalMinutes:F0} minutes";
                return TryDelete(path);
            }

            return false;
        }

        if (age > ForeignHolderLimit)
        {
            reason = $"{holder.Machine} held it for {age.TotalHours:F0} hours";
            return TryDelete(path);
        }

        return false;
    }

    private static string Describe(TraceLockHolder? holder, string actor)
    {
        if (holder is null)
        {
            return $"Another session is writing to this project, so nothing was written for {actor}. "
                   + "Wait for it to finish and try again.";
        }

        var since = holder.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        return $"'{holder.Actor}' is writing to this project ({holder.Purpose}, process {holder.ProcessId} "
               + $"on {holder.Machine}) since {since}, so nothing was written for {actor}. "
               + "Wait for that session to finish and try again.";
    }

    private static bool IsProcessAlive(int processId)
    {
        if (processId <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
