using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public enum GitLabSyncOutcome
{
    Succeeded,
    Partial,
    Failed
}

public sealed record GitLabSyncStats(
    int Issues,
    int MergeRequests,
    int Added,
    int Updated,
    int Unchanged,
    int FailedRequests,
    TimeSpan Elapsed);

public sealed record GitLabSyncResult
{
    public required GitLabSyncOutcome Outcome { get; init; }
    public required GitLabImportResult Import { get; init; }
    public required GitLabSyncStats Stats { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Set when the caller supplied a local graph to reconcile against.</summary>
    public GitLabReconciliationReport? Reconciliation { get; init; }
}

/// <summary>
/// Repeatable read-only sync of a GitLab project: issues (incremental through
/// <c>updated_after</c>), their links and merged merge requests. The snapshot keeps the
/// whole issue set so a delta run still rebuilds the complete graph.
/// </summary>
public sealed class GitLabSyncService
{
    private const int MaxPages = 50;

    private readonly GitLabApiClient _client;
    private readonly IGitLabTokenStore _tokens;
    private readonly TraceAuditLog _audit;

    public GitLabSyncService(
        GitLabApiClient client,
        IGitLabTokenStore tokens,
        string projectRoot,
        TraceAuditLog? audit = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        StatePath = GitLabSyncState.GetPath(ProjectRoot);
        ReconciliationPath = GitLabReconciliationStore.GetPath(ProjectRoot);
        _audit = audit ?? new TraceAuditLog(ProjectRoot);
    }

    public string ProjectRoot { get; }

    public string StatePath { get; }

    public string ReconciliationPath { get; }

    /// <summary>The snapshot used by the last completed sync.</summary>
    public GitLabSyncState? State { get; private set; }

    public async Task<GitLabSyncResult> SyncAsync(
        GitLabProjectConfig config,
        TraceGraph? local = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var validation = config.Validate();
        if (validation.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", validation));
        }

        var token = await _tokens.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(
                "No GitLab token is stored. " +
                $"Set {EnvironmentGitLabTokenStore.VariableName} or write {FileGitLabTokenStore.GetPath(ProjectRoot)} with mode 0600.");
        }

        var stopwatch = Stopwatch.StartNew();
        var state = await GitLabSyncState.LoadAsync(StatePath, cancellationToken).ConfigureAwait(false);
        State = state;
        state.Rebind(config.Project);
        var before = state.Issues.ToList();

        var problems = new List<string>();
        if (state.LoadProblem is { Length: > 0 } loadProblem)
        {
            problems.Add(loadProblem);
        }

        var project = GitLabEndpoints.ProjectSegment(config.Project);
        var incrementalAfter = state.LastSyncAt is { } last && before.Count > 0
            ? last.AddMinutes(-5)
            : (DateTimeOffset?)null;

        var fetched = new List<GitLabIssueInput>();
        fetched.AddRange(
            await FetchIssuesAsync(token, config, project, incrementalAfter, problems, cancellationToken)
                .ConfigureAwait(false));

        var previousByIid = before.ToDictionary(record => record.Iid);
        var issues = new Dictionary<long, GitLabIssueInput>();
        var linkRequests = 0;
        foreach (var input in fetched.OrderBy(item => GitLabJson.ReadLong(item.Issue, "iid")))
        {
            var iid = GitLabJson.ReadLong(input.Issue, "iid");
            if (iid <= 0)
            {
                continue;
            }

            var previous = previousByIid.GetValueOrDefault(iid);
            var fingerprint = GitLabSyncState.ComputeFingerprint(config, input.Issue);
            var unchanged = previous is not null &&
                            previous.Links.Count > 0 &&
                            string.Equals(previous.Fingerprint, fingerprint, StringComparison.Ordinal);
            if (unchanged)
            {
                issues[iid] = new GitLabIssueInput(input.Issue, previous!.Links);
                continue;
            }

            if (linkRequests >= config.MaxLinkRequests)
            {
                if (linkRequests == config.MaxLinkRequests)
                {
                    problems.Add(
                        $"Issue links were not read beyond {config.MaxLinkRequests} request(s); the next sync continues from the snapshot.");
                }

                linkRequests++;
                issues[iid] = new GitLabIssueInput(input.Issue, previous?.Links ?? []);
                continue;
            }

            linkRequests++;
            try
            {
                var links = await _client
                    .ListIssueLinksAsync(token, project, iid, cancellationToken)
                    .ConfigureAwait(false);
                issues[iid] = new GitLabIssueInput(input.Issue, links);
            }
            catch (GitLabApiException exception)
            {
                problems.Add($"Issue #{iid} links could not be read: {exception.Message}");
                issues[iid] = new GitLabIssueInput(input.Issue, previous?.Links ?? []);
            }
        }

        if (incrementalAfter is not null)
        {
            foreach (var record in before)
            {
                if (!issues.ContainsKey(record.Iid))
                {
                    issues[record.Iid] = new GitLabIssueInput(record.Issue, record.Links);
                }
            }
        }

        var mergeRequests = config.IncludeMergeRequests
            ? await FetchMergeRequestsAsync(token, config, project, problems, cancellationToken).ConfigureAwait(false)
            : [];

        var failedRequests = problems.Count(problem =>
            problem.Contains("could not be read", StringComparison.OrdinalIgnoreCase));

