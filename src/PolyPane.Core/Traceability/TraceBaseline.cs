using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// A frozen, immutable view of the trace graph and its process assessment.
/// Baselines form a hash chain: each one records the previous baseline hash.
/// </summary>
public sealed record TraceBaseline
{
    public required string BaselineId { get; init; }
    public required DateTimeOffset FrozenAt { get; init; }
    public required string SourceRevision { get; init; }
    public required string PreviousBaselineId { get; init; }
    public required string PreviousHash { get; init; }
    public required string GraphDigest { get; init; }
    public required string ContentHash { get; init; }
    public required IReadOnlyList<TraceNode> Nodes { get; init; }
    public required IReadOnlyList<TraceRelation> Relations { get; init; }
    public required IReadOnlyList<TraceProcessAssessment> Processes { get; init; }
    public IReadOnlyList<SupDocument> Documents { get; init; } = [];

    public int NodeCount => Nodes.Count;

    public int RelationCount => Relations.Count;

    public int DocumentCount => Documents.Count;
}

public sealed record TraceFreezeResult(
    TraceBaseline? Baseline,
    IReadOnlyList<TraceDiagnostic> Blockers,
    string? Path)
{
    public bool Frozen => Baseline is not null;
}

public sealed record TraceBaselineChainResult(bool IsValid, IReadOnlyList<string> Problems);

/// <summary>
/// Deterministic SHA-256 digests over the canonical baseline payload. Source file
/// paths are excluded so moving a project does not invalidate frozen evidence.
/// </summary>
public static class TraceBaselineHasher
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string ComputeGraphDigest(
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyList<TraceRelation> relations,
        IReadOnlyList<TraceProcessAssessment> processes,
        string sourceRevision,
        IReadOnlyList<SupDocument>? documents = null)
    {
        var payload = new
        {
            sourceRevision,
            nodes = nodes
                .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal)
                .Select(node => new
                {
                    id = node.Id,
                    kind = node.Kind.ToString(),
                    title = node.Title,
                    processes = node.Processes,
                    revision = node.Revision
                }),
            relations = relations
                .OrderBy(relation => TraceIdentity.CreateKey(relation.From), StringComparer.Ordinal)
                .ThenBy(relation => TraceIdentity.CreateKey(relation.To), StringComparer.Ordinal)
                .ThenBy(relation => relation.Kind)
                .Select(relation => new
                {
                    from = relation.From,
                    to = relation.To,
                    kind = relation.Kind.ToString(),
                    status = relation.Status.ToString(),
                    provenance = relation.Provenance,
                    observed = relation.ObservedSourceRevision
                }),
            processes = processes
                .OrderBy(process => process.Process, StringComparer.Ordinal)
                .Select(process => new
                {
                    process = process.Process,
                    status = process.Status.ToString(),
                    nodes = process.NodeCount,
                    gaps = process.GapCount,
                    errors = process.ErrorCount
                }),
            documents = (documents ?? [])
                .OrderBy(document => TraceIdentity.CreateKey(document.Id), StringComparer.Ordinal)
                .Select(document => new
                {
                    id = document.Id,
                    version = document.Version,
                    status = document.Status.ToString(),
                    revision = document.Revision
                })
        };

        return ComputeSha256(JsonSerializer.SerializeToUtf8Bytes(payload, Options));
    }

    /// <summary>
    /// Source-only digest used to rebuild a baseline from Git. Process assessments are
    /// excluded on purpose: rule changes must not look like source tampering.
    /// </summary>
    public static string ComputeSourceDigest(
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyList<TraceRelation> relations,
        IReadOnlyList<SupDocument>? documents,
        string sourceRevision)
    {
        var payload = new
        {
            sourceRevision = (sourceRevision ?? string.Empty).ToLowerInvariant(),
            nodes = nodes
                .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal)
                .Select(node => new
                {
                    id = node.Id,
                    kind = node.Kind.ToString(),
                    title = node.Title,
                    processes = node.Processes,
                    revision = node.Revision
                }),
            relations = relations
                .OrderBy(relation => TraceIdentity.CreateKey(relation.From), StringComparer.Ordinal)
                .ThenBy(relation => TraceIdentity.CreateKey(relation.To), StringComparer.Ordinal)
                .ThenBy(relation => relation.Kind)
                .Select(relation => new
                {
                    from = relation.From,
                    to = relation.To,
                    kind = relation.Kind.ToString(),
                    status = relation.Status.ToString()
                }),
            documents = (documents ?? [])
                .OrderBy(document => TraceIdentity.CreateKey(document.Id), StringComparer.Ordinal)
                .Select(document => new
                {
                    id = document.Id,
                    version = document.Version,
                    status = document.Status.ToString(),
                    revision = document.Revision
                })
        };

        return ComputeSha256(JsonSerializer.SerializeToUtf8Bytes(payload, Options));
    }

    public static string ComputeContentHash(TraceBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var payload = new
        {
            baselineId = baseline.BaselineId,
            frozenAt = baseline.FrozenAt.ToUniversalTime().ToString("O"),
            sourceRevision = baseline.SourceRevision,
            previousBaselineId = baseline.PreviousBaselineId,
            previousHash = baseline.PreviousHash,
            graphDigest = baseline.GraphDigest
        };

        return ComputeSha256(JsonSerializer.SerializeToUtf8Bytes(payload, Options));
    }

    public static bool Verify(TraceBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var digest = ComputeGraphDigest(
            baseline.Nodes,
            baseline.Relations,
            baseline.Processes,
            baseline.SourceRevision,
            baseline.Documents);
        return string.Equals(digest, baseline.GraphDigest, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(ComputeContentHash(baseline), baseline.ContentHash, StringComparison.OrdinalIgnoreCase);
    }

    public static string ComputeSha256(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));
}

