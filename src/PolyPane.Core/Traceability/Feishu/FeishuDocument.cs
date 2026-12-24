using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

public sealed record FeishuDocumentMeta(string DocumentId, string Title, string RevisionId);

/// <summary>One block exactly as returned by the docx API, before flattening.</summary>
public sealed record FeishuRawBlock(
    string BlockId,
    string? ParentId,
    int BlockType,
    IReadOnlyList<string> Children,
    JsonElement Payload);

public sealed record FeishuBlockPage(
    IReadOnlyList<FeishuRawBlock> Blocks,
    string? PageToken,
    bool HasMore);

public enum FeishuBlockKind
{
    Page,
    Text,
    Heading1,
    Heading2,
    Heading3,
    Heading4,
    Heading5,
    Heading6,
    Heading7,
    Heading8,
    Heading9,
    Bullet,
    Ordered,
    Code,
    Quote,
    Todo,
    Callout,
    Table,
    Image,
    Unknown
}

public sealed record FeishuBlock(
    string BlockId,
    FeishuBlockKind Kind,
    int BlockType,
    int Depth,
    string Text,
    int ChildCount);

/// <summary>
/// A cloud document flattened to a block list. Body SHA256 covers block kind, depth and
/// text, so turning a paragraph into a heading is a change even when words are equal.
/// </summary>
public sealed record FeishuDocument
{
    public required string DocumentId { get; init; }
    public required string Title { get; init; }
    public required string RevisionId { get; init; }
    public IReadOnlyList<FeishuBlock> Blocks { get; init; } = [];

    public int BlockCount => Blocks.Count;

    public string BodySha256 => FeishuDocumentMapper.ComputeBodySha256(Blocks);

    public string PreviewText => FeishuDocumentMapper.RenderPreview(Blocks);
}

public static class FeishuDocumentMapper
{
    private static readonly IReadOnlyDictionary<int, FeishuBlockKind> Kinds =
        new Dictionary<int, FeishuBlockKind>
        {
            [1] = FeishuBlockKind.Page,
            [2] = FeishuBlockKind.Text,
            [3] = FeishuBlockKind.Heading1,
            [4] = FeishuBlockKind.Heading2,
            [5] = FeishuBlockKind.Heading3,
            [6] = FeishuBlockKind.Heading4,
            [7] = FeishuBlockKind.Heading5,
            [8] = FeishuBlockKind.Heading6,
            [9] = FeishuBlockKind.Heading7,
            [10] = FeishuBlockKind.Heading8,
            [11] = FeishuBlockKind.Heading9,
            [12] = FeishuBlockKind.Bullet,
            [13] = FeishuBlockKind.Ordered,
            [14] = FeishuBlockKind.Code,
            [15] = FeishuBlockKind.Quote,
            [17] = FeishuBlockKind.Todo,
            [19] = FeishuBlockKind.Callout,
            [27] = FeishuBlockKind.Image,
            [31] = FeishuBlockKind.Table
        };

    public static FeishuBlockKind MapKind(int blockType) =>
        Kinds.TryGetValue(blockType, out var kind) ? kind : FeishuBlockKind.Unknown;

    /// <summary>
    /// Depth-first flattening that follows <c>children</c>. A block whose parent is not
    /// in the payload is appended as a root and reported through <paramref name="problems"/>,
    /// so nothing silently disappears.
    /// </summary>
    public static FeishuDocument Create(
        FeishuDocumentMeta meta,
        IReadOnlyList<FeishuRawBlock> rawBlocks,
        ICollection<string>? problems = null)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(rawBlocks);

        var byId = new Dictionary<string, FeishuRawBlock>(StringComparer.Ordinal);
        foreach (var block in rawBlocks)
        {
            if (block.BlockId.Length > 0)
            {
                byId[block.BlockId] = block;
            }
        }

        var page = rawBlocks.FirstOrDefault(block => block.BlockType == 1);
        var roots = new List<FeishuRawBlock>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        if (page is not null)
        {
            foreach (var childId in page.Children)
            {
                if (byId.TryGetValue(childId, out var child))
                {
                    roots.Add(child);
                }
            }
        }

