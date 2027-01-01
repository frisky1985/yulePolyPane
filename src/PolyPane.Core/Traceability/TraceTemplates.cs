using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed record TraceItemTemplateRequest
{
    public required string Id { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public required string Title { get; init; }
    public string? Process { get; init; }
    public string Owner { get; init; } = string.Empty;
    public string Verification { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public IReadOnlyList<TraceLinkDeclaration> Links { get; init; } = [];
}

public sealed record TraceDocumentTemplateRequest
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Version { get; init; } = "0.1.0";
    public string Owner { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>Owning process; documents are filed under <c>documents/&lt;process&gt;/</c> when set.</summary>
    public string? Process { get; init; }

    public IReadOnlyList<string> Links { get; init; } = [];
}

public sealed record TraceTemplateWriteResult(string Id, string Path, bool Appended);

/// <summary>Builds editable Markdown with the fenced declarations used by the scanners.</summary>
public static class TraceMarkdownTemplates
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string RenderItem(TraceItemTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = RequireSingleLine(request.Id, "Item ID");
        var title = RequireSingleLine(request.Title, "Title");
        if (!Enum.IsDefined(request.Kind))
        {
            throw new ArgumentException("Select a valid item kind.", nameof(request));
        }

        var process = ResolveProcess(request.Kind, request.Process);
        var owner = OptionalSingleLine(request.Owner, "Owner");
        var verification = OptionalSingleLine(request.Verification, "Verification");
        if (verification.Length > 0 && !TraceAttributeNames.IsKnownValue(TraceAttributeNames.Verification, verification))
        {
            throw new ArgumentException($"Unknown verification method '{verification}'.", nameof(request));
        }

        foreach (var link in request.Links)
        {
            if (!TraceIdentity.IsValid(link.Target))
            {
                throw new ArgumentException("A link needs a target item ID.", nameof(request));
            }
        }

        var attributes = new Dictionary<string, object?>
        {
            ["status"] = "draft"
        };
        if (owner.Length > 0)
        {
            attributes["owner"] = owner;
        }

        if (verification.Length > 0)
        {
            attributes["verification"] = verification;
        }

        var declaration = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["kind"] = request.Kind.ToString(),
            ["processes"] = process.Length > 0 ? new[] { process } : [],
            ["attributes"] = attributes,
            ["links"] = request.Links.Select(link => new
            {
                type = link.Kind.ToDeclarationName(),
                target = TraceIdentity.Normalize(link.Target)
            }).ToArray()
        };
        var body = request.Body.Trim().Length > 0
            ? request.Body.Trim()
            : $"Describe the {request.Kind.ToString()} here. Add acceptance criteria, rationale, and assumptions.";

        return $"# {title}\n\n## {title}\n\n{body}\n\n```polypane\n{JsonSerializer.Serialize(declaration, JsonOptions)}\n```";
    }

    public static string RenderDocument(TraceDocumentTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = RequireSingleLine(request.Id, "Document ID");
        var title = RequireSingleLine(request.Title, "Title");
        var version = RequireSingleLine(request.Version, "Version");
        var owner = OptionalSingleLine(request.Owner, "Owner");
        var links = request.Links
            .Select(TraceIdentity.Normalize)
            .Where(link => link.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var declaration = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["title"] = title,
            ["version"] = version,
            ["status"] = "draft",
            ["links"] = links
        };
        if (owner.Length > 0)
        {
            declaration["owner"] = owner;
        }

        var body = request.Body.Trim().Length > 0
            ? request.Body.Trim()
            : "## Purpose\n\nDescribe the purpose and scope of this document.\n\n## Content\n\nWrite the controlled content here.\n\n## Review record\n\n- Reviewer:\n- Decision:\n- Notes:";
        return $"# {title}\n\n{body}\n\n```polypane-doc\n{JsonSerializer.Serialize(declaration, JsonOptions)}\n```";
    }

    public static string DefaultItemPath(TraceItemTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var process = ResolveProcess(request.Kind, request.Process);
        var folder = process.Length > 0 ? process.ToLowerInvariant() : "unassigned";
        return $"requirements/{folder}/{FileSegment(request.Id)}.md";
    }

    public static string DefaultDocumentPath(TraceDocumentTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var folder = ProcessFolder(request.Process);
        return folder.Length == 0
            ? $"documents/{FileSegment(request.Id)}.md"
            : $"documents/{folder}/{FileSegment(request.Id)}.md";
    }

    /// <summary>
    /// Keeps the module folder the generator picked and takes only the file name from what the person
    /// typed. Placement follows the module, never the name: a note called <c>my-notes.txt</c> created
    /// while SYS.1 is selected belongs in <c>documents/sys.1/</c>, not in the project root.
    /// </summary>
    public static string KeepFolder(string generatedPath, string requestedName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generatedPath);
        var name = Path.GetFileName((requestedName ?? string.Empty).Trim().Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(name))
        {
            return generatedPath;
        }

        // Everything PolyPane manages is Markdown: a typed .txt would be written and then never
        // scanned, so the extension is normalized instead of honoured.
        name = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return generatedPath;
        }

        name += ".md";
        var normalized = generatedPath.Replace('\\', '/');
        var folder = Path.GetDirectoryName(normalized);
        return string.IsNullOrEmpty(folder) ? name : $"{folder.Replace('\\', '/')}/{name}";
    }

    private static string ProcessFolder(string? requested)    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return string.Empty;
        }

        var process = requested.Trim();
        return TraceProcessValues.IsKnown(process)
            ? TraceProcessValues.Canonicalize(process).ToLowerInvariant()
            : throw new ArgumentException($"Unknown process '{process}'.", nameof(requested));
    }

    private static string ResolveProcess(TraceNodeKind kind, string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return TraceProcessRules.DefaultProcessFor(kind) ?? string.Empty;
        }

        var process = requested.Trim();
        return TraceProcessValues.IsKnown(process)
            ? TraceProcessValues.Canonicalize(process)
            : throw new ArgumentException($"Unknown process '{process}'.", nameof(requested));
    }

    private static string FileSegment(string id)
    {
        var value = RequireSingleLine(id, "ID");
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '/', '\\', '|', '?', '*' };
        return string.Concat(value.Select(character =>
            char.IsWhiteSpace(character) || invalid.Contains(character) ? '-' : character));
    }

    private static string RequireSingleLine(string? value, string label)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new ArgumentException($"{label} is required.");
        }

        if (text.Contains('\r') || text.Contains('\n'))
        {
            throw new ArgumentException($"{label} must stay on one line.");
        }

        return text;
    }

    private static string OptionalSingleLine(string? value, string label) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : RequireSingleLine(value, label);
}