public static class TraceBaselineFactory
{
    /// <summary>
    /// Data integrity errors block freezing; a baseline must be trustworthy evidence.
    /// Unapproved documents (SUP.7) are configuration blockers too.
    /// </summary>
    public static IReadOnlyList<TraceDiagnostic> GetBlockers(TraceGraph graph) =>
        GetBlockers(graph, null);

    public static IReadOnlyList<TraceDiagnostic> GetBlockers(
        TraceGraph graph,
        IEnumerable<SupDocument>? documents)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var blockers = graph.Diagnostics
            .Where(diagnostic => diagnostic.Severity == TraceDiagnosticSeverity.Error)
            .ToList();
        foreach (var document in documents ?? [])
        {
            if (document.IsApproved)
            {
                continue;
            }

            blockers.Add(new TraceDiagnostic
            {
                Code = TraceDiagnosticCode.UnapprovedDocument,
                Severity = TraceDiagnosticSeverity.Error,
                NodeId = document.Id,
                Source = document.Source,
                Message = $"Document '{document.Id}' is {document.Status} and must be Approved or Released before freezing."
            });
        }

        return blockers;
    }

    public static TraceBaseline Create(
        TraceGraph graph,
        string sourceRevision,
        TraceBaseline? previous,
        DateTimeOffset frozenAt) =>
        Create(graph, sourceRevision, previous, frozenAt, null);

    public static TraceBaseline Create(
        TraceGraph graph,
        string sourceRevision,
        TraceBaseline? previous,
        DateTimeOffset frozenAt,
        IEnumerable<SupDocument>? documents)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var documentList = documents?.ToList() ?? [];
        var blockers = GetBlockers(graph, documentList);
        if (blockers.Count > 0)
        {
            throw new InvalidOperationException(
                $"The configuration has {blockers.Count} blocking error(s) and cannot be frozen.");
        }

        var report = TraceAssurance.Assess(graph);
        var digest = TraceBaselineHasher.ComputeGraphDigest(
            graph.Nodes,
            graph.Relations,
            report.Processes,
            sourceRevision,
            documentList);
        var timestamp = frozenAt.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssfff'Z'");
        var baseline = new TraceBaseline
        {
            BaselineId = $"BL-{timestamp}-{digest[..8]}",
            FrozenAt = frozenAt,
            SourceRevision = sourceRevision,
            PreviousBaselineId = previous?.BaselineId ?? string.Empty,
            PreviousHash = previous?.ContentHash ?? string.Empty,
            GraphDigest = digest,
            ContentHash = string.Empty,
            Nodes = [.. graph.Nodes],
            Relations = [.. graph.Relations],
            Processes = report.Processes,
            Documents = documentList
        };

        return baseline with { ContentHash = TraceBaselineHasher.ComputeContentHash(baseline) };
    }
}

