using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>Result reported by one observed verification execution.</summary>
public enum TraceVerificationResult
{
    Pass,
    Fail,
    Blocked,
    NotRun
}

/// <summary>
/// An observed test execution imported from CI or a local JSON file. It never changes the
/// declared <c>result</c> attribute on a trace item; coverage shows both side by side.
/// </summary>
public sealed record TraceVerificationRun
{
    public required string RunId { get; init; }

    public required string TestId { get; init; }

    public string Build { get; init; } = string.Empty;

    public string Commit { get; init; } = string.Empty;

    public string Environment { get; init; } = string.Empty;

    public required DateTimeOffset ExecutedAt { get; init; }

    public required string ExecutedBy { get; init; }

    public required TraceVerificationResult Result { get; init; }

    public string Source { get; init; } = string.Empty;

    /// <summary>Project-relative path to the log or report; empty when no attachment exists.</summary>
    public string AttachmentPath { get; init; } = string.Empty;

    public string AttachmentMediaType { get; init; } = string.Empty;

    public long AttachmentSize { get; init; }

    public string AttachmentSha256 { get; init; } = string.Empty;
}

public sealed record TraceVerificationIssue(string Code, string Message);

/// <summary>Checks a run and its attachment without trusting the imported values.</summary>
public static class TraceVerificationRunValidator
{
    public const string AttachmentMissing = "attachment-missing";
    public const string AttachmentSizeMismatch = "attachment-size-mismatch";
    public const string AttachmentHashMismatch = "attachment-hash-mismatch";
    public const string AttachmentPathInvalid = "attachment-path-invalid";
    public const string AttachmentIncomplete = "attachment-incomplete";

    public static IReadOnlyList<TraceVerificationIssue> Validate(
        TraceVerificationRun run,
        string projectRoot)
    {
        ArgumentNullException.ThrowIfNull(run);
        var issues = new List<TraceVerificationIssue>();
        if (string.IsNullOrWhiteSpace(run.RunId))
        {
            issues.Add(new TraceVerificationIssue("run-id", "A run id is required."));
        }

        if (string.IsNullOrWhiteSpace(run.TestId))
        {
            issues.Add(new TraceVerificationIssue("test-id", "A test id is required."));
        }

        if (string.IsNullOrWhiteSpace(run.ExecutedBy))
        {
            issues.Add(new TraceVerificationIssue("executed-by", "An executor is required."));
        }

        if (run.ExecutedAt == default)
        {
            issues.Add(new TraceVerificationIssue("executed-at", "An execution time is required."));
        }

        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            if (run.AttachmentPath.Length > 0)
            {
                issues.Add(new TraceVerificationIssue(
                    AttachmentPathInvalid,
                    "An attachment cannot be validated without a project folder."));
            }

            return issues;
        }

        if (run.AttachmentPath.Length == 0)
        {
            if (run.AttachmentSize != 0 || run.AttachmentSha256.Length > 0)
            {
                issues.Add(new TraceVerificationIssue(
                    AttachmentIncomplete,
                    "Attachment size or hash was provided without a path."));
            }

            return issues;
        }

        var root = Path.GetFullPath(projectRoot);
        var full = Path.GetFullPath(Path.Combine(root, run.AttachmentPath));
        if (Path.IsPathRooted(run.AttachmentPath) ||
            !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            issues.Add(new TraceVerificationIssue(
                AttachmentPathInvalid,
                $"Attachment '{run.AttachmentPath}' must stay inside the project folder."));
            return issues;
        }

        if (!File.Exists(full))
        {
            issues.Add(new TraceVerificationIssue(
                AttachmentMissing,
                $"Attachment '{run.AttachmentPath}' does not exist."));
            return issues;
        }

        var size = new FileInfo(full).Length;
        if (run.AttachmentSize > 0 && size != run.AttachmentSize)
        {
            issues.Add(new TraceVerificationIssue(
                AttachmentSizeMismatch,
                $"Attachment is {size} bytes, the run recorded {run.AttachmentSize}."));
        }

