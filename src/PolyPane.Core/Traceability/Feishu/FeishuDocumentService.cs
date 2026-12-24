using System.Diagnostics;
using System.Globalization;

namespace PolyPane.Core.Traceability;

public sealed record FeishuDocumentStats(
    int Documents,
    int Blocks,
    int Changed,
    int Failed,
    TimeSpan Elapsed);

public sealed record FeishuDocumentResult
{
    public required IReadOnlyList<FeishuDocumentSnapshot> Documents { get; init; }
    public required FeishuDocumentStats Stats { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>
/// Read-only load of the bound cloud documents: title, block tree and flattened body.
/// A document that fails keeps its previous snapshot, so a transient error never makes a
/// previously read body disappear.
/// </summary>
public sealed class FeishuDocumentService
{
    private readonly FeishuApiClient _client;
    private readonly IFeishuSecretStore _secrets;
    private readonly TraceAuditLog _audit;

    public FeishuDocumentService(
        FeishuApiClient client,
        IFeishuSecretStore secrets,
        string projectRoot,
        TraceAuditLog? audit = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        CachePath = FeishuDocumentCache.GetPath(ProjectRoot);
        _audit = audit ?? new TraceAuditLog(ProjectRoot);
    }

    public string ProjectRoot { get; }

    public string CachePath { get; }

    /// <summary>The cache used by the last completed read.</summary>
    public FeishuDocumentCache? Cache { get; private set; }

    public async Task<FeishuDocumentResult> ReadAsync(
        FeishuProjectConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var stopwatch = Stopwatch.StartNew();
        var cache = await FeishuDocumentCache.LoadAsync(CachePath, cancellationToken).ConfigureAwait(false);
        Cache = cache;

        if (config.Documents.Count == 0)
        {
            stopwatch.Stop();
            return new FeishuDocumentResult
            {
                Documents = [],
                Stats = new FeishuDocumentStats(0, 0, 0, 0, stopwatch.Elapsed)
            };
        }

        if (string.IsNullOrWhiteSpace(config.AppId))
        {
            throw new InvalidOperationException("The Feishu config has no app id.");
        }

        var secret = await _secrets.GetSecretAsync(config.AppId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException(
                $"No Feishu app secret is stored for '{config.AppId}'. " +
                $"Set {EnvironmentFeishuSecretStore.VariableName} or write the secret to the Feishu secret file.");
        }

        var accessToken = await _client
            .GetTenantAccessTokenAsync(config.AppId, secret, cancellationToken)
            .ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var problems = new List<string>();
        if (cache.LoadProblem is { Length: > 0 } loadProblem)
        {
            problems.Add(loadProblem);
        }

        var documents = new List<FeishuDocumentSnapshot>();
        var blocks = 0;
        var changed = 0;

        foreach (var binding in config.Documents)
        {
            if (string.IsNullOrWhiteSpace(binding.Token))
            {
                problems.Add("The Feishu config binds a document without a token.");
                continue;
            }

            try
            {
                var meta = await _client
                    .GetDocumentAsync(accessToken, binding.Token, cancellationToken)
                    .ConfigureAwait(false);
                var rawBlocks = await ListAllBlocksAsync(accessToken, binding.Token, cancellationToken)
                    .ConfigureAwait(false);
                var documentProblems = new List<string>();
                var document = FeishuDocumentMapper.Create(meta, rawBlocks, documentProblems);
                foreach (var problem in documentProblems)
                {
                    problems.Add($"Feishu document '{binding.Token}': {problem}");
                }

                if (!string.IsNullOrWhiteSpace(binding.Title) &&
                    !string.Equals(binding.Title, meta.Title, StringComparison.Ordinal))
                {
                    problems.Add(
                        $"Feishu document '{binding.Token}' was renamed: expected '{binding.Title}', remote title is '{meta.Title}'.");
                }

                var snapshot = FeishuDocumentSnapshot.From(document, now);
                if (!string.Equals(cache.Find(binding.Token)?.BodySha256, snapshot.BodySha256, StringComparison.Ordinal))
                {
                    changed++;
                }

                cache.Store(snapshot);
                documents.Add(snapshot);
                blocks += snapshot.BlockCount;
            }
            catch (FeishuApiException exception)
            {
                problems.Add($"Feishu document '{binding.Token}' could not be read: {exception.Message}");
            }
        }

        await cache.SaveAsync(CachePath, cancellationToken).ConfigureAwait(false);

        stopwatch.Stop();
        var failed = config.Documents.Count - documents.Count;
        var stats = new FeishuDocumentStats(documents.Count, blocks, changed, failed, stopwatch.Elapsed);
        await _audit.AppendAsync(
            TraceAuditActions.FeishuDocs,
            ProjectRoot,
            string.Create(
                CultureInfo.InvariantCulture,
                $"documents={stats.Documents} blocks={stats.Blocks} changed={stats.Changed} failed={stats.Failed} elapsed={stats.Elapsed.TotalSeconds:F1}s"),
            now,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new FeishuDocumentResult
        {
            Documents = documents,
            Stats = stats,
            Problems = problems
        };
    }

    private async Task<IReadOnlyList<FeishuRawBlock>> ListAllBlocksAsync(
        string accessToken,
        string documentId,
        CancellationToken cancellationToken)
    {
        var blocks = new List<FeishuRawBlock>();
        string? pageToken = null;
        while (true)
        {
            var page = await _client
                .ListDocumentBlocksAsync(accessToken, documentId, pageToken, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            blocks.AddRange(page.Blocks);
            if (!page.HasMore || string.IsNullOrWhiteSpace(page.PageToken))
            {
                return blocks;
            }

            pageToken = page.PageToken;
        }
    }
}
