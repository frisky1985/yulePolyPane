using System.Globalization;
using System.Net;
using System.Text;

namespace PolyPane.Core.Team;

/// <summary>One audit line a desktop uploads so the team server can aggregate across projects.</summary>
public sealed record TeamAuditRecord
{
    public required string ProjectId { get; init; }

    public required string Action { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Actor { get; init; }

    public string Target { get; init; } = string.Empty;

    public string Detail { get; init; } = string.Empty;
}

public sealed record TeamAuditUpload
{
    public IReadOnlyList<TeamAuditRecord> Entries { get; init; } = [];
}

public static class TeamAuditLimits
{
    /// <summary>One upload carries at most this many lines; the desktop sends its newest ones.</summary>
    public const int MaxUpload = 2000;

    /// <summary>The query route returns at most this many records.</summary>
    public const int MaxQuery = 2000;
}

public sealed record AuditBucket
{
    public required string Key { get; init; }

    public required int Count { get; init; }

    public required DateTimeOffset LastAt { get; init; }
}

/// <summary>Counts of audit records by action and by project inside an optional time window.</summary>
public sealed record TeamAuditSummary
{
    public int Total { get; init; }

    public int ProjectCount { get; init; }

    public DateTimeOffset? Since { get; init; }

    public DateTimeOffset? LatestAt { get; init; }

    public IReadOnlyList<AuditBucket> ByAction { get; init; } = [];

    public IReadOnlyList<AuditBucket> ByProject { get; init; } = [];

    public static TeamAuditSummary Build(IEnumerable<TeamAuditRecord> records, DateTimeOffset? since = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        var filtered = records
            .Where(record => since is null || record.At >= since)
            .ToList();

        return new TeamAuditSummary
        {
            Total = filtered.Count,
            ProjectCount = filtered.Select(record => record.ProjectId).Distinct(StringComparer.Ordinal).Count(),
            Since = since,
            LatestAt = filtered.Count == 0 ? null : filtered.Max(record => record.At),
            ByAction = Buckets(filtered, record => record.Action),
            ByProject = Buckets(filtered, record => record.ProjectId)
        };
    }

    private static IReadOnlyList<AuditBucket> Buckets(
        IReadOnlyList<TeamAuditRecord> records,
        Func<TeamAuditRecord, string> key) => records
        .GroupBy(key, StringComparer.Ordinal)
        .Select(group => new AuditBucket
        {
            Key = group.Key,
            Count = group.Count(),
            LastAt = group.Max(record => record.At)
        })
        .OrderByDescending(bucket => bucket.Count)
        .ThenBy(bucket => bucket.Key, StringComparer.Ordinal)
        .ToList();
}

/// <summary>What <c>GET /api/audit</c> returns: the records plus the counts the caller would compute.</summary>
public sealed record TeamAuditQueryResult
{
    public required TeamAuditSummary Summary { get; init; }

    public IReadOnlyList<TeamAuditRecord> Records { get; init; } = [];
}

/// <summary>
/// Renders a cross-project audit for people who do not run PolyPane: a Markdown table and a
/// self-contained HTML page. Only counts and the newest rows are included, not the whole log.
/// </summary>
public static class TeamAuditReport
{
    public const int MaxRows = 200;

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string ToMarkdown(
        string scope,
        TeamAuditSummary summary,
        IReadOnlyList<TeamAuditRecord> records)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(records);
        var text = new StringBuilder();
        text.AppendLine("# PolyPane cross-project audit");
        text.AppendLine();
        text.AppendLine($"- Scope: {Scoped(scope)}");
        text.AppendLine($"- Window: {Window(summary.Since)}");
        text.AppendLine($"- Records: {summary.Total} · projects: {summary.ProjectCount} · latest: {Moment(summary.LatestAt)}");
        text.AppendLine();

        text.AppendLine("## By action");
        text.AppendLine();
        text.AppendLine("| Action | Count | Latest |");
        text.AppendLine("| --- | --- | --- |");
        foreach (var bucket in summary.ByAction)
        {
            text.AppendLine($"| {Cell(bucket.Key)} | {bucket.Count} | {Moment(bucket.LastAt)} |");
        }

        text.AppendLine();
        text.AppendLine("## By project");
        text.AppendLine();
        text.AppendLine("| Project | Count | Latest |");
        text.AppendLine("| --- | --- | --- |");
        foreach (var bucket in summary.ByProject)
        {
            text.AppendLine($"| {Cell(bucket.Key)} | {bucket.Count} | {Moment(bucket.LastAt)} |");
        }

