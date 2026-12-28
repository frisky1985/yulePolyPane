using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// SUP.7 document lifecycle. Only <see cref="Approved"/> and <see cref="Released"/>
/// count as approved; <see cref="Obsolete"/> is a retired but approved record.
/// </summary>
public enum SupDocumentStatus
{
    Draft,
    InReview,
    Approved,
    Released,
    Obsolete
}

public static class SupDocumentStatuses
{
    public static IReadOnlyList<SupDocumentStatus> All { get; } = Enum.GetValues<SupDocumentStatus>();

    public static bool IsApproved(SupDocumentStatus status) =>
        status is SupDocumentStatus.Approved or SupDocumentStatus.Released;

    public static bool TryParse(string? value, out SupDocumentStatus status)
    {
        status = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToString(), value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                status = candidate;
                return true;
            }
        }

        return false;
    }
}

/// <summary>Recognised <c>kind</c> values for managed documents.</summary>
public static class SupDocumentKinds
{
    public const string Requirement = "requirement";
    public const string Wiki = "wiki";

    public static bool TryNormalize(string? value, out string kind)
    {
        kind = Requirement;
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || string.Equals(text, Requirement, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(text, Wiki, StringComparison.OrdinalIgnoreCase))
        {
            kind = Wiki;
            return true;
        }

        return false;
    }

    public static bool IsWiki(string? kind) =>
        string.Equals(kind?.Trim(), Wiki, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A managed document declared in a fenced <c>polypane-doc</c> block. Documents are
/// configuration items but never trace nodes; links are validated against the graph.
/// </summary>
public sealed record SupDocument
{
    public required string Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public SupDocumentStatus Status { get; init; } = SupDocumentStatus.Draft;
    public string Owner { get; init; } = string.Empty;
    public string ApprovedBy { get; init; } = string.Empty;
    public IReadOnlyList<string> Links { get; init; } = [];

    /// <summary>Content class, <c>requirement</c> or <c>wiki</c>; omitted means requirement.</summary>
    public string Kind { get; init; } = SupDocumentKinds.Requirement;

    /// <summary>Free-form labels used for knowledge grouping; never used for rule decisions.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Knowledge pages register as configuration items but never supply SUP.7 by default.</summary>
    public bool IsWiki => SupDocumentKinds.IsWiki(Kind);

    /// <summary>
    /// Processes this record provides evidence for. Empty means the legacy default,
    /// a plain SUP.7 controlled document; engineering processes use trace items.
    /// </summary>
    public IReadOnlyList<string> Processes { get; init; } = [];

    /// <summary>Catalog evidence type matched against <see cref="AspiceEvidenceSlot.EvidenceType"/>.</summary>
    public string EvidenceType { get; init; } = string.Empty;

    /// <summary>Explicit exemption; requires <see cref="Owner"/> and <see cref="Rationale"/>.</summary>
    public bool NotApplicable { get; init; }

    public string Rationale { get; init; } = string.Empty;

    /// <summary>External pointer recorded by the project; never treated as verified evidence.</summary>
    public string ExternalRef { get; init; } = string.Empty;

    /// <summary>ISO-8601 time the approval was recorded, when the project declares it.</summary>
    public string ApprovedAt { get; init; } = string.Empty;

    /// <summary>Reference to the approval or review record, when one exists.</summary>
    public string ApprovalId { get; init; } = string.Empty;

    /// <summary>Id of the document this version replaces.</summary>
    public string Supersedes { get; init; } = string.Empty;

    public required TraceSourceLocation Source { get; init; }
    public required string Revision { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Id : Title;

    public string VersionText => string.IsNullOrWhiteSpace(Version) ? "unversioned" : $"v{Version}";

    public bool IsApproved => SupDocumentStatuses.IsApproved(Status);
}

public sealed record SupDocumentScanResult
{
    public required string RootPath { get; init; }
    public required string Revision { get; init; }
    public IReadOnlyList<SupDocument> Documents { get; init; } = [];
    public IReadOnlyList<TraceDiagnostic> Diagnostics { get; init; } = [];

    public static SupDocumentScanResult Empty(string rootPath) => new()
    {
        RootPath = rootPath,
        Revision = string.Empty
    };
}

/// <summary>
/// Scans Markdown files for fenced <c>polypane-doc</c> JSON blocks. Trace blocks are
/// ignored, so documents and work products can live in the same file.
/// </summary>
public sealed partial class SupDocumentScanner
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

    public SupDocumentScanner()
        : this(GitRevisionReader.TryGetHeadSha)
    {
    }

    internal SupDocumentScanner(Func<string, string?> readGitHead)
    {
        _readGitHead = readGitHead;
    }

    public async Task<SupDocumentScanResult> ScanAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
        {
            return SupDocumentScanResult.Empty(root);
        }

        var documents = new List<SupDocument>();
        var diagnostics = new List<TraceDiagnostic>();
        var seen = new Dictionary<string, SupDocument>(StringComparer.Ordinal);
        var versionParts = new List<string>();
        var gitHead = _readGitHead(root);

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

            var headings = FindHeadings(lines);
            foreach (var block in ParseBlocks(lines, file, headings, root, diagnostics))
            {
                var key = TraceIdentity.CreateKey(block.Document.Id);
                if (seen.TryGetValue(key, out var existing))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.DuplicateDocumentId,
                        Severity = TraceDiagnosticSeverity.Error,
                        NodeId = block.Document.Id,
                        Source = block.Document.Source,
                        Message = $"Document '{block.Document.Id}' is declared more than once. Keeping {existing.Source.DisplayName} and ignoring {block.Document.Source.DisplayName}."
                    });
                    continue;
                }

