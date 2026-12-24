using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PolyPane.Core.Traceability;

public sealed record TraceLinkEditResult(
    bool Changed,
    string FilePath,
    string NodeId,
    TraceRelationKind Relation,
    string Target,
    string Message,
    string? BeforeText = null,
    string? AfterText = null,
    bool Removed = false);

/// <summary>
/// Edits the links of one Markdown declaration. Only the <c>polypane</c> block whose id
/// matches is rewritten; every other byte of the file is preserved. The block is emitted
/// as one compact JSON line, which keeps following scans and diffs predictable.
/// </summary>
public static class TraceLinkEditor
{
    private static readonly JsonSerializerOptions CompactOptions = new() { WriteIndented = false };

    public static Task<TraceLinkEditResult> AddAsync(
        string filePath,
        string nodeId,
        TraceRelationKind relation,
        string targetId,
        CancellationToken cancellationToken = default) =>
        EditAsync(filePath, nodeId, relation, targetId, remove: false, cancellationToken);

    public static Task<TraceLinkEditResult> RemoveAsync(
        string filePath,
        string nodeId,
        TraceRelationKind relation,
        string targetId,
        CancellationToken cancellationToken = default) =>
        EditAsync(filePath, nodeId, relation, targetId, remove: true, cancellationToken);

    private static async Task<TraceLinkEditResult> EditAsync(
        string filePath,
        string nodeId,
        TraceRelationKind relation,
        string targetId,
        bool remove,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        if (!TraceIdentity.IsValid(targetId))
        {
            throw new ArgumentException($"'{targetId}' is not a valid item id.", nameof(targetId));
        }

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException(
                $"'{Path.GetFileName(fullPath)}' does not exist, so '{nodeId}' cannot be edited from here.");
        }

        var text = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var usesWindowsNewLines = text.Contains("\r\n", StringComparison.Ordinal);
        var newLine = usesWindowsNewLines ? "\r\n" : "\n";
        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .ToList();

        for (var index = 0; index < lines.Count; index++)
        {
            var opening = lines[index].TrimStart();
            if (!opening.StartsWith("```", StringComparison.Ordinal) ||
                !string.Equals(opening[3..].Trim(), "polypane", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var closing = FindClosingFence(lines, index + 1);
            if (closing < 0)
            {
                break;
            }

            var content = string.Join('\n', lines[(index + 1)..closing]);
            JsonObject block;
            try
            {
                block = JsonNode.Parse(content) as JsonObject
                        ?? throw new JsonException("The polypane block is not a JSON object.");
            }
            catch (JsonException)
            {
                index = closing;
                continue;
            }

            var id = block["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var idText)
                ? idText
                : null;
            if (!TraceIdentity.IsSameId(id ?? string.Empty, nodeId))
            {
                index = closing;
                continue;
            }

            var links = block["links"] as JsonArray;
            var existing = FindLink(links, relation, targetId);
            if (remove)
            {
                if (existing < 0)
                {
                    return new TraceLinkEditResult(
                        false,
                        fullPath,
                        nodeId,
                        relation,
                        targetId,
                        $"'{nodeId}' has no {relation.ToDeclarationName()} link to '{targetId}'.");
                }

                links!.RemoveAt(existing);
            }
            else
            {
                if (existing >= 0)
                {
                    return new TraceLinkEditResult(
                        false,
                        fullPath,
                        nodeId,
                        relation,
                        targetId,
                        $"'{nodeId}' already declares {relation.ToDeclarationName()} to '{targetId}'.");
                }

                if (links is null)
                {
                    links = [];
                    block["links"] = links;
                }

                links.Add(new JsonObject
                {
                    ["type"] = relation.ToDeclarationName(),
                    ["target"] = targetId
                });
            }

            var indentation = lines[index + 1].Length - lines[index + 1].TrimStart().Length;
            var prefix = new string(' ', indentation);
            lines.RemoveRange(index + 1, closing - index - 1);
            lines.Insert(index + 1, prefix + block.ToJsonString(CompactOptions));

            var updated = string.Join(newLine, lines);
            await WriteAsync(fullPath, updated, cancellationToken).ConfigureAwait(false);
            var verb = remove ? "Removed" : "Added";
            return new TraceLinkEditResult(
                true,
                fullPath,
                nodeId,
                relation,
                targetId,
                $"{verb} {relation.ToDeclarationName()} from '{nodeId}' to '{targetId}' in {Path.GetFileName(fullPath)}.",
                text,
                updated,
                remove);
        }

        throw new InvalidOperationException(
            $"No polypane block with id '{nodeId}' was found in {Path.GetFileName(fullPath)}.");
    }

    private static int FindLink(JsonArray? links, TraceRelationKind relation, string targetId)
    {
        if (links is null)
        {
            return -1;
        }

        var type = relation.ToDeclarationName();
        for (var index = 0; index < links.Count; index++)
        {
            if (links[index] is not JsonObject link)
            {
                continue;
            }

            var linkType = link["type"] is JsonValue typeValue && typeValue.TryGetValue<string>(out var typeText)
                ? typeText
                : null;
            var linkTarget = link["target"] is JsonValue targetValue && targetValue.TryGetValue<string>(out var targetText)
                ? targetText
                : null;
            if (string.Equals(linkType, type, StringComparison.OrdinalIgnoreCase) &&
                TraceIdentity.IsSameId(linkTarget ?? string.Empty, targetId))
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindClosingFence(IReadOnlyList<string> lines, int start)
    {
        for (var index = start; index < lines.Count; index++)
        {
            if (lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken)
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
}
