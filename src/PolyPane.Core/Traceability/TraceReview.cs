using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public enum TraceReviewStatus
{
    Open,
    Closed
}

public enum TraceReviewCommentKind
{
    Comment,
    Concern,
    Decision
}

public enum TraceReviewOutcome
{
    Accepted,
    AcceptedWithFollowUp,
    ReworkRequired,
    NoConclusion
}

public sealed record TraceReviewComment
{
    public required string Id { get; init; }
    public string ItemId { get; init; } = string.Empty;
    public required string Author { get; init; }
    public required DateTimeOffset At { get; init; }
    public required string Text { get; init; }
    public required TraceReviewCommentKind Kind { get; init; }
}

public sealed record TraceReviewConclusion
{
    public required TraceReviewOutcome Outcome { get; init; }
    public string Notes { get; init; } = string.Empty;
}

/// <summary>
/// A review session anchored to a frozen baseline. It records who said what about
/// which items and the final conclusion; it is not an approval or a signature.
/// </summary>
public sealed record TraceReviewSession
{
    public int FormatVersion { get; init; } = 1;
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string BaselineId { get; init; }
    public required string BaselineContentHash { get; init; }
    public IReadOnlyList<string> ItemIds { get; init; } = [];
    public required TraceReviewStatus Status { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string CreatedBy { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public string ClosedBy { get; init; } = string.Empty;
    public IReadOnlyList<TraceReviewComment> Comments { get; init; } = [];
    public TraceReviewConclusion? Conclusion { get; init; }
    public string ClosedContentHash { get; init; } = string.Empty;

    [JsonIgnore]
    public bool IsOpen => Status == TraceReviewStatus.Open;

    /// <summary>An empty scope means the review covers the whole baseline.</summary>
    [JsonIgnore]
    public bool CoversWholeBaseline => ItemIds.Count == 0;
}

public static class TraceReview
{
    public static TraceReviewSession Create(
        string title,
        TraceBaseline baseline,
        IReadOnlyList<string>? itemIds,
        string author,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (title.Trim().Length > 120)
        {
            throw new ArgumentException("Review title must be 120 characters or fewer.", nameof(title));
        }

        ArgumentNullException.ThrowIfNull(baseline);
        if (!TraceBaselineHasher.Verify(baseline))
        {
            throw new InvalidDataException(
                $"Baseline '{baseline.BaselineId}' failed its integrity check and cannot anchor a review.");
        }

        var scope = NormalizeScope(baseline, itemIds);
        return new TraceReviewSession
        {
            Id = $"RV-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}",
            Title = title.Trim(),
            BaselineId = baseline.BaselineId,
            BaselineContentHash = baseline.ContentHash,
            ItemIds = scope,
            Status = TraceReviewStatus.Open,
            CreatedAt = now,
            CreatedBy = RequireAuthor(author)
        };
    }

    public static TraceReviewSession AddComment(
        TraceReviewSession session,
        TraceBaseline baseline,
        string? itemId,
        TraceReviewCommentKind kind,
        string text,
        string author,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(baseline);
        RequireOpen(session);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Comment text cannot be empty.", nameof(text));
        }

        var trimmedItem = itemId?.Trim() ?? string.Empty;
        if (trimmedItem.Length > 0 && !ContainsItem(session, baseline, trimmedItem))
        {
            throw new ArgumentException($"Item '{trimmedItem}' is outside the review scope.", nameof(itemId));
        }

        var comment = new TraceReviewComment
        {
            Id = Guid.NewGuid().ToString("N"),
            ItemId = trimmedItem,
            Author = RequireAuthor(author),
            At = now,
            Text = text.Trim(),
            Kind = kind
        };
        return session with { Comments = [.. session.Comments, comment] };
    }

    public static TraceReviewSession Close(
        TraceReviewSession session,
        TraceReviewOutcome outcome,
        string? notes,
        string author,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        RequireOpen(session);
        var closed = session with
        {
            Status = TraceReviewStatus.Closed,
            ClosedAt = now,
            ClosedBy = RequireAuthor(author),
            Conclusion = new TraceReviewConclusion
            {
                Outcome = outcome,
                Notes = notes?.Trim() ?? string.Empty
            },
            ClosedContentHash = string.Empty
        };
        return closed with { ClosedContentHash = ComputeClosedHash(closed) };
    }

    /// <summary>Structural and self-consistency checks used on load and on save.</summary>
    public static void Validate(TraceReviewSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.FormatVersion != 1)
        {
            throw new InvalidDataException($"Review '{session.Id}': unsupported format version {session.FormatVersion}.");
        }

        if (string.IsNullOrWhiteSpace(session.Id) ||
            string.IsNullOrWhiteSpace(session.Title) ||
            string.IsNullOrWhiteSpace(session.BaselineId) ||
            string.IsNullOrWhiteSpace(session.CreatedBy))
        {
            throw new InvalidDataException("The review is missing its id, title, baseline or author.");
        }

        if (session.Status == TraceReviewStatus.Open)
        {
            if (session.ClosedAt is not null || session.ClosedContentHash.Length > 0)
            {
                throw new InvalidDataException($"Review '{session.Id}' is open but carries closing data.");
            }

            return;
        }

        if (session.Conclusion is null || session.ClosedAt is null ||
            string.IsNullOrWhiteSpace(session.ClosedBy))
        {
            throw new InvalidDataException($"Review '{session.Id}' is closed without a conclusion or closing stamp.");
        }

        var expected = ComputeClosedHash(session);
        if (!string.Equals(expected, session.ClosedContentHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Review '{session.Id}' was changed after closing (closed-content hash mismatch).");
        }
    }

    public static string ComputeClosedHash(TraceReviewSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            session with { ClosedContentHash = string.Empty },
            TraceReviewStore.CanonicalOptions);
        return TraceBaselineHasher.ComputeSha256(payload);
    }