/// <summary>
/// Stores baselines under <c>.polypane/trace/baselines/</c>. Files are written to a
/// temporary file and moved atomically; existing baselines are never overwritten.
/// </summary>
public sealed class TraceBaselineStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public TraceBaselineStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        DirectoryPath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "baselines");
    }

    public string DirectoryPath { get; }

    public static string Serialize(TraceBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        return JsonSerializer.Serialize(baseline, SerializerOptions);
    }

    public static TraceBaseline Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<TraceBaseline>(json, SerializerOptions)
               ?? throw new JsonException("The baseline contains null instead of a baseline object.");
    }

    public Task<TraceFreezeResult> FreezeAsync(
        TraceGraph graph,
        string sourceRevision,
        DateTimeOffset frozenAt,
        CancellationToken cancellationToken = default) =>
        FreezeAsync(graph, sourceRevision, frozenAt, [], cancellationToken);

    public async Task<TraceFreezeResult> FreezeAsync(
        TraceGraph graph,
        string sourceRevision,
        DateTimeOffset frozenAt,
        IReadOnlyList<SupDocument> documents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var blockers = TraceBaselineFactory.GetBlockers(graph, documents);
        if (blockers.Count > 0)
        {
            return new TraceFreezeResult(null, blockers, null);
        }

        var previous = await LoadLatestAsync(cancellationToken).ConfigureAwait(false);
        var baseline = TraceBaselineFactory.Create(graph, sourceRevision, previous, frozenAt, documents);
        var path = await SaveAsync(baseline, cancellationToken).ConfigureAwait(false);
        return new TraceFreezeResult(baseline, [], path);
    }

    public async Task<string> SaveAsync(TraceBaseline baseline, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (!TraceBaselineHasher.Verify(baseline))
        {
            throw new InvalidDataException(
                $"Baseline '{baseline.BaselineId}' does not match its own digest and content hash.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporaryPath = Path.Combine(DirectoryPath, $"{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var path = Path.Combine(DirectoryPath, $"baseline-{baseline.BaselineId}.json");
            if (File.Exists(path))
            {
                var existing = Deserialize(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
                if (string.Equals(existing.ContentHash, baseline.ContentHash, StringComparison.Ordinal))
                {
                    return path;
                }

                throw new IOException($"Baseline '{baseline.BaselineId}' already exists with different content.");
            }

            var json = Serialize(baseline);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path);
            return path;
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

            _gate.Release();
        }
    }

    public Task<TraceBaseline?> LoadLatestAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(descending: true, cancellationToken);

    public Task<TraceBaseline?> LoadOldestAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(descending: false, cancellationToken);

    public async Task<IReadOnlyList<TraceBaseline>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var results = new List<TraceBaseline>();
            if (!Directory.Exists(DirectoryPath))
            {
                return results;
            }

            foreach (var path in Directory.GetFiles(DirectoryPath, "baseline-*.json")
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                var baseline = await TryReadAsync(path, cancellationToken).ConfigureAwait(false);
                if (baseline is not null)
                {
                    results.Add(baseline);
                }
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TraceBaselineChainResult> VerifyChainAsync(CancellationToken cancellationToken = default)
    {
        var baselines = await LoadAllAsync(cancellationToken).ConfigureAwait(false);
        var problems = new List<string>();
        string? previousHash = null;
        foreach (var baseline in baselines)
        {
            if (!TraceBaselineHasher.Verify(baseline))
            {
                problems.Add($"Baseline '{baseline.BaselineId}' failed its digest or content hash check.");
            }

            if (string.IsNullOrEmpty(baseline.PreviousHash))
            {
                if (previousHash is not null)
                {
                    problems.Add($"Baseline '{baseline.BaselineId}' does not reference its predecessor.");
                }
            }
            else
            {
                if (previousHash is null)
                {
                    problems.Add($"Baseline '{baseline.BaselineId}' references a predecessor that is not present.");
                }
                else if (!string.Equals(baseline.PreviousHash, previousHash, StringComparison.Ordinal))
                {
                    problems.Add($"Baseline '{baseline.BaselineId}' does not chain to the previous content hash.");
                }
            }

            previousHash = baseline.ContentHash;
        }

        return new TraceBaselineChainResult(problems.Count == 0, problems);
    }

    private async Task<TraceBaseline?> LoadAsync(bool descending, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return null;
            }

            IEnumerable<string> files = Directory.GetFiles(DirectoryPath, "baseline-*.json")
                .OrderBy(value => value, StringComparer.Ordinal);
            if (descending)
            {
                files = files.Reverse();
            }

            foreach (var path in files)
            {
                var baseline = await TryReadAsync(path, cancellationToken).ConfigureAwait(false);
                if (baseline is not null)
                {
                    return baseline;
                }
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<TraceBaseline?> TryReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return Deserialize(json);
        }
        catch (Exception exception) when (exception is JsonException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
