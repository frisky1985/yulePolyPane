namespace PolyPane.Core.Traceability;

/// <summary>
/// Factual activity counts from the local audit chain. It deliberately carries no compliance
/// score, maturity level or pass rate; a quiet project is not a compliant one.
/// </summary>
public sealed record TraceAuditTrend
{
    public int Total { get; init; }

    public int ApprovalEvents { get; init; }

    public int DocumentTransitions { get; init; }

    public int VerificationImports { get; init; }

    public int ReviewExports { get; init; }

    public DateTimeOffset? FirstAt { get; init; }

    public DateTimeOffset? LastAt { get; init; }

    public string LastConnectorAction { get; init; } = string.Empty;

    public DateTimeOffset? LastConnectorAt { get; init; }

    public int? ConnectorStaleDays { get; init; }

    public string Describe()
    {
        var parts = new List<string>
        {
            $"{Total} audit event(s)",
            $"{ApprovalEvents} approval(s)",
            $"{DocumentTransitions} document transition(s)",
            $"{VerificationImports} verification import(s)"
        };
        if (LastConnectorAt is { } at)
        {
            parts.Add($"{LastConnectorAction} {ConnectorStaleDays ?? 0} day(s) ago");
        }
        else
        {
            parts.Add("no connector sync recorded");
        }

        return string.Join(" · ", parts);
    }
}

public static class TraceAuditTrends
{
    private static readonly HashSet<string> ConnectorActions =
    [
        TraceAuditActions.FeishuSync,
        TraceAuditActions.FeishuReconcile,
        TraceAuditActions.FeishuDocs,
        TraceAuditActions.GitLabSync,
        TraceAuditActions.GitLabReconcile
    ];

    public static TraceAuditTrend Build(IEnumerable<TraceAuditEntry> entries, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var connector = list
            .Where(entry => ConnectorActions.Contains(entry.Action))
            .OrderByDescending(entry => entry.At)
            .FirstOrDefault();
        return new TraceAuditTrend
        {
            Total = list.Count,
            ApprovalEvents = list.Count(entry => entry.Action.StartsWith("approval.", StringComparison.Ordinal)),
            DocumentTransitions = list.Count(entry =>
                string.Equals(entry.Action, TraceAuditActions.DocumentTransition, StringComparison.Ordinal)),
            VerificationImports = list.Count(entry =>
                string.Equals(entry.Action, TraceAuditActions.VerificationImport, StringComparison.Ordinal)),
            ReviewExports = list.Count(entry =>
                string.Equals(entry.Action, TraceAuditActions.ReviewExport, StringComparison.Ordinal)),
            FirstAt = list.Count == 0 ? null : list.Min(entry => entry.At),
            LastAt = list.Count == 0 ? null : list.Max(entry => entry.At),
            LastConnectorAction = connector?.Action ?? string.Empty,
            LastConnectorAt = connector?.At,
            ConnectorStaleDays = connector is null
                ? null
                : Math.Max(0, (int)(now - connector.At).TotalDays)
        };
    }
}