/// <summary>Creates or appends Markdown templates without overwriting existing prose.</summary>
public sealed class TraceTemplateWriter
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _projectRoot;

    public TraceTemplateWriter(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public Task<TraceTemplateWriteResult> CreateItemAsync(
        TraceItemTemplateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return WriteAsync(
            TraceIdentity.Normalize(request.Id),
            string.IsNullOrWhiteSpace(request.RelativePath)
                ? TraceMarkdownTemplates.DefaultItemPath(request)
                : request.RelativePath,
            TraceMarkdownTemplates.RenderItem(request),
            cancellationToken);
    }

    public Task<TraceTemplateWriteResult> CreateDocumentAsync(
        TraceDocumentTemplateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return WriteAsync(
            TraceIdentity.Normalize(request.Id),
            string.IsNullOrWhiteSpace(request.RelativePath)
                ? TraceMarkdownTemplates.DefaultDocumentPath(request)
                : request.RelativePath,
            TraceMarkdownTemplates.RenderDocument(request),
            cancellationToken);
    }

    /// <summary>
    /// Writes an import result next to the project sources. Existing prose is only
    /// appended to; identifiers that already exist anywhere in the project are rejected.
    /// </summary>
    public async Task<TraceImportWriteResult> AppendImportAsync(
        string relativePath,
        TraceImportResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var path = ResolvePath(relativePath);
        await EnsureUniqueIdsAsync(
            result.Items.Select(item => item.Id).ToArray(),
            cancellationToken).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var markdown = result.Markdown.EndsWith('\n') ? result.Markdown : result.Markdown + "\n";
        var appended = File.Exists(path) && new FileInfo(path).Length > 0;
        if (!appended)
        {
            await File.WriteAllTextAsync(path, markdown, Utf8, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var existing = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var separator = existing.EndsWith("\n\n", StringComparison.Ordinal)
                ? string.Empty
                : existing.EndsWith('\n') ? "\n" : "\n\n";
            await File.AppendAllTextAsync(path, separator + markdown, Utf8, cancellationToken).ConfigureAwait(false);
        }

        var checklistPath = Path.Combine(
            directory,
            Path.GetFileNameWithoutExtension(path) + ".checklist.md");
        await File.WriteAllTextAsync(
            checklistPath,
            RenderImportChecklist(result, Path.GetRelativePath(_projectRoot, path)),
            Utf8,
            cancellationToken).ConfigureAwait(false);
        return new TraceImportWriteResult(path, result.ItemCount, appended, checklistPath);
    }

    private static string RenderImportChecklist(TraceImportResult result, string relativeTarget)
    {
        var builder = new StringBuilder();
        builder.Append("# Import checklist · ").Append(result.SourceFileName).Append('\n');
        builder.Append('\n');
        builder.Append("- Target: `").Append(relativeTarget).Append("`\n");
        builder.Append("- Items: ").Append(result.ItemCount).Append('\n');
        builder.Append("- Review notes: ").Append(result.Checklist.Count).Append('\n');
        builder.Append('\n');
        if (result.Checklist.Count == 0)
        {
            builder.Append("No review notes; every source block mapped.\n");
            return builder.ToString();
        }

        builder.Append("| Code | Location | Identifier | Note |\n");
        builder.Append("| --- | --- | --- | --- |\n");
        foreach (var entry in result.Checklist)
        {
            builder.Append("| ").Append(entry.Code)
                .Append(" | ").Append(EscapeCell(entry.Location))
                .Append(" | ").Append(EscapeCell(entry.Identifier ?? string.Empty))
                .Append(" | ").Append(EscapeCell(entry.Message))
                .Append(" |\n");
        }

        return builder.ToString();
    }

    private static string EscapeCell(string value) =>
        value.Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace("|", "\\|", StringComparison.Ordinal);

    private async Task<TraceTemplateWriteResult> WriteAsync(
        string id,
        string requestedPath,
        string template,
        CancellationToken cancellationToken)
    {
        var path = ResolvePath(requestedPath);
        await EnsureUniqueIdAsync(id, cancellationToken).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        if (!File.Exists(path))
        {
            await File.WriteAllTextAsync(path, template + "\n", Utf8, cancellationToken).ConfigureAwait(false);
            return new TraceTemplateWriteResult(id, path, false);
        }

        var existing = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        var separator = existing.Length == 0 || existing.EndsWith("\n\n", StringComparison.Ordinal)
            ? string.Empty
            : existing.EndsWith('\n') ? "\n" : "\n\n";
        await File.AppendAllTextAsync(path, separator + template + "\n", Utf8, cancellationToken).ConfigureAwait(false);
        return new TraceTemplateWriteResult(id, path, true);
    }

    private Task EnsureUniqueIdAsync(string id, CancellationToken cancellationToken) =>
        EnsureUniqueIdsAsync([id], cancellationToken);

    private async Task EnsureUniqueIdsAsync(
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var items = await new MarkdownTraceScanner().ScanAsync(_projectRoot, cancellationToken).ConfigureAwait(false);
        var documents = await new SupDocumentScanner().ScanAsync(_projectRoot, cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
        {
            var normalized = TraceIdentity.Normalize(id);
            if (items.Declarations.Any(item => TraceIdentity.IsSameId(item.Id, normalized)))
            {
                throw new InvalidOperationException($"Item ID '{normalized}' already exists.");
            }

            if (documents.Documents.Any(document => TraceIdentity.IsSameId(document.Id, normalized)))
            {
                throw new InvalidOperationException($"Document ID '{normalized}' already exists.");
            }
        }
    }

    private string ResolvePath(string requestedPath)
    {
        var text = requestedPath.Trim();
        if (text.Length == 0 || text.Contains('\r') || text.Contains('\n'))
        {
            throw new ArgumentException("A Markdown file path is required.", nameof(requestedPath));
        }

        var normalized = text.Replace('\\', '/');
        var path = Path.GetFullPath(Path.IsPathRooted(normalized)
            ? normalized
            : Path.Combine(_projectRoot, normalized));
        var relative = Path.GetRelativePath(_projectRoot, path);
        if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw new ArgumentException("The file must stay inside the scanned project.", nameof(requestedPath));
        }

        if (!string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The target file must use the .md extension.", nameof(requestedPath));
        }

        return path;
    }
}
