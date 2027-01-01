using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed record ReqGenWriteResult
{
    public required string RequirementId { get; init; }
    public required string AbsolutePath { get; init; }
    public required string RelativePath { get; init; }
    public required string ContentHash { get; init; }

    /// <summary>Prose plus the item block; the <c>polypane-doc</c> lifecycle block is excluded.</summary>
    public required string DocumentHash { get; init; }

    /// <summary>Whole-file hash, kept so a later overwrite can detect someone else's edit.</summary>
    public required string FileHash { get; init; }

    public bool Created { get; init; }
}

/// <summary>
/// Renders a confirmed requirement into <c>requirements/&lt;process&gt;/&lt;ID&gt;.md</c> and writes it
/// once. The file carries the editable prose the people maintain plus the two fenced blocks the
/// scanners need: the <c>polypane</c> item declaration and the <c>polypane-doc</c> record that the
/// document lifecycle and the approval signature work on (spec FR-4.2).
///
/// Nothing is overwritten silently: an existing file is only replaced when the caller passes the
/// hash it reviewed, which is the same guard the inline editor uses.
/// </summary>
public sealed class ReqGenWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates =
        new(StringComparer.Ordinal);

    private readonly string _projectRoot;

    public ReqGenWriter(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public string ProjectRoot => _projectRoot;

    public string PathOf(ReqGenSlots slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var id = TraceIdentity.Normalize(slots.Id);
        if (!ReqGenValidator.IsValidId(id))
        {
            throw new ArgumentException($"'{slots.Id}' is not a usable requirement identifier.", nameof(slots));
        }

        var process = slots.Process.Trim();
        if (!TraceProcessValues.IsKnown(process))
        {
            throw new ArgumentException($"'{slots.Process}' is not a known process.", nameof(slots));
        }

        return Path.Combine(
            _projectRoot,
            "requirements",
            TraceProcessValues.Canonicalize(process).ToLowerInvariant(),
            id + ".md");
    }

    public string RelativePathOf(ReqGenSlots slots) =>
        Path.GetRelativePath(_projectRoot, PathOf(slots)).Replace('\\', '/');

    /// <summary>The document id paired with an item id, e.g. <c>DOC-SYSR-001</c>.</summary>
    public static string DocumentIdOf(string requirementId) =>
        "DOC-" + TraceIdentity.Normalize(requirementId);

    /// <summary>
    /// Hash of the requirement content the reviewer approved. It covers the slots only, so it stays
    /// stable across formatting of the surrounding file and changes whenever a word of the
    /// requirement changes.
    /// </summary>
    public static string ContentHash(ReqGenSlots slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var builder = new StringBuilder();
        builder.Append("id:").Append(TraceIdentity.Normalize(slots.Id)).Append('\n');
        builder.Append("kind:").Append(slots.Kind).Append('\n');
        builder.Append("title:").Append(slots.Title.Trim()).Append('\n');
        builder.Append("description:").Append(slots.Description.Trim()).Append('\n');
        foreach (var criterion in slots.AcceptanceLines)
        {
            builder.Append("acceptance:").Append(criterion).Append('\n');
        }

        builder.Append("verification:").Append(slots.Verification.Trim().ToLowerInvariant()).Append('\n');
        builder.Append("process:").Append(CanonicalProcess(slots)).Append('\n');
        builder.Append("owner:").Append(slots.Owner.Trim()).Append('\n');
        foreach (var link in NormalizedLinks(slots))
        {
            builder.Append("link:").Append(link).Append('\n');
        }

        builder.Append("rationale:").Append(slots.Rationale.Trim()).Append('\n');
        return TraceBaselineHasher.ComputeSha256(ReqGenJson.Utf8.GetBytes(builder.ToString()));
    }

    public static string Render(ReqGenSlots slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var id = TraceIdentity.Normalize(slots.Id);
        var title = slots.Title.Trim();
        if (title.Length == 0)
        {
            throw new ArgumentException("A title is required.", nameof(slots));
        }

        var process = CanonicalProcess(slots);
        var owner = slots.Owner.Trim();
        var verification = slots.Verification.Trim().ToLowerInvariant();
        var links = NormalizedLinks(slots);

        var builder = new StringBuilder();
        builder.Append("# ").Append(title).Append("\n\n");
        builder.Append("- Identifier: `").Append(id).Append("`\n");
        builder.Append("- Process: `").Append(process).Append("`\n");
        builder.Append("- Verification: `").Append(verification).Append("`\n");
        builder.Append("- Owner: `").Append(owner).Append("`\n\n");

        builder.Append("## Description\n\n").Append(slots.Description.Trim()).Append("\n\n");
        builder.Append("## Acceptance criteria\n\n");
        foreach (var criterion in slots.AcceptanceLines)
        {
            builder.Append("- ").Append(criterion).Append('\n');
        }

        builder.Append('\n');
        if (slots.Rationale.Trim().Length > 0)
        {
            builder.Append("## Rationale\n\n").Append(slots.Rationale.Trim()).Append("\n\n");
        }

        var item = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["kind"] = slots.Kind.ToString(),
            ["processes"] = new[] { process },
            ["attributes"] = new Dictionary<string, object?>
            {
                ["status"] = "draft",
                ["owner"] = owner,
                ["verification"] = verification
            },
            ["links"] = links.Select(target => new Dictionary<string, object?>
            {
                ["type"] = TraceRelationKind.Refines.ToDeclarationName(),
                ["target"] = target
            }).ToArray()
        };
        builder.Append("```polypane\n")
            .Append(JsonSerializer.Serialize(item, TraceMarkdownTemplates.JsonOptions))
            .Append("\n```\n\n");

        // The document record stays Draft: confirmation is not approval, and the signature over an
        // approved document remains a separate, human action (spec §7).
        var document = new Dictionary<string, object?>
        {
            ["id"] = DocumentIdOf(id),
            ["title"] = title,
            ["version"] = "0.1.0",
            ["status"] = "draft",
            ["owner"] = owner,
            ["links"] = links
        };
        builder.Append("```polypane-doc\n")
            .Append(JsonSerializer.Serialize(document, TraceMarkdownTemplates.JsonOptions))
            .Append("\n```\n");
        return builder.ToString();
    }

    public async Task<ReqGenWriteResult> WriteAsync(
        ReqGenSlots slots,
        string expectedContentHash = "",
        string expectedFileHash = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var path = PathOf(slots);
        var relative = Path.GetRelativePath(_projectRoot, path).Replace('\\', '/');
        var contentHash = ContentHash(slots);
        var markdown = Render(slots);
        var gate = FileGates.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var exists = File.Exists(path);
            if (exists && string.IsNullOrEmpty(expectedContentHash) && string.IsNullOrEmpty(expectedFileHash))
            {
                throw new ReqGenWriteConflictException(
                    relative,
                    $"'{relative}' already exists; confirm against the version that was reviewed instead of replacing it.");
            }

            if (!string.IsNullOrEmpty(expectedContentHash) &&
                !string.Equals(DocumentHashOfFile(path), expectedContentHash, StringComparison.Ordinal))
            {
                throw new ReqGenWriteConflictException(
                    relative,
                    $"'{relative}' changed since it was read; re-scan the project before confirming.");
            }

            if (!string.IsNullOrEmpty(expectedFileHash) && !TraceWriteGuard.StillMatches(path, expectedFileHash))
            {
                throw new ReqGenWriteConflictException(
                    relative,
                    $"'{relative}' changed since it was read; re-scan the project before confirming.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, markdown, ReqGenJson.Utf8, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            return new ReqGenWriteResult
            {
                RequirementId = TraceIdentity.Normalize(slots.Id),
                AbsolutePath = path,
                RelativePath = relative,
                ContentHash = contentHash,
                DocumentHash = DocumentHashOfFile(path),
                FileHash = TraceWriteGuard.HashFile(path),
                Created = !exists
            };
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Hash of what the reviewer confirmed: the prose and the <c>polypane</c> item block, with the
    /// <c>polypane-doc</c> lifecycle block removed. Approving the document changes only that block, so
    /// an approval or a version bump must not make the confirmation look stale (spec FR-4.2).
    /// </summary>
    public static string DocumentHash(string markdown) =>
        TraceBaselineHasher.ComputeSha256(ReqGenJson.Utf8.GetBytes(WithoutDocumentBlock(markdown)));

    public static string DocumentHashOfFile(string path) =>
        File.Exists(path) ? DocumentHash(File.ReadAllText(path)) : string.Empty;

    private static string WithoutDocumentBlock(string markdown)
    {
        var lines = (markdown ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');
        var kept = new List<string>(lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            if (!IsDocumentFence(trimmed))
            {
                kept.Add(lines[index]);
                continue;
            }

            var fence = trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~" : "```";
            index++;
            while (index < lines.Length && !lines[index].Trim().StartsWith(fence, StringComparison.Ordinal))
            {
                index++;
            }
        }

        return string.Join('\n', kept).Trim();
    }

    private static bool IsDocumentFence(string line) =>
        line is "```polypane-doc" or "~~~polypane-doc";

    private static string CanonicalProcess(ReqGenSlots slots)
    {
        var process = slots.Process.Trim();
        return TraceProcessValues.IsKnown(process) ? TraceProcessValues.Canonicalize(process) : process;
    }

    private static IReadOnlyList<string> NormalizedLinks(ReqGenSlots slots) =>
        [.. slots.Links
            .Select(TraceIdentity.Normalize)
            .Where(link => link.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
}
