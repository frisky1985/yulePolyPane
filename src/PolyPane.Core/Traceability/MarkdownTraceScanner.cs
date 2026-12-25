using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Scans Markdown files for fenced <c>polypane</c> JSON blocks. This is the local
/// file workspace source of truth used until the Feishu connector arrives.
/// </summary>
public sealed partial class MarkdownTraceScanner
{
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "artifacts", "packages", "exports"
    };

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private readonly Func<string, string?> _readGitHead;

    public MarkdownTraceScanner()
        : this(GitRevisionReader.TryGetHeadSha)
    {
    }

    internal MarkdownTraceScanner(Func<string, string?> readGitHead)
    {
        _readGitHead = readGitHead;
    }

    public Task<TraceScanResult> ScanAsync(string rootPath, CancellationToken cancellationToken = default) =>
        ScanAsync(rootPath, cache: null, cancellationToken);

    public async Task<TraceScanResult> ScanAsync(
        string rootPath,
        TraceScanCacheStore? cache,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
        {
            return TraceScanResult.Empty(root);
        }

        var declarations = new List<TraceDeclaration>();
        var references = new List<TraceInlineReference>();
        var diagnostics = new List<TraceDiagnostic>();
        var versionParts = new List<string>();
        var gitHead = _readGitHead(root);
        var cached = cache is null ? null : await cache.LoadAsync(cancellationToken).ConfigureAwait(false);
        var refreshed = new Dictionary<string, TraceScanCacheEntry>(StringComparer.Ordinal);

        foreach (var file in EnumerateMarkdownFiles(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] lines;
            try
            {
                lines = await File.ReadAllLinesAsync(file, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnreadableFile,
                    Severity = TraceDiagnosticSeverity.Error,
                    Source = new TraceSourceLocation(file, 1),
                    Message = $"'{Path.GetFileName(file)}' could not be read: {exception.Message}"
                });
                continue;
            }

            var relativePath = Path.GetRelativePath(root, file);
            var fingerprint = HashText(string.Join('\n', lines));
            if (cached is not null &&
                cached.TryGetValue(relativePath, out var hit) &&
                string.Equals(hit.ContentHash, fingerprint, StringComparison.Ordinal))
            {
                declarations.AddRange(hit.Declarations);
                references.AddRange(hit.References);
                diagnostics.AddRange(hit.Diagnostics);
                versionParts.AddRange(hit.VersionParts);
                refreshed[relativePath] = hit;
                continue;
            }

            var declarationStart = declarations.Count;
            var referenceStart = references.Count;
            var diagnosticStart = diagnostics.Count;
            var versionStart = versionParts.Count;
            var headings = FindHeadings(lines);
            var blocks = ParseBlocks(lines, file, headings, root, gitHead, diagnostics);
            foreach (var block in blocks)
            {
                declarations.Add(block.Declaration);
                versionParts.Add($"{block.RelativePath}:{block.ContentHash}");
            }

            CollectInlineReferences(lines, file, blocks, references);

            if (cache is not null)
            {
                refreshed[relativePath] = new TraceScanCacheEntry
                {
                    ContentHash = fingerprint,
                    Declarations = [.. declarations.Skip(declarationStart)],
                    References = [.. references.Skip(referenceStart)],
                    Diagnostics = [.. diagnostics.Skip(diagnosticStart)],
                    VersionParts = [.. versionParts.Skip(versionStart)]
                };
            }
        }

        if (cache is not null)
        {
            try
            {
                await cache.SaveAsync(refreshed, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A cache that cannot be written must never fail the scan itself.
            }
        }

        var revision = gitHead ?? $"sha256:{HashText(string.Join('\n', versionParts))}";
        return new TraceScanResult
        {
            RootPath = root,
            Revision = revision,
            Declarations = declarations,
            References = references,
            Diagnostics = diagnostics
        };
    }

    public static string HashText(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexStringLower(bytes);
    }

    private static IEnumerable<string> EnumerateMarkdownFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            string[] files;
            string[] children;
            try
            {
                files = Directory.GetFiles(directory, "*.md");
                children = Directory.GetDirectories(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.OrderBy(value => value, StringComparer.Ordinal))
            {
                yield return file;
            }

            foreach (var child in children.OrderByDescending(value => value, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.') || ExcludedDirectories.Contains(name))
                {
                    continue;
                }

                pending.Push(child);
            }
        }
    }

    private List<BlockResult> ParseBlocks(
        string[] lines,
        string file,
        List<(int Index, string Text)> headings,
        string root,
        string? gitHead,
        List<TraceDiagnostic> diagnostics)
    {
        var results = new List<BlockResult>();
        var index = 0;
        while (index < lines.Length)
        {
            var opening = FenceRegex().Match(lines[index]);
            if (!opening.Success)
            {
                index++;
                continue;
            }

            var fence = opening.Groups["fence"].Value;
            var info = opening.Groups["info"].Value.Trim();
            var closing = FindClosingFence(lines, index + 1, fence);
            if (!string.Equals(info, "polypane", StringComparison.OrdinalIgnoreCase))
            {
                index = closing + 1;
                continue;
            }

            var content = string.Join('\n', lines[(index + 1)..closing]);
            var lineNumber = index + 1;
            var source = new TraceSourceLocation(file, lineNumber);
            var contentHash = HashText(content);
            var revision = gitHead is null ? $"sha256:{contentHash}" : $"{gitHead}:{contentHash}";

            var declaration = ParseDeclaration(content, source, revision, headings, index, closing, diagnostics);
            if (declaration is not null)
            {
                results.Add(new BlockResult(declaration, Path.GetRelativePath(root, file), contentHash));
            }

            index = closing + 1;
        }

        return results;
    }

    private static int FindClosingFence(string[] lines, int start, string openingFence)
    {
        var fenceChar = openingFence[0];
        for (var index = start; index < lines.Length; index++)
        {
            var candidate = lines[index].Trim();
            if (candidate.Length >= openingFence.Length &&
                candidate.All(character => character == fenceChar))
            {
                return index;
            }
        }

        return lines.Length;
    }

    private static TraceDeclaration? ParseDeclaration(
        string content,
        TraceSourceLocation source,
        string revision,
        List<(int Index, string Text)> headings,
        int openingIndex,
        int closingIndex,
        List<TraceDiagnostic> diagnostics)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, JsonOptions);
        }
        catch (JsonException exception)
        {
            diagnostics.Add(new TraceDiagnostic
            {
                Code = TraceDiagnosticCode.InvalidJson,
                Severity = TraceDiagnosticSeverity.Error,
                Source = source,
                Message = $"The polypane block at {source.DisplayName} is not valid JSON: {exception.Message}"
            });
            return null;
        }

        using (document)
        {
            var rootElement = document.RootElement;
            if (rootElement.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidJson,
                    Severity = TraceDiagnosticSeverity.Error,
                    Source = source,
                    Message = $"The polypane block at {source.DisplayName} must be a JSON object."
                });
                return null;
            }

            var id = ReadString(rootElement, "id") ?? string.Empty;
            if (!TraceIdentity.IsValid(id))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingId,
                    Severity = TraceDiagnosticSeverity.Error,
                    Source = source,
                    Message = $"The polypane block at {source.DisplayName} has no stable 'id'."
                });
                return null;
            }

            if (!TryParseNodeKind(ReadString(rootElement, "kind"), out var kind))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownNodeKind,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = TraceIdentity.Normalize(id),
                    Source = source,
                    Message = $"Node '{id}' declares the unknown kind '{ReadString(rootElement, "kind")}'."
                });
                return null;
            }

            var processes = new List<string>();
            if (rootElement.TryGetProperty("processes", out var processesElement) &&
                processesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var processElement in processesElement.EnumerateArray())
                {
                    var value = processElement.GetString();
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        continue;
                    }

                    if (TraceProcessValues.IsKnown(value.Trim()))
                    {
                        var canonical = TraceProcessValues.Canonicalize(value.Trim());
                        if (!processes.Contains(canonical, StringComparer.Ordinal))
                        {
                            processes.Add(canonical);
                        }
                    }
                    else
                    {
                        diagnostics.Add(new TraceDiagnostic
                        {
                            Code = TraceDiagnosticCode.UnknownProcess,
                            Severity = TraceDiagnosticSeverity.Warning,
                            NodeId = TraceIdentity.Normalize(id),
                            Source = source,
                            Message = $"Node '{id}' references the unknown process area '{value}'."
                        });
                    }
                }
            }

            var attributes = ReadAttributes(rootElement, id, source, diagnostics);

            var links = new List<TraceLinkDeclaration>();
            if (rootElement.TryGetProperty("links", out var linksElement) &&
                linksElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var linkElement in linksElement.EnumerateArray())
                {
                    if (TryReadLink(linkElement, id, source, diagnostics, out var link))
                    {
                        links.Add(link);
                    }
                }
            }

            var explicitTitle = ReadString(rootElement, "title");
            var title = !string.IsNullOrWhiteSpace(explicitTitle)
                ? explicitTitle.Trim()
                : FindHeading(headings, openingIndex, closingIndex);

            return new TraceDeclaration
            {
                Id = TraceIdentity.Normalize(id),
                Kind = kind,
                Title = title ?? string.Empty,
                Processes = processes,
                Attributes = attributes,
                Links = links,
                Source = source,
                Revision = revision
            };
        }
    }

    private static string? FindHeading(
        List<(int Index, string Text)> headings,
        int openingIndex,
        int closingIndex)
    {
        var preceding = headings.LastOrDefault(heading => heading.Index < openingIndex);
        if (preceding.Text is not null)
        {
            return preceding.Text;
        }

        var following = headings.FirstOrDefault(heading => heading.Index > closingIndex);
        return following.Text;
    }

    private static List<(int Index, string Text)> FindHeadings(string[] lines)
    {
        var headings = new List<(int Index, string Text)>();
        for (var index = 0; index < lines.Length; index++)
        {
            var match = HeadingRegex().Match(lines[index]);
            if (match.Success)
            {
                headings.Add((index, match.Groups["text"].Value.Trim()));
            }
        }

        return headings;
    }

    private static bool TryParseNodeKind(string? value, out TraceNodeKind kind) =>
        TraceNodeKindLabels.TryParse(value, out kind);

    /// <summary>
    /// Reads a link written either as an object (<c>{"type","target"}</c>) or as a
    /// shorthand string: <c>"TARGET relation"</c>, <c>"relation TARGET"</c> or
    /// <c>"FROM -> relation -> TARGET"</c>.
    /// </summary>
    private static bool TryReadLink(
        JsonElement element,
        string id,
        TraceSourceLocation source,
        List<TraceDiagnostic> diagnostics,
        out TraceLinkDeclaration link)
    {
        link = null!;
        TraceRelationKind relationKind;
        string? typeText;
        string? target;

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString()?.Trim() ?? string.Empty;
                if (!TryParseShorthandLink(text, out relationKind, out var shorthandTarget))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.UnknownRelationKind,
                        Severity = TraceDiagnosticSeverity.Error,
                        NodeId = TraceIdentity.Normalize(id),
                        Source = source,
                        Message = $"Node '{id}' declares the link '{text}', which names no known relation; " +
                                  "write 'TARGET relation', 'relation TARGET' or 'FROM -> relation -> TARGET'."
                    });
                    return false;
                }

                typeText = relationKind.ToDeclarationName();
                target = shorthandTarget;
                break;

            case JsonValueKind.Object:
                typeText = ReadString(element, "type");
                target = ReadString(element, "target");
                if (!TraceRelationLabels.TryParseDeclaration(typeText, out relationKind))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.UnknownRelationKind,
                        Severity = TraceDiagnosticSeverity.Error,
                        NodeId = TraceIdentity.Normalize(id),
                        Source = source,
                        Message = $"Node '{id}' declares the unknown relation type '{typeText}'."
                    });
                    return false;
                }

                break;

            default:
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingLinkTarget,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = TraceIdentity.Normalize(id),
                    Source = source,
                    Message = $"Node '{id}' declares a link that is neither an object nor a string."
                });
                return false;
        }

        if (!TraceIdentity.IsValid(target))
        {
            diagnostics.Add(new TraceDiagnostic
            {
                Code = TraceDiagnosticCode.MissingLinkTarget,
                Severity = TraceDiagnosticSeverity.Error,
                NodeId = TraceIdentity.Normalize(id),
                Source = source,
                Message = $"Node '{id}' declares a '{typeText}' link without a target."
            });
            return false;
        }

        link = new TraceLinkDeclaration(relationKind, TraceIdentity.Normalize(target));
        return true;
    }

    /// <summary>Splits a shorthand link and keeps the last identifier as the target.</summary>
    private static bool TryParseShorthandLink(
        string text,
        out TraceRelationKind kind,
        out string target)
    {
        kind = default;
        target = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tokens = text
            .Replace("->", " ", StringComparison.Ordinal)
            .Replace("=>", " ", StringComparison.Ordinal)
            .Replace(":", " ", StringComparison.Ordinal)
            .Split([' ', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        TraceRelationKind? parsed = null;
        var identifiers = new List<string>(tokens.Length);
        foreach (var token in tokens)
        {
            if (parsed is null && TraceRelationLabels.TryParseDeclaration(token, out var candidate))
            {
                parsed = candidate;
                continue;
            }

            identifiers.Add(token.Trim('`', '"', '\''));
        }

        if (parsed is not { } relation || identifiers.Count == 0)
        {
            return false;
        }

        kind = relation;
        target = identifiers[^1];
        return true;
    }

    private static List<TraceAttribute> ReadAttributes(
        JsonElement rootElement,
        string id,
        TraceSourceLocation source,
        List<TraceDiagnostic> diagnostics)
    {
        var attributes = new List<TraceAttribute>();
        if (!rootElement.TryGetProperty("attributes", out var attributesElement) ||
            attributesElement.ValueKind != JsonValueKind.Object)
        {
            return attributes;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in attributesElement.EnumerateObject())
        {
            var name = TraceAttributeNames.Normalize(property.Name);
            if (name.Length == 0 || !seen.Add(name))
            {
                continue;
            }

            var value = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString()?.Trim(),
                JsonValueKind.Number => property.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };

            if (value is null)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidAttributeValue,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = TraceIdentity.Normalize(id),
                    Source = source,
                    Message = $"Node '{id}' attribute '{property.Name}' must be a text, number or boolean value."
                });
                continue;
            }

            if (value.Length == 0)
            {
                continue;
            }

            if (name == TraceAttributeNames.Environment &&
                value.Length > TraceAttributeNames.EnvironmentMaxLength)
            {
                value = value[..TraceAttributeNames.EnvironmentMaxLength];
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidAttributeValue,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = TraceIdentity.Normalize(id),
                    Source = source,
                    Message = $"Node '{id}' attribute 'environment' was trimmed to " +
                              $"{TraceAttributeNames.EnvironmentMaxLength} characters."
                });
            }

            if (!TraceAttributeNames.IsKnownValue(name, value))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidAttributeValue,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = TraceIdentity.Normalize(id),
                    Source = source,
                    Message = $"Node '{id}' uses the unsupported {name} value '{value}'."
                });
            }

            attributes.Add(new TraceAttribute { Name = name, Value = value });
        }

        return attributes;
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record BlockResult(TraceDeclaration Declaration, string RelativePath, string ContentHash);

    /// <summary>
    /// Collects <c>[[ID]]</c> and <c>[[ID|label]]</c> references from prose. Fenced
    /// code is skipped, and each reference is attributed to the nearest preceding
    /// polypane block in the same file so the reader can navigate both ways.
    /// </summary>
    private static void CollectInlineReferences(
        string[] lines,
        string file,
        List<BlockResult> blocks,
        List<TraceInlineReference> references)
    {
        var fencedLines = FindFencedLines(lines);
        var owners = blocks
            .Select(block => (Line: block.Declaration.Source.Line, Id: block.Declaration.Id))
            .OrderBy(owner => owner.Line)
            .ToList();

        var ownerIndex = 0;
        string? owner = null;
        for (var index = 0; index < lines.Length; index++)
        {
            var lineNumber = index + 1;
            if (fencedLines.Contains(lineNumber))
            {
                continue;
            }

            while (ownerIndex < owners.Count && owners[ownerIndex].Line <= lineNumber)
            {
                owner = owners[ownerIndex].Id;
                ownerIndex++;
            }

            foreach (var match in InlineReferenceRegex().Matches(lines[index]).Cast<Match>())
            {
                var target = TraceIdentity.Normalize(match.Groups["target"].Value);
                if (target.Length == 0)
                {
                    continue;
                }

                references.Add(new TraceInlineReference
                {
                    TargetId = target,
                    OwnerId = owner,
                    Label = match.Groups["label"].Value.Trim(),
                    RawText = match.Value,
                    Source = new TraceSourceLocation(file, lineNumber)
                });
            }
        }
    }

    private static HashSet<int> FindFencedLines(string[] lines)
    {
        var fenced = new HashSet<int>();
        var index = 0;
        while (index < lines.Length)
        {
            var opening = FenceRegex().Match(lines[index]);
            if (!opening.Success)
            {
                index++;
                continue;
            }

            var closing = FindClosingFence(lines, index + 1, opening.Groups["fence"].Value);
            for (var line = index + 1; line <= Math.Min(closing + 1, lines.Length); line++)
            {
                fenced.Add(line);
            }

            index = closing + 1;
        }

        return fenced;
    }

    [GeneratedRegex("^ {0,3}(?<fence>`{3,}|~{3,})(?<info>[^`~]*)$")]
    private static partial Regex FenceRegex();

    [GeneratedRegex("^ {0,3}#{1,6}\\s+(?<text>.+?)\\s*#*\\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"\[\[(?<target>[^\[\]\|]+)(?:\|(?<label>[^\[\]]+))?\]\]")]
    private static partial Regex InlineReferenceRegex();
}