    private static IReadOnlyList<string> NormalizeScope(
        TraceBaseline baseline,
        IReadOnlyList<string>? itemIds)
    {
        if (itemIds is null || itemIds.Count == 0)
        {
            return [];
        }

        var baselineKeys = baseline.Nodes
            .Select(node => TraceIdentity.CreateKey(node.Id))
            .ToHashSet(StringComparer.Ordinal);
        var scope = new List<string>(itemIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in itemIds)
        {
            var id = raw?.Trim() ?? string.Empty;
            if (id.Length == 0)
            {
                continue;
            }

            var key = TraceIdentity.CreateKey(id);
            if (!baselineKeys.Contains(key))
            {
                throw new ArgumentException($"Item '{id}' is not part of baseline '{baseline.BaselineId}'.");
            }

            if (seen.Add(key))
            {
                scope.Add(id);
            }
        }

        return scope;
    }

    private static bool ContainsItem(TraceReviewSession session, TraceBaseline baseline, string itemId)
    {
        var key = TraceIdentity.CreateKey(itemId);
        if (!session.CoversWholeBaseline)
        {
            return session.ItemIds.Any(id => TraceIdentity.CreateKey(id) == key);
        }

        return baseline.Nodes.Any(node => TraceIdentity.CreateKey(node.Id) == key);
    }

    private static string RequireAuthor(string author)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        return author.Trim();
    }

    private static void RequireOpen(TraceReviewSession session)
    {
        if (!session.IsOpen)
        {
            throw new InvalidOperationException($"Review '{session.Id}' is closed and is read-only.");
        }
    }
}

public sealed record TraceReviewCatalog(
    IReadOnlyList<TraceReviewSession> Sessions,
    IReadOnlyList<string> Problems);

