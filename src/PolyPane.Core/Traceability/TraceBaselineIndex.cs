using System.Globalization;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// The scalar header of a frozen baseline. Reading it never materializes nodes,
/// relations, or documents, so baseline pickers stay cheap as the history grows.
/// </summary>
public sealed record TraceBaselineHeader
{
    public required string BaselineId { get; init; }
    public required DateTimeOffset FrozenAt { get; init; }
    public string SourceRevision { get; init; } = string.Empty;
    public string PreviousBaselineId { get; init; } = string.Empty;
    public string PreviousHash { get; init; } = string.Empty;
    public string GraphDigest { get; init; } = string.Empty;
    public string ContentHash { get; init; } = string.Empty;
    public int NodeCount { get; init; }
    public int RelationCount { get; init; }
    public int DocumentCount { get; init; }
    public required string FilePath { get; init; }
    public long FileLength { get; init; }
    public DateTimeOffset LastWriteUtc { get; init; }
}

/// <summary>
/// Reads the header fields of a baseline JSON document by walking tokens, so large
/// node and relation arrays are counted without being deserialized.
/// </summary>
public static class TraceBaselineHeaderReader
{
    public static TraceBaselineHeader Read(
        ReadOnlySpan<byte> utf8,
        string filePath,
        long fileLength,
        DateTimeOffset lastWriteUtc)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new InvalidDataException($"'{Path.GetFileName(filePath)}' is not a baseline object.");
        }

        var baselineId = string.Empty;
        var sourceRevision = string.Empty;
        var previousBaselineId = string.Empty;
        var previousHash = string.Empty;
        var graphDigest = string.Empty;
        var contentHash = string.Empty;
        var frozenAt = default(DateTimeOffset);
        var nodeCount = 0;
        var relationCount = 0;
        var documentCount = 0;

        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1)
                {
                    throw new InvalidDataException(
                        $"'{Path.GetFileName(filePath)}' is truncated or is not valid baseline JSON.");
                }

                var name = reader.GetString();
                if (!reader.Read())
                {
                    throw new InvalidDataException(
                        $"'{Path.GetFileName(filePath)}' is truncated or is not valid baseline JSON.");
                }

                switch (name?.ToLowerInvariant())
                {
                    case "baselineid":
                        baselineId = ReadString(ref reader);
                        break;
                    case "frozenat":
                        frozenAt = ReadTimestamp(ref reader);
                        break;
                    case "sourcerevision":
                        sourceRevision = ReadString(ref reader);
                        break;
                    case "previousbaselineid":
                        previousBaselineId = ReadString(ref reader);
                        break;
                    case "previoushash":
                        previousHash = ReadString(ref reader);
                        break;
                    case "graphdigest":
                        graphDigest = ReadString(ref reader);
                        break;
                    case "contenthash":
                        contentHash = ReadString(ref reader);
                        break;
                    case "nodes":
                        nodeCount = CountArray(ref reader, filePath);
                        break;
                    case "relations":
                        relationCount = CountArray(ref reader, filePath);
                        break;
                    case "documents":
                        documentCount = CountArray(ref reader, filePath);
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"'{Path.GetFileName(filePath)}' is truncated or is not valid baseline JSON.",
                exception);
        }

        if (baselineId.Length == 0)
        {
            throw new InvalidDataException($"'{Path.GetFileName(filePath)}' has no baseline id.");
        }

        return new TraceBaselineHeader
        {
            BaselineId = baselineId,
            FrozenAt = frozenAt,
            SourceRevision = sourceRevision,
            PreviousBaselineId = previousBaselineId,
            PreviousHash = previousHash,
            GraphDigest = graphDigest,
            ContentHash = contentHash,
            NodeCount = nodeCount,
            RelationCount = relationCount,
            DocumentCount = documentCount,
            FilePath = filePath,
            FileLength = fileLength,
            LastWriteUtc = lastWriteUtc
        };
    }

    private static string ReadString(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() ?? string.Empty : string.Empty;

    private static DateTimeOffset ReadTimestamp(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String &&
        reader.TryGetDateTimeOffset(out var value)
            ? value
            : default;

    private static int CountArray(ref Utf8JsonReader reader, string filePath)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return 0;
        }

        var depth = reader.CurrentDepth;
        var count = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == depth)
            {
                return count;
            }

            if (reader.TokenType == JsonTokenType.StartObject && reader.CurrentDepth == depth + 1)
            {
                count++;
            }
        }

        throw new InvalidDataException(
            $"'{Path.GetFileName(filePath)}' is truncated inside a baseline array " +
            $"({count.ToString(CultureInfo.InvariantCulture)} entries read).");
    }
}
