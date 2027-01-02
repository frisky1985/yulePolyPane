using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>Action names recorded in the local audit log.</summary>
public static class TraceAuditActions
{
    public const string BaselineFreeze = "baseline.freeze";
    public const string ReviewExport = "review.export";
    public const string ImpactCompare = "impact.compare";
    public const string ImpactExport = "impact.export";
    public const string DiffExport = "diff.export";
    public const string ReqifExport = "reqif.export";
    public const string CoverageExport = "coverage.export";
    public const string GraphExport = "graph.export";
    public const string VerificationImport = "verification.import";
    public const string ReviewSessionOpen = "review.session.open";
    public const string ReviewSessionComment = "review.session.comment";
    public const string ReviewSessionClose = "review.session.close";
    public const string DocumentSave = "document.save";
    public const string DocumentEdit = "document.edit";
    public const string DocumentTransition = "document.transition";
    public const string DocumentDraft = "document.draft";
    public const string DocumentSkeleton = "document.skeleton";
    public const string DocumentSign = "document.sign";
    public const string DocumentDelete = "document.delete";
    public const string RequirementConfirm = "requirement.confirm";
    public const string RequirementReject = "requirement.reject";
    public const string AuditAnchor = "audit.anchor";
    public const string FeishuSync = "feishu.sync";
    public const string FeishuReconcile = "feishu.reconcile";
    public const string FeishuDocs = "feishu.docs";
    public const string GitLabSync = "gitlab.sync";
    public const string GitLabReconcile = "gitlab.reconcile";
    public const string TraceLink = "trace.link";
    public const string TraceUnlink = "trace.unlink";
    public const string TraceUndo = "trace.undo";
    public const string TraceDelete = "trace.delete";
    public const string TeamPush = "team.push";
    public const string ApprovalSubmit = "approval.submit";
    public const string ApprovalDecide = "approval.decide";
    public const string ApprovalWithdraw = "approval.withdraw";
    public const string TeamAuditUpload = "team.audit";
    public const string TemplateApply = "template.apply";
    public const string TraceImportApply = "trace.import.apply";
    public const string AiDraft = "ai.draft";
    public const string AiReview = "ai.review";
    public const string AiChat = "ai.chat";
    public const string AiPropose = "ai.propose";
    public const string AiApply = "ai.apply";
}

public sealed record TraceAuditEntry
{
    public required long Sequence { get; init; }
    public required DateTimeOffset At { get; init; }
    public required string Action { get; init; }
    public required string Target { get; init; }
    public string Detail { get; init; } = string.Empty;
    public required string Actor { get; init; }
    public required string PreviousHash { get; init; }
    public required string Hash { get; init; }
}

public sealed record TraceAuditVerification(
    bool IsValid,
    int Count,
    long? BrokenSequence,
    string Problem);

