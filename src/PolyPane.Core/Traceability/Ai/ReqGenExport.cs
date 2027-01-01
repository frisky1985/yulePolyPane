using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>One row of the confirmation summary that every export package carries.</summary>
public sealed record TraceReviewConfirmation(
    string RequirementId,
    string Decision,
    string ConfirmedBy,
    string ConfirmedAt,
    string Model,
    string TemplateVersion,
    string ContentHash,
    string DocumentHash,
    int Decisions,
    string Note);

public sealed record TraceExportConfirmations(
    int Requirements,
    int Confirmed,
    int Rejected,
    int Missing,
    string Sha256)
{
    public string Text =>
        $"{Confirmed}/{Requirements} requirement(s) confirmed · {Rejected} rejected · {Missing} without a record";
}

/// <summary>
/// Projects the confirmation records onto the shapes the exporters render. Requirements without a
/// record are listed explicitly instead of being left out: an auditor has to see the absence, not
/// infer it from a shorter table.
/// </summary>
public static class ReqGenExport
{
    public const string NoRecord = "no record";

    public static readonly string[] Headers =
    [
        "Requirement", "Decision", "Confirmed by", "Confirmed at", "Model", "Template",
        "Content hash", "File hash", "Decisions", "Note"
    ];

    public static IReadOnlyList<TraceReviewConfirmation> Rows(
        TraceBaseline baseline,
        IReadOnlyDictionary<string, IReadOnlyList<ReqGenRecord>> records)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(records);
        var rows = new List<TraceReviewConfirmation>();
        foreach (var node in baseline.Nodes
                     .Where(node => ReqGenGate.IsRequirementKind(node.Kind))
                     .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal))
        {
            var id = TraceIdentity.Normalize(node.Id);
            if (!records.TryGetValue(id, out var history) || history.Count == 0)
            {
                rows.Add(new TraceReviewConfirmation(
                    id,
                    NoRecord,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    0,
                    "No confirmation record was found at export time."));
                continue;
            }

            var latest = history[^1];
            rows.Add(new TraceReviewConfirmation(
                id,
                latest.LatestDecision.Length == 0 ? NoRecord : latest.LatestDecision,
                latest.ConfirmedBy,
                latest.ConfirmedAt,
                latest.Model,
                latest.TemplateVersion,
                latest.ContentHash,
                latest.DocumentHash,
                latest.Decisions.Count,
                DescribeHistory(history)));
        }

        return rows;
    }

    public static IReadOnlyList<IReadOnlyList<string>> Cells(IReadOnlyList<TraceReviewConfirmation> rows) =>
        [.. rows.Select(row => (IReadOnlyList<string>)
        [
            row.RequirementId,
            row.Decision,
            row.ConfirmedBy,
            row.ConfirmedAt,
            row.Model,
            row.TemplateVersion,
            row.ContentHash,
            row.DocumentHash,
            row.Decisions.ToString(),
            row.Note
        ])];

    public static string Summary(IReadOnlyList<TraceReviewConfirmation> rows) =>
        Summarize(rows).Text;

    public static TraceExportConfirmations Summarize(IReadOnlyList<TraceReviewConfirmation> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new TraceExportConfirmations(
            rows.Count,
            rows.Count(row => row.Decision is "accepted" or "edited"),
            rows.Count(row => row.Decision == "rejected"),
            rows.Count(row => row.Decision == NoRecord),
            TraceBaselineHasher.ComputeSha256(ReqGenJson.Utf8.GetBytes(RenderCsv(rows))));
    }

    /// <summary>Sidecar for the ReqIF package, where the XML itself stays untouched.</summary>
    public static string RenderCsv(IReadOnlyList<TraceReviewConfirmation> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var builder = new StringBuilder();
        builder.AppendLine("requirement_id,decision,confirmed_by,confirmed_at,model,template_version," +
                           "content_hash,document_hash,decisions,note");
        foreach (var row in rows)
        {
            builder
                .Append(Escape(row.RequirementId)).Append(',')
                .Append(Escape(row.Decision)).Append(',')
                .Append(Escape(row.ConfirmedBy)).Append(',')
                .Append(Escape(row.ConfirmedAt)).Append(',')
                .Append(Escape(row.Model)).Append(',')
                .Append(Escape(row.TemplateVersion)).Append(',')
                .Append(Escape(row.ContentHash)).Append(',')
                .Append(Escape(row.DocumentHash)).Append(',')
                .Append(row.Decisions.ToString()).Append(',')
                .Append(Escape(row.Note))
                .AppendLine();
        }

        return builder.ToString();
    }

    private static string DescribeHistory(IReadOnlyList<ReqGenRecord> history)
    {
        if (history.Count == 1 && history[0].Decisions.Count <= 1)
        {
            return "Confirmed at the first decision.";
        }

        var decisions = history[^1].Decisions;
        var rejected = decisions.Count(decision => decision.Decision == ReqGenDecisionNames.Rejected);
        var edited = decisions.Count(decision => decision.Decision == ReqGenDecisionNames.Edited);
        return $"{history.Count} record(s) · {decisions.Count} decision(s) · " +
               $"{rejected} rejected · {edited} edited";
    }

    private static string Escape(string value) =>
        value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}