        foreach (var block in rawBlocks)
        {
            if (block.BlockType == 1 || roots.Contains(block))
            {
                continue;
            }

            if (block.ParentId is null || !byId.ContainsKey(block.ParentId))
            {
                if (page is not null && block.ParentId is null)
                {
                    continue;
                }

                roots.Add(block);
                problems?.Add(
                    $"Block '{block.BlockId}' has no readable parent and was appended at the end of the document.");
            }
        }

        var blocks = new List<FeishuBlock>(rawBlocks.Count);
        void Walk(FeishuRawBlock block, int depth)
        {
            if (!visited.Add(block.BlockId))
            {
                return;
            }

            blocks.Add(new FeishuBlock(
                block.BlockId,
                MapKind(block.BlockType),
                block.BlockType,
                depth,
                ReadBlockText(block.Payload),
                block.Children.Count));

            foreach (var childId in block.Children)
            {
                if (byId.TryGetValue(childId, out var child))
                {
                    Walk(child, depth + 1);
                }
            }
        }

        foreach (var root in roots)
        {
            Walk(root, 0);
        }

        foreach (var block in rawBlocks)
        {
            if (block.BlockType != 1 && !visited.Contains(block.BlockId))
            {
                problems?.Add($"Block '{block.BlockId}' is not reachable from the document page and was appended at the end.");
                Walk(block, 0);
            }
        }