/// <summary>
/// Append-only local activity log stored as JSONL under
/// <c>.polypane/trace/audit.jsonl</c>. Each entry hashes its own fields plus the
/// previous hash, so a later rewrite or removed line is detectable. This is
/// tamper-evident local evidence, not an identity or signature system.
/// </summary>
public sealed class TraceAuditLog
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _projectRoot;

    public TraceAuditLog(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
        FilePath = Path.Combine(_projectRoot, ".polypane", "trace", "audit.jsonl");
    }

    public string FilePath { get; }

    public string ProjectRoot => _projectRoot;

    /// <summary>
    /// One file per entry. A JSONL file is rewritten line by line by whoever appends, so two writers
    /// or a Git merge can interleave two histories into a file that still parses; separate files make
    /// that impossible. <see cref="FilePath"/> stays readable for projects written before this layout.
    /// </summary>
    public string EntryDirectory => Path.Combine(_projectRoot, ".polypane", "trace", "audit");

    public async Task<TraceAuditEntry> AppendAsync(
        string action,
        string target,
        string detail,
        DateTimeOffset at,
        string? actor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        // Sequence number and previous hash come from the last line, so two writers would both claim
        // the same predecessor and break the chain for good. The project lock makes the read-then-append
        // step exclusive; a nested acquisition inside a confirmation is a no-op.
        using var projectLock = await TraceProjectLock
            .AcquireAsync(_projectRoot, actor ?? Environment.UserName, $"audit {action}", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadAllAsync(cancellationToken).ConfigureAwait(false);
            var previous = entries.Count == 0 ? null : entries[^1];
            var entry = new TraceAuditEntry
            {
                Sequence = (previous?.Sequence ?? 0) + 1,
                At = at,
                Action = action,
                Target = target,
                Detail = detail,
                Actor = string.IsNullOrWhiteSpace(actor) ? Environment.UserName : actor,
                PreviousHash = previous?.Hash ?? string.Empty,
                Hash = string.Empty
            };
            entry = entry with { Hash = ComputeHash(entry) };

            Directory.CreateDirectory(EntryDirectory);
            var path = Path.Combine(EntryDirectory, $"{entry.Sequence:D10}-{entry.Hash[..8]}.json");
            var temporary = path + ".tmp";
            await File
                .WriteAllTextAsync(temporary, JsonSerializer.Serialize(entry, SerializerOptions), Utf8, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            return entry;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TraceAuditEntry>> ReadAsync(
        int max = 200,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        var entries = await ReadAllAsync(cancellationToken).ConfigureAwait(false);
        return [.. entries.OrderByDescending(entry => entry.Sequence).Take(max)];
    }

    /// <summary>
    /// Rebuilds the history from the entry set instead of from line order, so a merge that brings in
    /// two independent histories is reported as a fork a person must resolve, not as silent corruption.
    /// </summary>
    public async Task<TraceAuditVerification> VerifyAsync(CancellationToken cancellationToken = default)
    {
        var entries = await ReadAllAsync(cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            return new TraceAuditVerification(true, 0, null, string.Empty);
        }

        var byHash = new Dictionary<string, TraceAuditEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!string.Equals(entry.Hash, ComputeHash(entry), StringComparison.Ordinal))
            {
                return new TraceAuditVerification(
                    false,
                    byHash.Count,
                    entry.Sequence,
                    "The entry hash does not match its content.");
            }

            byHash[entry.Hash] = entry;
        }

        var children = new Dictionary<string, List<TraceAuditEntry>>(StringComparer.Ordinal);
        var roots = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.PreviousHash.Length == 0)
            {
                roots++;
                if (entry.Sequence != 1)
                {
                    return new TraceAuditVerification(
                        false,
                        byHash.Count,
                        entry.Sequence,
                        "Only the first entry may have no previous hash.");
                }

                continue;
            }

            if (!byHash.TryGetValue(entry.PreviousHash, out var parent))
            {
                return new TraceAuditVerification(
                    false,
                    byHash.Count,
                    entry.Sequence,
                    "The previous hash does not belong to any entry: history was removed or rewritten.");
            }

            if (entry.Sequence != parent.Sequence + 1)
            {
                return new TraceAuditVerification(
                    false,
                    byHash.Count,
                    entry.Sequence,
                    $"Expected sequence {parent.Sequence + 1} but found {entry.Sequence}.");
            }

            if (!children.TryGetValue(entry.PreviousHash, out var siblings))
            {
                siblings = [];
                children[entry.PreviousHash] = siblings;
            }

            siblings.Add(entry);
        }

        if (roots > 1)
        {
            return new TraceAuditVerification(
                false,
                byHash.Count,
                null,
                $"{roots} entries claim to be the first one: two histories were written independently.");
        }

        foreach (var (predecessor, siblings) in children)
        {
            if (siblings.Count <= 1)
            {
                continue;
            }

            var sides = string.Join(", ", siblings.Select(entry => $"{entry.Actor} {entry.Action}"));
            return new TraceAuditVerification(
                false,
                byHash.Count,
                byHash[predecessor].Sequence,
                $"Two entries claim the same predecessor ({sides}). Two histories were written independently: "
                + "delete the entry files of the branch that must not survive from the audit folder, then verify again.");
        }

        return new TraceAuditVerification(true, byHash.Count, null, string.Empty);
    }

    public static string ComputeHash(TraceAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var payload = string.Join(
            '\n',
            entry.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
            entry.At.ToUniversalTime().ToString("O"),
            entry.Action,
            entry.Target,
            entry.Detail,
            entry.Actor,
            entry.PreviousHash);
        return TraceBaselineHasher.ComputeSha256(Utf8.GetBytes(payload));
    }

    private async Task<IReadOnlyList<TraceAuditEntry>> ReadAllAsync(CancellationToken cancellationToken)
    {
        var entries = new List<TraceAuditEntry>();

        // Every file is kept as written: dropping a duplicate by hash would hide a forged copy that
        // reuses another entry's hash, which is exactly what VerifyAsync has to see.
        if (File.Exists(FilePath))
        {
            foreach (var line in await File.ReadAllLinesAsync(FilePath, cancellationToken).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var entry = JsonSerializer.Deserialize<TraceAuditEntry>(line, SerializerOptions);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // A broken line is reported by VerifyAsync; reads stay usable.
                }
            }
        }

        // Current layout: one file per entry.
        if (Directory.Exists(EntryDirectory))
        {
            foreach (var file in Directory
                         .EnumerateFiles(EntryDirectory, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(item => Path.GetFileName(item), StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var entry = JsonSerializer.Deserialize<TraceAuditEntry>(
                        await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false),
                        SerializerOptions);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // Same rule as above.
                }
            }
        }

        return
        [
            .. entries
                .OrderBy(entry => entry.Sequence)
                .ThenBy(entry => entry.At)
                .ThenBy(entry => entry.Hash, StringComparer.Ordinal)
        ];
    }
}