        var importer = new GitLabTraceImporter();
        var import = importer.Build(config, [.. issues.Values], mergeRequests, state);

        var now = DateTimeOffset.UtcNow;

        var added = 0;
        var updated = 0;
        var unchangedCount = 0;
        foreach (var pair in issues.OrderBy(item => item.Key))
        {
            var previous = state.Find(pair.Key);
            var fingerprint = GitLabSyncState.ComputeFingerprint(config, pair.Value.Issue);
            if (previous is null)
            {
                added++;
            }
            else if (!string.Equals(previous.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                updated++;
            }
            else
            {
                unchangedCount++;
            }

            var declaration = import.IssueDeclarations.GetValueOrDefault(pair.Key);
            state.Upsert(new GitLabIssueRecord
            {
                Iid = pair.Key,
                ItemId = declaration?.Id ?? previous?.ItemId ?? string.Empty,
                Fingerprint = fingerprint,
                Issue = pair.Value.Issue,
                Links = pair.Value.Links,
                Declaration = declaration,
                LastSeenAt = now
            });
        }

        state.ReplaceMergeRequests(mergeRequests);
        state.Touch(now);

        GitLabReconciliationReport? report = null;
        if (local is not null)
        {
            var reconciliation = GitLabReconciler.Reconcile(local, before, state.Issues, config.BoundKinds);
            report = new GitLabReconciliationReport(now, reconciliation);
            await GitLabReconciliationStore.SaveAsync(ReconciliationPath, report, cancellationToken)
                .ConfigureAwait(false);
            await _audit.AppendAsync(
                TraceAuditActions.GitLabReconcile,
                ProjectRoot,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"missingLocally={reconciliation.MissingLocally.Count} missingRemotely={reconciliation.MissingRemotely.Count} drifted={reconciliation.Drifted.Count}"),
                now,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await state.SaveAsync(StatePath, cancellationToken).ConfigureAwait(false);

        stopwatch.Stop();
        var stats = new GitLabSyncStats(
            fetched.Count,
            mergeRequests.Count(request => request.IsMerged),
            added,
            updated,
            unchangedCount,
            failedRequests,
            stopwatch.Elapsed);
        await _audit.AppendAsync(
            TraceAuditActions.GitLabSync,
            ProjectRoot,
            string.Create(
                CultureInfo.InvariantCulture,
                $"project={config.Project} issues={stats.Issues} added={stats.Added} updated={stats.Updated} " +
                $"unchanged={stats.Unchanged} mergeRequests={stats.MergeRequests} failed={stats.FailedRequests} " +
                $"elapsed={stats.Elapsed.TotalSeconds:F1}s"),
            now,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new GitLabSyncResult
        {
            Outcome = problems.Count == 0 && failedRequests == 0
                ? GitLabSyncOutcome.Succeeded
                : GitLabSyncOutcome.Partial,
            Import = import,
            Stats = stats,
            Problems = problems,
            Reconciliation = report
        };
    }

    private async Task<List<GitLabIssueInput>> FetchIssuesAsync(
        string token,
        GitLabProjectConfig config,
        string project,
        DateTimeOffset? updatedAfter,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        var issues = new List<GitLabIssueInput>();
        var page = 1;
        while (true)
        {
            var result = await _client
                .ListIssuesAsync(token, project, page, updatedAfter: updatedAfter, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            issues.AddRange(result.Items.Select(item => new GitLabIssueInput(item, [])));
            if (result.NextPage is not { } next)
            {
                return issues;
            }

            if (next > MaxPages)
            {
                problems.Add($"The issue listing stopped after {MaxPages} page(s); narrow the project scope or sync more often.");
                return issues;
            }

            page = next;
        }
    }

    private async Task<List<GitLabMergeRequestRecord>> FetchMergeRequestsAsync(
        string token,
        GitLabProjectConfig config,
        string project,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        var mergeRequests = new List<GitLabMergeRequestRecord>();
        var page = 1;
        while (true)
        {
            var result = await _client
                .ListMergeRequestsAsync(
                    token,
                    project,
                    config.OnlyMergedMergeRequests,
                    page,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            foreach (var item in result.Items)
            {
                var mergeRequest = GitLabMergeRequestRecord.From(item);
                if (mergeRequest.Iid <= 0)
                {
                    continue;
                }

                if (config.IncludeCommits)
                {
                    try
                    {
                        var commits = await _client
                            .ListMergeRequestCommitsAsync(token, project, mergeRequest.Iid, cancellationToken)
                            .ConfigureAwait(false);
                        mergeRequest = mergeRequest with
                        {
                            Commits = [.. commits.Select(GitLabCommitRecord.From)]
                        };
                    }
                    catch (GitLabApiException exception)
                    {
                        problems.Add(
                            $"Merge request !{mergeRequest.Iid} commits could not be read: {exception.Message}");
                    }
                }

                if (mergeRequests.All(existing => existing.Iid != mergeRequest.Iid))
                {
                    mergeRequests.Add(mergeRequest);
                }
            }

            if (result.NextPage is not { } next)
            {
                return mergeRequests;
            }

            if (next > MaxPages)
            {
                problems.Add(
                    $"The merge request listing stopped after {MaxPages} page(s); older merged requests are not in this sync.");
                return mergeRequests;
            }

            page = next;
        }
    }
}