        return new FeishuDocument
        {
            DocumentId = meta.DocumentId,
            Title = meta.Title,
            RevisionId = meta.RevisionId,
            Blocks = blocks
        };
    }

    /// <summary>Concatenates <c>text.elements[].text_run.content</c>; other blocks read as empty.</summary>
    public static string ReadBlockText(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("text", out var text) ||
            text.ValueKind != JsonValueKind.Object ||
            !text.TryGetProperty("elements", out var elements) ||
            elements.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var element in elements.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object ||
                !element.TryGetProperty("text_run", out var run) ||
                run.ValueKind != JsonValueKind.Object ||
                !run.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            builder.Append(content.GetString());
        }

        return builder.ToString();
    }

    public static string ComputeBodySha256(IReadOnlyList<FeishuBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var payload = string.Join(
            '\n',
            blocks.Select(block => $"{block.Kind}|{block.Depth}|{block.Text}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    public static string RenderPreview(IReadOnlyList<FeishuBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var lines = new List<string>(blocks.Count);
        foreach (var block in blocks)
        {
            var indent = new string(' ', block.Depth * 2);
            var text = block.Text.Length == 0 ? Placeholder(block) : block.Text;
            var prefix = block.Kind switch
            {
                FeishuBlockKind.Heading1 => "# ",
                FeishuBlockKind.Heading2 => "## ",
                FeishuBlockKind.Heading3 => "### ",
                FeishuBlockKind.Heading4 => "#### ",
                FeishuBlockKind.Heading5 => "##### ",
                FeishuBlockKind.Heading6 => "###### ",
                FeishuBlockKind.Heading7 or FeishuBlockKind.Heading8 or FeishuBlockKind.Heading9 => "####### ",
                FeishuBlockKind.Bullet => "- ",
                FeishuBlockKind.Ordered => "1. ",
                FeishuBlockKind.Todo => "[ ] ",
                FeishuBlockKind.Quote => "> ",
                FeishuBlockKind.Code => "    ",
                _ => string.Empty
            };
            lines.Add(indent + prefix + text);
        }

        return string.Join('\n', lines);
    }

    private static string Placeholder(FeishuBlock block) => block.Kind switch
    {
        FeishuBlockKind.Table => $"[table · {block.ChildCount} block(s)]",
        FeishuBlockKind.Image => "[image]",
        FeishuBlockKind.Callout => $"[callout · {block.ChildCount} block(s)]",
        FeishuBlockKind.Unknown => $"[{block.BlockType}]",
        _ => string.Empty
    };
}

/// <summary>
/// Reads <c>[[ID]]</c> and <c>[[ID|label]]</c> from document prose so cloud documents join
/// the existing reference view. References are informational: they do not affect coverage,
/// trace rules or the baseline.
/// </summary>
public static class FeishuDocumentReferences
{
    private static readonly Regex ReferenceRegex = new(
        @"\[\[(?<target>[^\[\]\|]+)(?:\|(?<label>[^\[\]]+))?\]\]",
        RegexOptions.CultureInvariant);

    public static IReadOnlyList<TraceInlineReference> Extract(FeishuDocumentSnapshot document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var references = new List<TraceInlineReference>();
        for (var index = 0; index < document.Blocks.Count; index++)
        {
            var block = document.Blocks[index];
            if (block.Kind == FeishuBlockKind.Code)
            {
                continue;
            }

            foreach (Match match in ReferenceRegex.Matches(block.Text))
            {
                var target = TraceIdentity.Normalize(match.Groups["target"].Value);
                if (target.Length == 0)
                {
                    continue;
                }

                references.Add(new TraceInlineReference
                {
                    TargetId = target,
                    OwnerId = null,
                    Label = match.Groups["label"].Value.Trim(),
                    RawText = match.Value,
                    Source = new TraceSourceLocation(
                        $"feishu://{document.Token}#{block.BlockId}",
                        index + 1)
                });
            }
        }

        return references;
    }
}

/// <summary>Derived snapshot of one cloud document under <c>.polypane/trace/feishu-docs.json</c>.</summary>
public sealed record FeishuDocumentSnapshot
{
    public required string Token { get; init; }
    public required string Title { get; init; }
    public required string RevisionId { get; init; }
    public required string BodySha256 { get; init; }
    public int BlockCount { get; init; }
    public DateTimeOffset FetchedAt { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public IReadOnlyList<FeishuBlock> Blocks { get; init; } = [];

    public static FeishuDocumentSnapshot From(FeishuDocument document, DateTimeOffset fetchedAt) => new()
    {
        Token = document.DocumentId,
        Title = document.Title,
        RevisionId = document.RevisionId,
        BodySha256 = document.BodySha256,
        BlockCount = document.BlockCount,
        FetchedAt = fetchedAt,
        PreviewText = document.PreviewText,
        Blocks = document.Blocks
    };

    public string ShortRevision => RevisionId.Length <= 8 ? RevisionId : RevisionId[..8];
}

internal sealed record FeishuDocumentCacheDocument
{
    public int Version { get; init; } = FeishuDocumentCache.CurrentVersion;
    public IReadOnlyList<FeishuDocumentSnapshot> Documents { get; init; } = [];
}

public sealed class FeishuDocumentCache
{
    public const int CurrentVersion = 1;
    private const string FileName = "feishu-docs.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Dictionary<string, FeishuDocumentSnapshot> _documents = new(StringComparer.Ordinal);

    /// <summary>A corrupted cache is ignored rather than fatal; the message explains why.</summary>
    public string? LoadProblem { get; private set; }

    public IReadOnlyList<FeishuDocumentSnapshot> Documents => [.. _documents.Values
        .OrderBy(document => document.Token, StringComparer.Ordinal)];

    public static string GetPath(string projectRoot) => Path.Combine(
        Path.GetFullPath(projectRoot),
        ".polypane",
        "trace",
        FileName);

    public static async Task<FeishuDocumentCache> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var cache = new FeishuDocumentCache();
        if (!File.Exists(path))
        {
            return cache;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return cache;
            }

            var document = JsonSerializer.Deserialize<FeishuDocumentCacheDocument>(json, SerializerOptions);
            if (document?.Documents is null)
            {
                return cache;
            }

            foreach (var snapshot in document.Documents)
            {
                if (snapshot is not null)
                {
                    cache._documents[snapshot.Token] = snapshot;
                }
            }
        }
        catch (JsonException exception)
        {
            cache._documents.Clear();
            cache.LoadProblem = $"The Feishu document cache was ignored because it is not readable: {exception.Message}";
        }

        return cache;
    }

    public async Task SaveAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var document = new FeishuDocumentCacheDocument { Version = CurrentVersion, Documents = Documents };
            var json = JsonSerializer.Serialize(document, SerializerOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public FeishuDocumentSnapshot? Find(string token) =>
        _documents.TryGetValue(token, out var snapshot) ? snapshot : null;

    public void Store(FeishuDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _documents[snapshot.Token] = snapshot;
    }

    public bool Remove(string token) => _documents.Remove(token);

    public void Clear()
    {
        _documents.Clear();
        LoadProblem = null;
    }
}
