using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// One row of the review list. It is either read back from the review index or
/// rebuilt by parsing a session file whose hash no longer matches the index.
/// </summary>
public sealed record TraceReviewSummary
{
    public required string File { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required TraceReviewStatus Status { get; init; }
    public required string BaselineId { get; init; }
    public string BaselineContentHash { get; init; } = string.Empty;
    public int ItemCount { get; init; }
    public int CommentCount { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public required string FileSha256 { get; init; }

    [JsonIgnore]
    public bool IsOpen => Status == TraceReviewStatus.Open;

    public static TraceReviewSummary FromSession(string file, string fileSha256, TraceReviewSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new TraceReviewSummary
        {
            File = file,
            Id = session.Id,
            Title = session.Title,
            Status = session.Status,
            BaselineId = session.BaselineId,
            BaselineContentHash = session.BaselineContentHash,
            ItemCount = session.ItemIds.Count,
            CommentCount = session.Comments.Count,
            CreatedAt = session.CreatedAt,
            ClosedAt = session.ClosedAt,
            FileSha256 = fileSha256
        };
    }
}

public sealed record TraceReviewSummaryCatalog(
    IReadOnlyList<TraceReviewSummary> Entries,
    IReadOnlyList<string> Problems,
    bool IndexRebuilt);

/// <summary>
/// The derived <c>reviews/index.json</c> that lets the list render from headers.
/// It holds no facts of its own: every entry is verified against the session file's
/// SHA-256 and rebuilt from the file when it does not match.
/// </summary>
public static class TraceReviewIndex
{
    public const string FileName = "index.json";

    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public static string GetPath(string reviewsRoot) => Path.Combine(reviewsRoot, FileName);

    /// <summary>Returns the cached entries, or null when the index is absent or unusable.</summary>
    public static async Task<IReadOnlyList<TraceReviewSummary>?> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<TraceReviewSummary>>(json, Options);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // The index is derived data: a damaged copy is rebuilt, not reported.
            return null;
        }
    }

    public static async Task WriteAsync(
        string path,
        IReadOnlyList<TraceReviewSummary> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(entries, Options),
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
}