        text.AppendLine();
        text.AppendLine($"## Newest {Math.Min(records.Count, MaxRows)} record(s)");
        text.AppendLine();
        text.AppendLine("| At (UTC) | Project | Action | Target | Actor |");
        text.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var record in records.Take(MaxRows))
        {
            text.AppendLine(
                $"| {Moment(record.At)} | {Cell(record.ProjectId)} | {Cell(record.Action)} | " +
                $"{Cell(record.Target)} | {Cell(record.Actor)} |");
        }

        return text.ToString();
    }

    public static string ToHtml(
        string scope,
        TeamAuditSummary summary,
        IReadOnlyList<TeamAuditRecord> records)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(records);
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html>");
        html.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><title>PolyPane cross-project audit</title>");
        html.AppendLine("<style>");
        html.AppendLine("body{font-family:-apple-system,Segoe UI,Roboto,sans-serif;margin:32px;color:#1d1d1f;background:#fff}");
        html.AppendLine("h1{font-size:22px;margin:0 0 8px}h2{font-size:15px;margin:28px 0 8px}");
        html.AppendLine(".meta{color:#6b6b70;font-size:12px;line-height:1.7}");
        html.AppendLine("table{border-collapse:collapse;width:100%;font-size:12px}");
        html.AppendLine("th,td{border-bottom:1px solid #e5e5ea;padding:6px 8px;text-align:left}");
        html.AppendLine("th{color:#6b6b70;font-weight:600}.num{text-align:right;font-variant-numeric:tabular-nums}");
        html.AppendLine("</style></head><body>");
        html.AppendLine("<h1>PolyPane cross-project audit</h1>");
        html.Append("<p class=\"meta\">Scope: ").Append(Escape(Scoped(scope)))
            .Append("<br>Window: ").Append(Escape(Window(summary.Since)))
            .Append("<br>Records: ").Append(summary.Total)
            .Append(" · projects: ").Append(summary.ProjectCount)
            .Append(" · latest: ").Append(Escape(Moment(summary.LatestAt)))
            .AppendLine("</p>");

        AppendTable(html, "By action", "Action", summary.ByAction);
        AppendTable(html, "By project", "Project", summary.ByProject);

        html.AppendLine($"<h2>Newest {Math.Min(records.Count, MaxRows)} record(s)</h2>");
        html.AppendLine("<table><thead><tr><th>At (UTC)</th><th>Project</th><th>Action</th><th>Target</th><th>Actor</th></tr></thead><tbody>");
        foreach (var record in records.Take(MaxRows))
        {
            html.Append("<tr><td>").Append(Escape(Moment(record.At)))
                .Append("</td><td>").Append(Escape(record.ProjectId))
                .Append("</td><td>").Append(Escape(record.Action))
                .Append("</td><td>").Append(Escape(record.Target))
                .Append("</td><td>").Append(Escape(record.Actor))
                .AppendLine("</td></tr>");
        }

        html.AppendLine("</tbody></table></body></html>");
        return html.ToString();
    }

    private static void AppendTable(
        StringBuilder html,
        string heading,
        string column,
        IReadOnlyList<AuditBucket> buckets)
    {
        html.Append("<h2>").Append(Escape(heading)).AppendLine("</h2>");
        html.Append("<table><thead><tr><th>").Append(Escape(column))
            .AppendLine("</th><th class=\"num\">Count</th><th>Latest</th></tr></thead><tbody>");
        foreach (var bucket in buckets)
        {
            html.Append("<tr><td>").Append(Escape(bucket.Key))
                .Append("</td><td class=\"num\">").Append(bucket.Count)
                .Append("</td><td>").Append(Escape(Moment(bucket.LastAt)))
                .AppendLine("</td></tr>");
        }

        html.AppendLine("</tbody></table>");
    }

    private static string Scoped(string scope) =>
        string.IsNullOrWhiteSpace(scope) ? "all projects" : scope;

    private static string Window(DateTimeOffset? since) =>
        since is { } value
            ? $"since {value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", Culture)} UTC"
            : "all records";

    private static string Moment(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", Culture);

    private static string Moment(DateTimeOffset? value) =>
        value is { } at ? Moment(at) : "—";

    private static string Cell(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");

    private static string Escape(string value) => WebUtility.HtmlEncode(value);
}