        if (run.AttachmentSha256.Length > 0)
        {
            var actual = ComputeSha256(full);
            if (!string.Equals(actual, run.AttachmentSha256, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new TraceVerificationIssue(
                    AttachmentHashMismatch,
                    $"Attachment SHA-256 is {actual}, the run recorded {run.AttachmentSha256}."));
            }
        }

        return issues;
    }

    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}

public sealed record TraceVerificationRunCatalog(
    IReadOnlyList<TraceVerificationRun> Runs,
    IReadOnlyList<string> Problems);

/// <summary>Reads and writes <c>.polypane/trace/verification-runs.json</c>.</summary>
public static class TraceVerificationRunStore
{
    public const string RelativePath = ".polypane/trace/verification-runs.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string PathFor(string projectRoot) =>
        Path.Combine(Path.GetFullPath(projectRoot), RelativePath.Replace('/', Path.DirectorySeparatorChar));

    public static TraceVerificationRunCatalog Load(string projectRoot)
    {
        var path = PathFor(projectRoot);
        if (!File.Exists(path))
        {
            return new TraceVerificationRunCatalog([], []);
        }

        try
        {
            var document = JsonSerializer.Deserialize<CatalogFile>(File.ReadAllText(path), Options);
            var runs = document?.Runs ?? [];
            var problems = runs
                .GroupBy(run => run.RunId, StringComparer.Ordinal)
                .Where(group => group.Key.Length > 0 && group.Count() > 1)
                .Select(group => $"Run id '{group.Key}' appears {group.Count()} times.")
                .ToList();
            return new TraceVerificationRunCatalog(
                [.. runs.OrderBy(run => run.ExecutedAt).ThenBy(run => run.RunId, StringComparer.Ordinal)],
                problems);
        }
        catch (JsonException exception)
        {
            return new TraceVerificationRunCatalog(
                [],
                [$"verification-runs.json is not valid JSON: {exception.Message}"]);
        }
    }

