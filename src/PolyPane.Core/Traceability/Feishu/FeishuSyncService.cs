using System.Diagnostics;
using System.Globalization;

namespace PolyPane.Core.Traceability;

public enum FeishuSyncOutcome
{
    Succeeded,
    Partial,
    Failed
}

public sealed record FeishuSyncStats(
    int Tables,
    int Records,
    int Unchanged,
    int Added,
    int Updated,
    int FailedTables,
    TimeSpan Elapsed);

public sealed record FeishuSyncResult
{
    public required FeishuSyncOutcome Outcome { get; init; }
    public required FeishuImportResult Import { get; init; }
    public required FeishuSyncStats Stats { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Set when the caller supplied a local graph to reconcile against.</summary>
    public FeishuReconciliationReport? Reconciliation { get; init; }

    /// <summary>Set when the config binds cloud documents; their references join the scan.</summary>
    public FeishuDocumentResult? Documents { get; init; }
}

/// <summary>
/// Repeatable read-only sync: fetch every bound table, reuse the declarations of records
/// whose mapped content did not change, and keep the snapshot under
/// <c>.polypane/trace/feishu-state.json</c>. A table that fails keeps its cached items so
/// a transient error never removes previously imported nodes.
/// </summary>
public sealed class FeishuSyncService
{
    private readonly FeishuApiClient _client;
    private readonly IFeishuSecretStore _secrets;
    private readonly TraceAuditLog _audit;

    public FeishuSyncService(
        FeishuApiClient client,
        IFeishuSecretStore secrets,
        string projectRoot,
        TraceAuditLog? audit = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        StatePath = FeishuSyncState.GetPath(ProjectRoot);
        ReconciliationPath = FeishuReconciliationStore.GetPath(ProjectRoot);
        _audit = audit ?? new TraceAuditLog(ProjectRoot);
    }

    public string ProjectRoot { get; }

    public string StatePath { get; }

    public string ReconciliationPath { get; }

    /// <summary>The snapshot used by the last completed sync.</summary>
    public FeishuSyncState? State { get; private set; }

    /// <summary>
    /// Runs one sync. When <paramref name="local"/> is supplied, the pre-sync snapshot is
    /// reconciled against the fetched records first, so drift stays visible after the
    /// snapshot is refreshed.
    /// </summary>
    public async Task<FeishuSyncResult> SyncAsync(
        FeishuProjectConfig config,
        TraceGraph? local = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var stopwatch = Stopwatch.StartNew();

        var state = await FeishuSyncState.LoadAsync(StatePath, cancellationToken).ConfigureAwait(false);
        State = state;

        var importer = new FeishuTraceImporter(_client, _secrets);
        var fetch = await importer.FetchAsync(config, cancellationToken).ConfigureAwait(false);

        FeishuDocumentResult? documents = null;
        if (config.Documents.Count > 0)
        {
            var documentService = new FeishuDocumentService(_client, _secrets, ProjectRoot, _audit);
            documents = await documentService.ReadAsync(config, cancellationToken).ConfigureAwait(false);
        }

        var now = DateTimeOffset.UtcNow;
        FeishuReconciliationReport? report = null;
        if (local is not null)
        {
            var reconciliation = FeishuReconciler.Reconcile(local, state, fetch);
            report = new FeishuReconciliationReport(now, reconciliation);
            await FeishuReconciliationStore.SaveAsync(ReconciliationPath, report, cancellationToken)
                .ConfigureAwait(false);
            await _audit.AppendAsync(
                TraceAuditActions.FeishuReconcile,
                ProjectRoot,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"missingLocally={reconciliation.MissingLocally.Count} missingRemotely={reconciliation.MissingRemotely.Count} drifted={reconciliation.Drifted.Count}"),
                now,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var readTables = fetch.Tables.Where(table => table.Failure is null).ToList();
        var records = 0;
        var added = 0;
        var updated = 0;
        var unchanged = 0;
        foreach (var table in readTables)
        {
            foreach (var record in table.Records)
            {
                records++;
                state.MarkSeen(table.Binding.AppToken, table.Binding.TableId, record.RecordId, now);
                if (string.IsNullOrWhiteSpace(FeishuRecordMapper.ReadText(record.Fields, table.Binding.BusinessIdField)))
                {
                    continue;
                }

                var existing = state.Find(table.Binding.AppToken, table.Binding.TableId, record.RecordId);
                if (existing?.Declaration is null)
                {
                    added++;
                }
                else if (!string.Equals(
                             existing.FieldsSha256,
                             FeishuSyncState.ComputeFingerprint(table.Binding, record.Fields),
                             StringComparison.Ordinal))
                {
                    updated++;
                }
                else
                {
                    unchanged++;
                }
            }
        }

        var import = importer.Build(config, fetch, state);
        if (documents is { Documents.Count: > 0 })
        {
            var references = documents.Documents
                .SelectMany(FeishuDocumentReferences.Extract)
                .ToList();
            if (references.Count > 0)
            {
                import = import with
                {
                    Scan = import.Scan with
                    {
                        References = [.. import.Scan.References, .. references]
                    }
                };
            }
        }

        foreach (var table in readTables)
        {
            var seen = new HashSet<string>(
                table.Records.Select(record => record.RecordId),
                StringComparer.Ordinal);
            foreach (var entry in state.Records.Where(entry =>
                         string.Equals(entry.AppToken, table.Binding.AppToken, StringComparison.Ordinal) &&
                         string.Equals(entry.TableId, table.Binding.TableId, StringComparison.Ordinal) &&
                         !seen.Contains(entry.RecordId)))
            {
                state.MarkMissing(entry.AppToken, entry.TableId, entry.RecordId, now);
            }
        }

        await state.SaveAsync(StatePath, cancellationToken).ConfigureAwait(false);

        var problems = new List<string>();
        if (state.LoadProblem is { Length: > 0 } loadProblem)
        {
            problems.Add(loadProblem);
        }

        var failedTables = 0;
        foreach (var table in fetch.Tables.Where(table => table.Failure is not null))
        {
            failedTables++;
            problems.Add($"Feishu table '{table.Binding.TableId}' could not be read: {table.Failure}");
        }

        foreach (var diagnostic in import.Scan.Diagnostics.Where(
                     diagnostic => diagnostic.Severity == TraceDiagnosticSeverity.Error))
        {
            problems.Add(diagnostic.Message);
        }

        if (documents is not null)
        {
            problems.AddRange(documents.Problems);
        }

        stopwatch.Stop();
        var outcome = fetch.Tables.Count > 0 && failedTables == fetch.Tables.Count
            ? FeishuSyncOutcome.Failed
            : problems.Count > 0
                ? FeishuSyncOutcome.Partial
                : FeishuSyncOutcome.Succeeded;

        var stats = new FeishuSyncStats(
            fetch.Tables.Count,
            records,
            unchanged,
            added,
            updated,
            failedTables,
            stopwatch.Elapsed);

        await _audit.AppendAsync(
            TraceAuditActions.FeishuSync,
            ProjectRoot,
            string.Create(
                CultureInfo.InvariantCulture,
                $"outcome={outcome} tables={stats.Tables} records={stats.Records} unchanged={stats.Unchanged} added={stats.Added} updated={stats.Updated} failed={stats.FailedTables} elapsed={stats.Elapsed.TotalSeconds:F1}s"),
            now,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new FeishuSyncResult
        {
            Outcome = outcome,
            Import = import,
            Stats = stats,
            Problems = problems,
            Reconciliation = report,
            Documents = documents
        };
    }
}