                seen[key] = block.Document;
                documents.Add(block.Document);
                versionParts.Add($"{block.RelativePath}:{block.ContentHash}");
            }
        }

        var revision = gitHead ?? $"sha256:{MarkdownTraceScanner.HashText(string.Join('\n', versionParts))}";
        return new SupDocumentScanResult
        {
            RootPath = root,
            Revision = revision,
            Documents = documents,
            Diagnostics = diagnostics
        };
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

    private static List<DocumentBlock> ParseBlocks(
        string[] lines,
        string file,
        List<(int Index, string Text)> headings,
        string root,
        List<TraceDiagnostic> diagnostics)
    {
        var results = new List<DocumentBlock>();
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
            if (!string.Equals(info, "polypane-doc", StringComparison.OrdinalIgnoreCase))
            {
                index = closing + 1;
                continue;
            }

            var content = string.Join('\n', lines[(index + 1)..closing]);
            var source = new TraceSourceLocation(file, index + 1);
            var contentHash = MarkdownTraceScanner.HashText(content);
            var document = ParseDocument(content, source, contentHash, headings, index, closing, diagnostics);
            if (document is not null)
            {
                results.Add(new DocumentBlock(document, Path.GetRelativePath(root, file), contentHash));
            }

            index = closing + 1;
        }

        return results;
    }

    private static SupDocument? ParseDocument(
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
                Code = TraceDiagnosticCode.InvalidDocumentJson,
                Severity = TraceDiagnosticSeverity.Error,
                Source = source,
                Message = $"The polypane-doc block at {source.DisplayName} is not valid JSON: {exception.Message}"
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
                    Code = TraceDiagnosticCode.InvalidDocumentJson,
                    Severity = TraceDiagnosticSeverity.Error,
                    Source = source,
                    Message = $"The polypane-doc block at {source.DisplayName} must be a JSON object."
                });
                return null;
            }

            var id = ReadString(rootElement, "id");
            if (!TraceIdentity.IsValid(id))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingDocumentId,
                    Severity = TraceDiagnosticSeverity.Error,
                    Source = source,
                    Message = $"The polypane-doc block at {source.DisplayName} has no stable 'id'."
                });
                return null;
            }

            var normalizedId = TraceIdentity.Normalize(id);
            var status = SupDocumentStatus.Draft;
            var statusText = ReadString(rootElement, "status");
            if (string.IsNullOrWhiteSpace(statusText))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownDocumentStatus,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = normalizedId,
                    Source = source,
                    Message = $"Document '{normalizedId}' has no 'status'; treating it as Draft."
                });
            }
            else if (!SupDocumentStatuses.TryParse(statusText, out status))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownDocumentStatus,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = normalizedId,
                    Source = source,
                    Message = $"Document '{normalizedId}' declares the unknown status '{statusText}'."
                });
                return null;
            }

            var version = ReadString(rootElement, "version")?.Trim() ?? string.Empty;
            if (version.Length == 0)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingDocumentVersion,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = normalizedId,
                    Source = source,
                    Message = $"Document '{normalizedId}' has no 'version'."
                });
            }

            var links = new List<string>();
            if (rootElement.TryGetProperty("links", out var linksElement) &&
                linksElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var linkElement in linksElement.EnumerateArray())
                {
                    if (linkElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var target = TraceIdentity.Normalize(linkElement.GetString());
                    if (target.Length == 0)
                    {
                        continue;
                    }

                    if (!links.Contains(target, StringComparer.OrdinalIgnoreCase))
                    {
                        links.Add(target);
                    }
                }
            }

            var explicitTitle = ReadString(rootElement, "title");
            var title = !string.IsNullOrWhiteSpace(explicitTitle)
                ? explicitTitle.Trim()
                : FindHeading(headings, openingIndex, closingIndex);

            var kindText = ReadString(rootElement, "kind");
            var kind = SupDocumentKinds.Requirement;
            if (!SupDocumentKinds.TryNormalize(kindText, out kind))
            {
                kind = SupDocumentKinds.Requirement;
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownDocumentKind,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = normalizedId,
                    Source = source,
                    Message = $"Document '{normalizedId}' declares the unknown kind '{kindText}'; it is treated as a requirement."
                });
            }

            var owner = ReadString(rootElement, "owner")?.Trim() ?? string.Empty;
            var processes = ReadProcesses(rootElement, normalizedId, source, diagnostics, SupDocumentKinds.IsWiki(kind));
            var evidenceType = ReadString(rootElement, "evidenceType")?.Trim() ?? string.Empty;
            if (evidenceType.Length > 0 &&
                !Aspice31EvidenceCatalog.AllSlots.Any(slot =>
                    string.Equals(slot.EvidenceType, evidenceType, StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownDocumentEvidenceType,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = normalizedId,
                    Source = source,
                    Message = $"Document '{normalizedId}' declares the unknown evidenceType '{evidenceType}'; it will not match any catalog slot."
                });
            }

            var notApplicable = rootElement.TryGetProperty("notApplicable", out var notApplicableElement) &&
                                notApplicableElement.ValueKind == JsonValueKind.True;
            var rationale = ReadString(rootElement, "rationale")?.Trim() ?? string.Empty;
            var externalRef = ReadString(rootElement, "externalRef")?.Trim() ?? string.Empty;
            if (notApplicable && (owner.Length == 0 || rationale.Length == 0))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.IncompleteNotApplicableDocument,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = normalizedId,
                    Source = source,
                    Message = $"Document '{normalizedId}' is marked notApplicable but lacks 'owner' or 'rationale'; the exemption cannot be accepted."
                });
            }

            return new SupDocument
            {
                Id = normalizedId,
                Title = title ?? string.Empty,
                Version = version,
                Status = status,
                Owner = owner,
                ApprovedBy = ReadString(rootElement, "approvedBy")?.Trim() ?? string.Empty,
                Links = links,
                Kind = kind,
                Tags = ReadTags(rootElement),
                Processes = processes,
                EvidenceType = evidenceType,
                NotApplicable = notApplicable,
                Rationale = rationale,
                ExternalRef = externalRef,
                ApprovedAt = ReadString(rootElement, "approvedAt")?.Trim() ?? string.Empty,
                ApprovalId = ReadString(rootElement, "approvalId")?.Trim() ?? string.Empty,
                Supersedes = ReadString(rootElement, "supersedes")?.Trim() ?? string.Empty,
                Source = source,
                Revision = revision
            };
        }
    }

    private static List<string> ReadProcesses(
        JsonElement rootElement,
        string documentId,
        TraceSourceLocation source,
        List<TraceDiagnostic> diagnostics,
        bool isWiki)
    {
        var processes = new List<string>();
        if (!rootElement.TryGetProperty("processes", out var processesElement))
        {
            if (!isWiki)
            {
                processes.Add("SUP.7");
            }

            return processes;
        }

        if (processesElement.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(new TraceDiagnostic
            {
                Code = TraceDiagnosticCode.UnknownDocumentProcess,
                Severity = TraceDiagnosticSeverity.Warning,
                NodeId = documentId,
                Source = source,
                Message = $"Document '{documentId}' declares 'processes' but it is not an array; no process evidence is assigned."
            });
            return processes;
        }

        foreach (var processElement in processesElement.EnumerateArray())
        {
            if (processElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var declared = processElement.GetString()?.Trim() ?? string.Empty;
            if (declared.Length == 0)
            {
                continue;
            }

            if (!Aspice31EvidenceCatalog.IsKnownProcess(declared))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownDocumentProcess,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = documentId,
                    Source = source,
                    Message = $"Document '{documentId}' declares the unknown process '{declared}'; it is ignored for process evidence."
                });
                continue;
            }

            var canonical = Aspice31EvidenceCatalog.Canonicalize(declared);
            if (!processes.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                processes.Add(canonical);
            }
        }

        return processes;
    }

    private static List<string> ReadTags(JsonElement rootElement)
    {
        var tags = new List<string>();
        if (!rootElement.TryGetProperty("tags", out var tagsElement) ||
            tagsElement.ValueKind != JsonValueKind.Array)
        {
            return tags;
        }

        foreach (var tagElement in tagsElement.EnumerateArray())
        {
            if (tagElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var tag = tagElement.GetString()?.Trim() ?? string.Empty;
            if (tag.Length > 0 && !tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                tags.Add(tag);
            }
        }

        return tags;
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

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record DocumentBlock(SupDocument Document, string RelativePath, string ContentHash);

    [GeneratedRegex("^ {0,3}(?<fence>`{3,}|~{3,})(?<info>[^`~]*)$")]
    private static partial Regex FenceRegex();

    [GeneratedRegex("^ {0,3}#{1,6}\\s+(?<text>.+?)\\s*#*\\s*$")]
    private static partial Regex HeadingRegex();
}

public static class SupDocuments
{
    /// <summary>
    /// Document links may point at work products or other documents. Unresolved
    /// targets are warnings: they never block freezing but they should be fixed.
    /// </summary>
    public static IReadOnlyList<TraceDiagnostic> ValidateLinks(
        IEnumerable<SupDocument> documents,
        TraceGraph graph)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(graph);
        var documentKeys = documents
            .Select(document => TraceIdentity.CreateKey(document.Id))
            .ToHashSet(StringComparer.Ordinal);
        var diagnostics = new List<TraceDiagnostic>();
        foreach (var document in documents)
        {
            foreach (var link in document.Links)
            {
                if (graph.TryGetNode(link, out _) ||
                    documentKeys.Contains(TraceIdentity.CreateKey(link)))
                {
                    continue;
                }

                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownDocumentLink,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = document.Id,
                    Source = document.Source,
                    Message = $"Document '{document.Id}' links to '{link}', which is not in the trace graph or the document set."
                });
            }
        }

        return diagnostics;
    }
}