    public static async Task SaveAsync(
        string projectRoot,
        IEnumerable<TraceVerificationRun> runs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var path = PathFor(projectRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var payload = new CatalogFile
        {
            SchemaVersion = 1,
            Runs = [.. runs.OrderBy(run => run.ExecutedAt).ThenBy(run => run.RunId, StringComparer.Ordinal)]
        };
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(
            temporary,
            JsonSerializer.Serialize(payload, Options),
            new UTF8Encoding(false),
            cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    public sealed record CatalogFile
    {
        public int SchemaVersion { get; init; } = 1;
        public IReadOnlyList<TraceVerificationRun> Runs { get; init; } = [];
    }
}
public enum TraceVerificationChangeKind
{
    Added,
    Updated,
    Unchanged,
    Conflict
}

public sealed record TraceVerificationChange(
    string RunId,
    TraceVerificationChangeKind Kind,
    string Detail,
    TraceVerificationRun Candidate);

public sealed record TraceVerificationImportPreview(
    IReadOnlyList<TraceVerificationChange> Changes,
    IReadOnlyList<string> Problems)
{
    public int Added => Changes.Count(change => change.Kind == TraceVerificationChangeKind.Added);
    public int Updated => Changes.Count(change => change.Kind == TraceVerificationChangeKind.Updated);
    public int Unchanged => Changes.Count(change => change.Kind == TraceVerificationChangeKind.Unchanged);
    public int Conflicts => Changes.Count(change => change.Kind == TraceVerificationChangeKind.Conflict);
    public bool HasChanges => Added + Updated > 0;
}

/// <summary>
/// Parses an import without touching the store. The user confirms the preview before
/// <see cref="Apply"/> writes; a conflicting run id is never overwritten automatically.
/// </summary>
public static class TraceVerificationRunImport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static TraceVerificationImportPreview Preview(
        string json,
        IReadOnlyList<TraceVerificationRun> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var problems = new List<string>();
        var incoming = new List<TraceVerificationRun>();
        try
        {
            incoming.AddRange(Parse(json));
        }
        catch (JsonException exception)
        {
            return new TraceVerificationImportPreview([], [$"Import is not valid JSON: {exception.Message}"]);
        }

        var duplicateIds = incoming
            .GroupBy(run => run.RunId, StringComparer.Ordinal)
            .Where(group => group.Key.Length > 0 && group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var run in incoming.Where(run => duplicateIds.Contains(run.RunId)))
        {
            problems.Add($"Run id '{run.RunId}' appears more than once in the import.");
        }

        foreach (var run in incoming.Where(run => string.IsNullOrWhiteSpace(run.RunId) ||
                                                   string.IsNullOrWhiteSpace(run.TestId)))
        {
            problems.Add("A run without runId or testId was skipped.");
        }

        var byId = existing.ToDictionary(run => run.RunId, StringComparer.Ordinal);
        var changes = new List<TraceVerificationChange>();
        foreach (var run in incoming)
        {
            if (duplicateIds.Contains(run.RunId) ||
                string.IsNullOrWhiteSpace(run.RunId) ||
                string.IsNullOrWhiteSpace(run.TestId))
            {
                continue;
            }

            if (!byId.TryGetValue(run.RunId, out var current))
            {
                changes.Add(new TraceVerificationChange(
                    run.RunId,
                    TraceVerificationChangeKind.Added,
                    $"New observed run for {run.TestId}.",
                    run));
                continue;
            }

            var same = Canonical(current) == Canonical(run);
            changes.Add(new TraceVerificationChange(
                run.RunId,
                same ? TraceVerificationChangeKind.Unchanged : TraceVerificationChangeKind.Conflict,
                same
                    ? "Already stored with identical content."
                    : "The stored run has different content; it is not overwritten.",
                run));
        }

        return new TraceVerificationImportPreview(changes, problems);
    }

    /// <summary>Returns the runs to save after confirmation: stored values plus added/updated rows.</summary>
    public static IReadOnlyList<TraceVerificationRun> Apply(
        TraceVerificationImportPreview preview,
        IReadOnlyList<TraceVerificationRun> existing)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(existing);
        var result = existing.ToDictionary(run => run.RunId, StringComparer.Ordinal);
        foreach (var change in preview.Changes)
        {
            if (change.Kind is TraceVerificationChangeKind.Added or TraceVerificationChangeKind.Updated)
            {
                result[change.RunId] = change.Candidate;
            }
        }

        return [.. result.Values];
    }

    private static IEnumerable<TraceVerificationRun> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Array)
        {
            return document.RootElement.Deserialize<List<TraceVerificationRun>>(Options) ?? [];
        }

        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("runs", out var runs) &&
            runs.ValueKind == JsonValueKind.Array)
        {
            return runs.Deserialize<List<TraceVerificationRun>>(Options) ?? [];
        }

        throw new JsonException("Expected an array of runs or an object with a runs array.");
    }

    private static string Canonical(TraceVerificationRun run) =>
        JsonSerializer.Serialize(run, Options);
}

/// <summary>The newest observed run per test, with attachment validation.</summary>
public sealed class TraceVerificationLedger
{
    private TraceVerificationLedger(
        IReadOnlyList<TraceVerificationRun> runs,
        IReadOnlyDictionary<string, TraceVerificationRun> latest,
        IReadOnlyDictionary<string, IReadOnlyList<TraceVerificationIssue>> issues)
    {
        Runs = runs;
        LatestByTest = latest;
        IssuesByRun = issues;
    }

    public IReadOnlyList<TraceVerificationRun> Runs { get; }