/// <summary>
/// Reads and writes <c>.polypane/trace/reviews/&lt;id&gt;.json</c>. Invalid files are
/// reported, never silently repaired; closed reviews are hash-checked on load.
/// </summary>
public sealed class TraceReviewStore
{
    internal static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public TraceReviewStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ReviewsRoot = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "reviews");
    }

    public string ReviewsRoot { get; }

    /// <summary>Number of session files this store parsed end-to-end; used to verify the index path.</summary>
    internal int FullParseCount { get; private set; }

    internal void ResetStatistics() => FullParseCount = 0;

    public string GetPath(string reviewId) => Path.Combine(ReviewsRoot, $"{reviewId}.json");

    /// <summary>
    /// Lists review headers through <c>reviews/index.json</c>. A session file is parsed
    /// only when its hash does not match the index, and the index is rewritten whenever
    /// any entry was missing, stale, or unreadable.
    /// </summary>
    public async Task<TraceReviewSummaryCatalog> ListSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(ReviewsRoot))
        {
            return new TraceReviewSummaryCatalog([], [], false);
        }

        var indexPath = TraceReviewIndex.GetPath(ReviewsRoot);
        var cached = await TraceReviewIndex.ReadAsync(indexPath, cancellationToken).ConfigureAwait(false);
        var cachedByFile = new Dictionary<string, TraceReviewSummary>(StringComparer.Ordinal);
        foreach (var entry in cached ?? [])
        {
            cachedByFile.TryAdd(entry.File, entry);
        }

        var files = Directory.EnumerateFiles(ReviewsRoot, "*.json")
            .Where(path => !string.Equals(
                Path.GetFileName(path),
                TraceReviewIndex.FileName,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var problems = new List<string>();
        var entries = new List<TraceReviewSummary>(files.Count);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var dirty = cached is null || cached.Count != files.Count;

        // One worker hop for the whole folder: awaiting a read per file costs more in
        // scheduler churn than the reads themselves at a few hundred sessions.
        await Task.Run(
                () =>
                {
                    foreach (var file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var name = Path.GetFileName(file);
                        names.Add(name);
                        byte[] bytes;
                        try
                        {
                            bytes = File.ReadAllBytes(file);
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                        {
                            problems.Add($"{name}: {exception.Message}");
                            dirty = true;
                            continue;
                        }

                        var sha = TraceBaselineHasher.ComputeSha256(bytes);
                        if (cachedByFile.TryGetValue(name, out var entry) &&
                            string.Equals(entry.FileSha256, sha, StringComparison.Ordinal))
                        {
                            entries.Add(entry);
                            continue;
                        }

                        try
                        {
                            FullParseCount++;
                            var session = JsonSerializer.Deserialize<TraceReviewSession>(bytes, CanonicalOptions) ??
                                          throw new InvalidDataException("The review file is empty.");
                            TraceReview.Validate(session);
                            entries.Add(TraceReviewSummary.FromSession(name, sha, session));
                        }
                        catch (Exception exception) when (exception is JsonException or InvalidDataException)
                        {
                            problems.Add($"{name}: {exception.Message}");
                        }

                        dirty = true;
                    }
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (cached is not null && cached.Any(entry => !names.Contains(entry.File)))
        {
            dirty = true;
        }

        if (dirty)
        {
            try
            {
                await TraceReviewIndex.WriteAsync(indexPath, entries, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{TraceReviewIndex.FileName}: {exception.Message}");
            }
        }

        var ordered = entries
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
        return new TraceReviewSummaryCatalog(ordered, problems, dirty);
    }

    public async Task<TraceReviewCatalog> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(ReviewsRoot))
        {
            return new TraceReviewCatalog([], []);
        }

        var sessions = new List<TraceReviewSession>();
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(ReviewsRoot, "*.json")
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            try
            {
                sessions.Add(await LoadFileAsync(file, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException
                                                 or IOException or UnauthorizedAccessException)
            {
                problems.Add($"{Path.GetFileName(file)}: {exception.Message}");
            }
        }

        var ordered = sessions
            .OrderByDescending(session => session.CreatedAt)
            .ThenBy(session => session.Id, StringComparer.Ordinal)
            .ToList();
        return new TraceReviewCatalog(ordered, problems);
    }

    public async Task<TraceReviewSession> LoadAsync(string reviewId, CancellationToken cancellationToken = default)
    {
        var session = await LoadFileAsync(GetPath(reviewId), cancellationToken).ConfigureAwait(false);
        FullParseCount++;
        return session;
    }

    public async Task SaveAsync(TraceReviewSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        TraceReview.Validate(session);
        Directory.CreateDirectory(ReviewsRoot);
        var path = GetPath(session.Id);
        var temporary = Path.Combine(ReviewsRoot, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(session, WriteOptions),
                    Utf8,
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    public async Task DeleteAsync(string reviewId, CancellationToken cancellationToken = default)
    {
        var session = await LoadAsync(reviewId, cancellationToken).ConfigureAwait(false);
        if (!session.IsOpen)
        {
            throw new InvalidOperationException($"Review '{reviewId}' is closed and cannot be deleted.");
        }

        var path = GetPath(reviewId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static async Task<TraceReviewSession> LoadFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        TraceReviewSession? session;
        try
        {
            session = JsonSerializer.Deserialize<TraceReviewSession>(json, CanonicalOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The review file is not valid: {exception.Message}", exception);
        }

        if (session is null)
        {
            throw new InvalidDataException("The review file is empty.");
        }

        TraceReview.Validate(session);
        return session;
    }
}