    public IReadOnlyDictionary<string, TraceVerificationRun> LatestByTest { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<TraceVerificationIssue>> IssuesByRun { get; }

    public static TraceVerificationLedger Empty { get; } = new(
        [],
        new Dictionary<string, TraceVerificationRun>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, IReadOnlyList<TraceVerificationIssue>>(StringComparer.Ordinal));

    public static TraceVerificationLedger Build(
        IEnumerable<TraceVerificationRun> runs,
        string projectRoot)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var ordered = runs
            .OrderBy(run => run.ExecutedAt)
            .ThenBy(run => run.RunId, StringComparer.Ordinal)
            .ToList();
        var latest = new Dictionary<string, TraceVerificationRun>(StringComparer.OrdinalIgnoreCase);
        var issues = new Dictionary<string, IReadOnlyList<TraceVerificationIssue>>(StringComparer.Ordinal);
        foreach (var run in ordered)
        {
            if (run.TestId.Length > 0)
            {
                latest[run.TestId] = run;
            }

            issues[run.RunId] = TraceVerificationRunValidator.Validate(run, projectRoot);
        }

        return new TraceVerificationLedger(ordered, latest, issues);
    }

    public TraceVerificationRun? Latest(string testId) =>
        LatestByTest.GetValueOrDefault(testId);

    public bool HasAnomaly(string runId) =>
        IssuesByRun.TryGetValue(runId, out var issues) && issues.Count > 0;

    public int AnomalyCount => IssuesByRun.Count(pair => pair.Value.Count > 0);
}

public sealed record TraceObservedComparisonRow(
    string TestId,
    string Declared,
    string LatestObserved,
    string RunId,
    string ExecutedAt,
    string Anomaly,
    bool IsAnomaly,
    bool UnknownTest);

/// <summary>Compares declared item results with the newest observed run for each test.</summary>
public static class TraceVerificationComparison
{
    public static IReadOnlyList<TraceObservedComparisonRow> Rows(
        TraceReviewPackage package,
        TraceVerificationLedger? ledger = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ledger ??= TraceVerificationLedger.Build(package.VerificationRuns, package.ProjectRoot);
        return Rows(package.Baseline.Nodes, ledger);
    }

    public static IReadOnlyList<TraceObservedComparisonRow> Rows(
        TraceGraph graph,
        TraceVerificationLedger ledger) =>
        Rows(graph.Nodes, ledger);

    private static IReadOnlyList<TraceObservedComparisonRow> Rows(
        IReadOnlyList<TraceNode> allNodes,
        TraceVerificationLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var nodes = allNodes
            .Where(node => TraceTestCoverage.IsTestKind(node.Kind))
            .OrderBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rows = new List<TraceObservedComparisonRow>();
        foreach (var node in nodes)
        {
            var latest = ledger.Latest(node.Id);
            var issues = latest is null ? [] : ledger.IssuesByRun.GetValueOrDefault(latest.RunId) ?? [];
            rows.Add(new TraceObservedComparisonRow(
                node.Id,
                Declared(node),
                latest?.Result.ToString() ?? "not observed",
                latest?.RunId ?? "—",
                latest?.ExecutedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'") ?? "—",
                issues.Count == 0 ? "—" : string.Join("; ", issues.Select(issue => issue.Message)),
                issues.Count > 0,
                false));
        }

        foreach (var (testId, run) in ledger.LatestByTest.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (nodes.Any(node => string.Equals(node.Id, testId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var issues = ledger.IssuesByRun.GetValueOrDefault(run.RunId) ?? [];
            rows.Add(new TraceObservedComparisonRow(
                testId,
                "—",
                run.Result.ToString(),
                run.RunId,
                run.ExecutedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'"),
                issues.Count == 0 ? "—" : string.Join("; ", issues.Select(issue => issue.Message)),
                issues.Count > 0,
                true));
        }

        return rows;
    }

    private static string Declared(TraceNode node) =>
        TraceTestCoverage.OutcomeOf(node) switch
        {
            TraceTestOutcome.NotRecorded => "not recorded",
            TraceTestOutcome.NotRun => "not_run",
            TraceTestOutcome.Pass => "pass",
            TraceTestOutcome.Fail => "fail",
            TraceTestOutcome.Blocked => "blocked",
            _ => "not recorded"
        };
}
