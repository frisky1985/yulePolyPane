using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public enum TraceExportFormat
{
    Html,
    Docx,
    Xlsx,
    Pdf
}

public sealed record TraceExportFile(
    TraceExportFormat Format,
    string Name,
    string Sha256,
    long Length);

public sealed record TraceReviewExportReview(string Id, string Sha256);

public sealed record TraceReviewExportCoverage(
    int Covered,
    int Failed,
    int Blocked,
    int NotRun,
    int Uncovered);

public sealed record TraceReviewExportChains(int Requirements, int WithBreaks);

public sealed record TraceReviewExportManifest
{
    public required string BaselineId { get; init; }
    public required string SourceRevision { get; init; }
    public required DateTimeOffset FrozenAt { get; init; }
    public required DateTimeOffset ExportedAt { get; init; }
    public required string ApprovalSummary { get; init; }
    public required IReadOnlyList<TraceExportFile> Files { get; init; }
    public IReadOnlyList<TraceReviewExportReview> Reviews { get; init; } = [];
    public TraceReviewExportCoverage? Coverage { get; init; }
    public TraceReviewExportChains? Chains { get; init; }
}

public sealed record TraceReviewExportResult(
    string DirectoryPath,
    string BaselineId,
    string ManifestPath,
    IReadOnlyList<TraceExportFile> Files);

public sealed record TraceReviewSourceDocument(
    string RelativePath,
    string Title,
    string Markdown,
    IReadOnlyList<string> ItemIds);

/// <summary>The immutable content projected into every review export format.</summary>
public sealed record TraceReviewPackage
{
    public required string ProjectName { get; init; }
    public required TraceBaseline Baseline { get; init; }
    public required DateTimeOffset ExportedAt { get; init; }
    public required string ApprovalSummary { get; init; }
    public required IReadOnlyList<TraceReviewSourceDocument> SourceDocuments { get; init; }

    /// <summary>Closed review sessions anchored to this baseline.</summary>
    public IReadOnlyList<TraceReviewSession> Reviews { get; init; } = [];
}

/// <summary>
/// Creates derived review documents from a frozen baseline. The Markdown workspace
/// remains the source of truth; generated packages live under exports/ and are
/// excluded from subsequent scans.
/// </summary>
public sealed class TraceReviewExporter
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _projectRoot;

    public TraceReviewExporter(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public string ExportsRoot => Path.Combine(_projectRoot, "exports");

    public async Task<TraceReviewExportResult> ExportAsync(
        TraceBaseline baseline,
        IEnumerable<TraceExportFormat> formats,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(formats);
        var selected = formats.Distinct().ToList();
        if (selected.Count == 0)
        {
            throw new ArgumentException("Select at least one export format.", nameof(formats));
        }

        if (!TraceBaselineHasher.Verify(baseline))
        {
            throw new InvalidDataException(
                $"Baseline '{baseline.BaselineId}' failed its integrity check and cannot be exported.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var reviewStore = new TraceReviewStore(_projectRoot);
        var reviewCatalog = await reviewStore.ListAsync(cancellationToken).ConfigureAwait(false);
        var reviews = reviewCatalog.Sessions
            .Where(session => !session.IsOpen &&
                              string.Equals(session.BaselineContentHash, baseline.ContentHash, StringComparison.Ordinal))
            .ToList();
        var package = TraceReviewContent.Load(_projectRoot, baseline, exportedAt) with { Reviews = reviews };
        Directory.CreateDirectory(ExportsRoot);
        var packageName = CreatePackageName(baseline.BaselineId, exportedAt);
        var destination = Path.Combine(ExportsRoot, packageName);
        for (var suffix = 2; Directory.Exists(destination); suffix++)
        {
            destination = Path.Combine(ExportsRoot, $"{packageName}-{suffix}");
        }

        var temporary = Path.Combine(ExportsRoot, $".{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            var files = new List<TraceExportFile>();
            foreach (var format in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = $"trace-review.{format.ToString().ToLowerInvariant()}";
                var path = Path.Combine(temporary, name);
                switch (format)
                {
                    case TraceExportFormat.Html:
                        await File.WriteAllTextAsync(
                            path,
                            TraceReviewHtml.Render(package),
                            Utf8,
                            cancellationToken).ConfigureAwait(false);
                        break;
                    case TraceExportFormat.Docx:
                        TraceReviewOpenXml.WriteDocx(path, package);
                        break;
                    case TraceExportFormat.Xlsx:
                        TraceReviewOpenXml.WriteXlsx(path, package);
                        break;
                    case TraceExportFormat.Pdf:
                        TraceReviewPdf.Write(path, package);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(formats), format, "Unsupported export format.");
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                files.Add(new TraceExportFile(
                    format,
                    name,
                    TraceBaselineHasher.ComputeSha256(bytes),
                    bytes.LongLength));
            }

            var reviewRefs = new List<TraceReviewExportReview>(reviews.Count);
            foreach (var review in reviews)
            {
                var reviewPath = reviewStore.GetPath(review.Id);
                if (!File.Exists(reviewPath))
                {
                    continue;
                }

                var reviewBytes = await File.ReadAllBytesAsync(reviewPath, cancellationToken).ConfigureAwait(false);
                reviewRefs.Add(new TraceReviewExportReview(
                    review.Id,
                    TraceBaselineHasher.ComputeSha256(reviewBytes)));
            }

            var manifest = new TraceReviewExportManifest
            {
                BaselineId = baseline.BaselineId,
                SourceRevision = baseline.SourceRevision,
                FrozenAt = baseline.FrozenAt,
                ExportedAt = exportedAt,
                ApprovalSummary = package.ApprovalSummary,
                Files = files,
                Reviews = reviewRefs,
                Coverage = CreateCoverageSummary(TraceReviewContent.Coverage(package)),
                Chains = CreateChainSummary(TraceReviewContent.Chains(package))
            };
            var manifestPath = Path.Combine(temporary, "manifest.json");
            await File.WriteAllTextAsync(
                manifestPath,
                JsonSerializer.Serialize(manifest, ManifestOptions),
                Utf8,
                cancellationToken).ConfigureAwait(false);

            Directory.Move(temporary, destination);
            return new TraceReviewExportResult(
                destination,
                baseline.BaselineId,
                Path.Combine(destination, "manifest.json"),
                files);
        }
        catch
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }

            throw;
        }
    }

    private static TraceReviewExportCoverage CreateCoverageSummary(TraceTestCoverage coverage) => new(
        coverage.Covered,
        coverage.Failed,
        coverage.Blocked,
        coverage.NotRun,
        coverage.Uncovered);

    private static TraceReviewExportChains CreateChainSummary(IReadOnlyList<TraceChain> chains) => new(
        chains.Count,
        chains.Count(chain => chain.HasBreaks));

    private static string CreatePackageName(string baselineId, DateTimeOffset exportedAt)
    {
        var safeId = string.Concat(baselineId.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-'));
        return $"{safeId}-{exportedAt.ToUniversalTime():yyyyMMdd-HHmmss}";
    }
}

internal static class TraceReviewContent
{
    public static TraceReviewPackage Load(
        string projectRoot,
        TraceBaseline baseline,
        DateTimeOffset exportedAt)
    {
        var sources = baseline.SourceDocuments
            .OrderBy(document => document.RelativePath, StringComparer.Ordinal)
            .Select(document => new TraceReviewSourceDocument(
                document.RelativePath,
                document.Title,
                StripManagedBlocks(document.Markdown),
                document.ItemIds))
            .ToList();

        var approvedItems = baseline.Nodes.Count(node => string.Equals(
            node.GetAttribute(TraceAttributeNames.Status),
            "approved",
            StringComparison.OrdinalIgnoreCase));
        var approvedDocuments = baseline.Documents.Count(document => document.IsApproved);
        var approval = $"{approvedDocuments}/{baseline.Documents.Count} managed documents approved; " +
                       $"{approvedItems}/{baseline.Nodes.Count} items approved";

        return new TraceReviewPackage
        {
            ProjectName = new DirectoryInfo(projectRoot).Name,
            Baseline = baseline,
            ExportedAt = exportedAt,
            ApprovalSummary = approval,
            SourceDocuments = sources
        };
    }

    internal static IReadOnlyList<IReadOnlyList<string>> ItemRows(TraceReviewPackage package) =>
        [.. package.Baseline.Nodes
            .OrderBy(node => node.Id, StringComparer.Ordinal)
            .Select(node => (IReadOnlyList<string>)
            [
                node.Id,
                node.Kind.ToString(),
                node.DisplayTitle,
                node.ProcessSummary,
                node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty,
                node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty,
                node.GetAttribute(TraceAttributeNames.Verification) ?? string.Empty,
                node.Revision,
                string.Join("; ", package.Baseline.Relations
                    .Where(relation => TraceIdentity.IsSameId(relation.From, node.Id))
                    .Select(relation => $"{relation.Kind.ToDeclarationName()} {relation.To}"))
            ])];

    internal static IReadOnlyList<IReadOnlyList<string>> LinkRows(TraceReviewPackage package) =>
        [.. package.Baseline.Relations
            .OrderBy(relation => relation.From, StringComparer.Ordinal)
            .ThenBy(relation => relation.To, StringComparer.Ordinal)
            .Select(relation => (IReadOnlyList<string>)
            [
                relation.From,
                relation.Kind.ToDeclarationName(),
                relation.To,
                relation.Status.ToString(),
                relation.Provenance
            ])];

    internal static IReadOnlyList<string> MatrixHeaders() =>
    [
        "ID", "Kind", "Title", .. TraceProcessValues.All, "Gaps", "Suspect"
    ];

    internal static IReadOnlyList<IReadOnlyList<string>> MatrixRows(TraceReviewPackage package)
    {
        var matrix = TraceMatrix.FromBaseline(package.Baseline);
        return
        [
            .. matrix.Rows.Select(row => (IReadOnlyList<string>)
            [
                row.Node.Id,
                row.Node.Kind.ToString(),
                row.Node.DisplayTitle,
                .. TraceProcessValues.All.Select(process => DescribeCell(row[process])),
                string.Join("; ", row.Cells.SelectMany(cell => cell.Gaps).Distinct()),
                row.HasSuspect ? "yes" : string.Empty
            ])
        ];
    }

    private static string DescribeCell(TraceMatrixCell cell)
    {
        if (cell.IsEmpty)
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        if (cell.IsSelf)
        {
            parts.Add("self");
        }

        if (cell.IsCoverage)
        {
            parts.Add("covers");
        }

        if (cell.IsSource)
        {
            parts.Add("source");
        }

        var text = string.Join(" + ", parts);
        if (cell.RelationKinds.Count > 0)
        {
            text += " (" + string.Join(", ", cell.RelationKinds.Select(kind => kind.ToDeclarationName())) + ")";
        }

        if (cell.HasGap)
        {
            text += " · gap " + string.Join(", ", cell.Gaps);
        }

        if (cell.IsSuspect)
        {
            text += " · suspect";
        }

        return text;
    }

    internal static IReadOnlyList<IReadOnlyList<string>> DocumentRows(TraceReviewPackage package) =>
        [.. package.Baseline.Documents
            .OrderBy(document => document.Id, StringComparer.Ordinal)
            .Select(document => (IReadOnlyList<string>)
            [
                document.Id,
                document.DisplayTitle,
                document.VersionText,
                document.Status.ToString(),
                document.Owner,
                document.ApprovedBy,
                string.Join(", ", document.Links)
            ])];

    internal static IReadOnlyList<IReadOnlyList<string>> ProcessRows(TraceReviewPackage package) =>
        [.. package.Baseline.Processes
            .OrderBy(process => process.Process, StringComparer.Ordinal)
            .Select(process => (IReadOnlyList<string>)
            [
                process.Process,
                process.Status.ToString(),
                process.NodeCount.ToString(),
                process.GapCount.ToString(),
                process.SuspectCount.ToString(),
                process.ErrorCount.ToString()
            ])];

    /// <summary>Coverage is recomputed from the frozen baseline, never stored.</summary>
    internal static TraceTestCoverage Coverage(TraceReviewPackage package) =>
        TraceTestCoverage.Build(package.Baseline.ToGraph());

    internal static string CoverageSummary(TraceTestCoverage coverage) =>
        $"{coverage.Covered} covered · {coverage.Failed} failed · {coverage.Blocked} blocked · " +
        $"{coverage.NotRun} not run · {coverage.Uncovered} uncovered";

    internal static string CoverageStateLabel(TraceCoverageState state) => state switch
    {
        TraceCoverageState.Covered => "covered",
        TraceCoverageState.Failed => "failed",
        TraceCoverageState.Blocked => "blocked",
        TraceCoverageState.NotRun => "not run",
        _ => "uncovered"
    };

    internal static IReadOnlyList<IReadOnlyList<string>> CoverageRows(TraceReviewPackage package) =>
        [.. Coverage(package).Entries.Select(entry => (IReadOnlyList<string>)
        [
            entry.RequirementId,
            CoverageStateLabel(entry.State),
            string.Join(", ", entry.TestIds)
        ])];

    /// <summary>Requirement chains are recomputed from the frozen baseline, never stored.</summary>
    internal static IReadOnlyList<TraceChain> Chains(TraceReviewPackage package) =>
        TraceChain.BuildAll(package.Baseline.ToGraph());

    internal static IReadOnlyList<IReadOnlyList<string>> ChainRows(TraceReviewPackage package) =>
        [.. Chains(package).Select(chain => (IReadOnlyList<string>)
        [
            chain.RootId,
            JoinIds(chain.DesignIds),
            JoinIds(chain.CodeIds),
            JoinIds(chain.TestIds),
            string.Join("; ", chain.Breaks.Select(item => $"{item.ItemId}: {item.Code}"))
        ])];

    internal static string ChainSummary(IReadOnlyList<TraceChain> chains) =>
        $"{chains.Count} requirement chains · {chains.Count(chain => chain.HasBreaks)} with breaks";

    private static string JoinIds(IReadOnlyList<string> ids) =>
        ids.Count == 0 ? string.Empty : string.Join(", ", ids);

    internal static IReadOnlyList<(string Label, string Value)> CoverageMetadata(TraceReviewPackage package)
    {
        var coverage = Coverage(package);
        return
        [
            ("Baseline", package.Baseline.BaselineId),
            ("Counts", CoverageSummary(coverage)),
            ("Generated (UTC)", package.ExportedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
            ("Reading", "Fact counts of recorded test results; no score, ranking or gate is applied.")
        ];
    }

    internal static IReadOnlyList<IReadOnlyList<string>> ReviewCommentRows(TraceReviewSession review) =>        [.. review.Comments.Select(comment => (IReadOnlyList<string>)
        [
            comment.At.ToString("yyyy-MM-dd HH:mm"),
            comment.Author,
            comment.ItemId.Length == 0 ? "(general)" : comment.ItemId,
            comment.Kind.ToString(),
            comment.Text
        ])];

    internal static IReadOnlyList<(string Label, string Value)> ReviewMetadata(TraceReviewSession review) =>
    [
        ("Review", $"{review.Id} · {review.Title}"),
        ("Baseline", $"{review.BaselineId} · {review.BaselineContentHash}"),
        ("Scope", review.CoversWholeBaseline
            ? "Whole baseline"
            : $"{review.ItemIds.Count} item(s): {string.Join(", ", review.ItemIds)}"),
        ("Created", $"{review.CreatedAt:yyyy-MM-dd HH:mm} by {review.CreatedBy}"),
        ("Closed", review.ClosedAt is { } closedAt
            ? $"{closedAt:yyyy-MM-dd HH:mm} by {review.ClosedBy}"
            : "Open"),
        ("Outcome", review.Conclusion is { } conclusion
            ? $"{conclusion.Outcome}{(conclusion.Notes.Length > 0 ? $" · {conclusion.Notes}" : string.Empty)}"
            : "—")
    ];

    internal static IReadOnlyList<(string Label, string Value)> Metadata(TraceReviewPackage package) =>    [
        ("Project", package.ProjectName),
        ("Baseline", package.Baseline.BaselineId),
        ("Source revision", package.Baseline.SourceRevision),
        ("Frozen (UTC)", package.Baseline.FrozenAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("Exported (UTC)", package.ExportedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("Approval", package.ApprovalSummary),
        ("Coverage scope", TraceReviewEvidence.ScopeStatement()),
        ("Recompute", $"PolyPane {TraceReviewEvidence.ToolVersion}; every link cites file:line, so the same Markdown snapshot reproduces these pages."),
        ("Contents", $"{package.Baseline.Nodes.Count} items · {package.Baseline.Relations.Count} links · {package.Baseline.Documents.Count} managed documents"),
        ("Source", "Markdown workspace; these exports are derived review artifacts")
    ];

    private static string StripManagedBlocks(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var kept = new List<string>(lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            if (!IsManagedOpening(trimmed))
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

    private static bool IsManagedOpening(string line) =>
        line is "```polypane" or "~~~polypane" or "```polypane-doc" or "~~~polypane-doc";

}

internal static class TraceReviewHtml
{
    public static string Render(TraceReviewPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var html = new StringBuilder();
        html.AppendLine("<!doctype html>");
        html.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.AppendLine($"<title>{Encode(package.ProjectName)} · Trace review</title>");
        html.AppendLine("""
            <style>
            :root{color-scheme:light;--ink:#17212b;--muted:#5e6b78;--line:#d7dee5;--soft:#f4f7fa;--accent:#155eef}
            *{box-sizing:border-box}body{margin:0 auto;max-width:1500px;padding:32px;color:var(--ink);font:14px/1.55 "Segoe UI",Arial,sans-serif}
            h1{font-size:28px;margin:0 0 6px}h2{font-size:19px;margin:30px 0 10px;border-bottom:2px solid var(--accent);padding-bottom:5px}
            h3{font-size:16px;margin:22px 0 8px}p{margin:7px 0}.muted,small{color:var(--muted)}
            dl{display:grid;grid-template-columns:180px 1fr;gap:5px 14px;background:var(--soft);padding:16px;border:1px solid var(--line);border-radius:6px}
            dt{font-weight:600}dd{margin:0;overflow-wrap:anywhere}table{width:100%;border-collapse:collapse;font-size:12px;margin:8px 0 16px}
            th{text-align:left;background:#eaf0f6;color:#26384a}th,td{border:1px solid var(--line);padding:6px;vertical-align:top;overflow-wrap:anywhere}
            tr:nth-child(even) td{background:#fafcfd}.source{padding:14px;border:1px solid var(--line);border-radius:6px;margin:12px 0}
            table.matrix{font-size:10px}table.matrix th,table.matrix td{padding:4px 3px}
            table.matrix td:nth-child(n+4):nth-child(-n+14){text-align:center}
            .source pre{white-space:pre-wrap;overflow-wrap:anywhere;font:12px/1.55 Consolas,monospace;margin:10px 0 0}
            .notice{border-left:3px solid var(--accent);padding:6px 12px;color:var(--muted)}
            @page{size:A4 landscape;margin:14mm}@media print{body{max-width:none;padding:0;font-size:11px}table{font-size:9px}.source{break-inside:avoid}h2{break-after:avoid}}
            </style></head><body>
            """);
        html.AppendLine($"<h1>{Encode(package.ProjectName)} · Trace review</h1>");
        html.AppendLine("<p class=\"notice\">Generated from a frozen baseline. Markdown remains the only source of truth.</p>");
        html.AppendLine("<dl>");
        foreach (var (label, value) in TraceReviewContent.Metadata(package))
        {
            html.AppendLine($"<dt>{Encode(label)}</dt><dd>{Encode(value)}</dd>");
        }

        html.AppendLine("</dl>");
        AppendTable(html, "Process assurance", ["Process", "Status", "Items", "Gaps", "Suspect", "Errors"], TraceReviewContent.ProcessRows(package));
        AppendCoverage(html, package);
        AppendTable(html, "Managed documents", ["ID", "Title", "Version", "Status", "Owner", "Approved by", "Links"], TraceReviewContent.DocumentRows(package));
        AppendTable(html, "Trace items", ["ID", "Kind", "Title", "Process", "Owner", "Status", "Verification", "Revision", "Outgoing links"], TraceReviewContent.ItemRows(package));
        AppendTable(html, "Trace links", ["From", "Relation", "To", "Status", "Provenance"], TraceReviewContent.LinkRows(package));
        AppendEvidence(html, package);
        AppendTable(
            html,
            "Trace chains",
            ["Requirement", "Design", "Code", "Verification tests", "Breaks"],
            TraceReviewContent.ChainRows(package));
        AppendMatrix(html, package);
        AppendReviews(html, package);

        if (package.SourceDocuments.Count > 0)
        {
            html.AppendLine("<h2>Source documents</h2>");
            foreach (var document in package.SourceDocuments)
            {
                html.AppendLine("<section class=\"source\">");
                html.AppendLine($"<h3>{Encode(document.Title)}</h3>");
                html.AppendLine($"<small>{Encode(document.RelativePath)} · items: {Encode(string.Join(", ", document.ItemIds))}</small>");
                html.AppendLine($"<pre>{Encode(document.Markdown)}</pre>");
                html.AppendLine("</section>");
            }
        }

        html.AppendLine("</body></html>");
        return html.ToString();
    }

    private static void AppendTable(
        StringBuilder html,
        string title,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        string? note = null)
    {
        html.AppendLine($"<h2>{Encode(title)}</h2>");
        if (note is not null)
        {
            html.AppendLine($"<p class=\"muted\">{Encode(note)}</p>");
        }

        if (rows.Count == 0)
        {
            html.AppendLine("<p class=\"muted\">No entries.</p>");
            return;
        }

        html.AppendLine("<table><thead><tr>");
        foreach (var header in headers)
        {
            html.AppendLine($"<th>{Encode(header)}</th>");
        }

        html.AppendLine("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            html.AppendLine("<tr>");
            foreach (var value in row)
            {
                html.AppendLine($"<td>{Encode(value)}</td>");
            }

            html.AppendLine("</tr>");
        }

        html.AppendLine("</tbody></table>");
    }

    private static void AppendCoverage(StringBuilder html, TraceReviewPackage package)
    {
        var coverage = TraceReviewContent.Coverage(package);
        html.AppendLine("<h2>Test coverage</h2>");
        html.AppendLine("<p class=\"muted\">Requirements counted by the result their verification tests recorded. This page lists facts only; no score, ranking or gate is applied.</p>");
        html.AppendLine($"<p><strong>{Encode(TraceReviewContent.CoverageSummary(coverage))}</strong></p>");
        if (coverage.Entries.Count == 0)
        {
            html.AppendLine("<p class=\"muted\">No requirement items in this baseline.</p>");
            return;
        }

        AppendTable(
            html,
            "Requirements",
            ["Requirement", "State", "Verification tests"],
            TraceReviewContent.CoverageRows(package));
    }

    private static void AppendEvidence(StringBuilder html, TraceReviewPackage package)
    {
        AppendTable(
            html,
            "Coverage scope",
            TraceReviewEvidence.ScopeHeaders(),
            TraceReviewEvidence.ScopeRows(package),
            TraceReviewEvidence.ScopeStatement());
        AppendTable(
            html,
            "Trace gaps",
            TraceReviewEvidence.GapHeaders(),
            TraceReviewEvidence.GapRows(package),
            "One row per gap the process rules reported, with the owner to follow up and the relation the rule expected. No severity and no score are assigned.");
        AppendTable(
            html,
            "Link evidence",
            TraceReviewEvidence.EvidenceHeaders(),
            TraceReviewEvidence.EvidenceRows(package),
            "Every link with the declaration it came from and both endpoints' file:line; open the Markdown at that line to read the source.");
    }

    private static void AppendMatrix(StringBuilder html, TraceReviewPackage package)
    {
        var headers = TraceReviewContent.MatrixHeaders();
        var rows = TraceReviewContent.MatrixRows(package);
        html.AppendLine("<h2>Traceability matrix</h2>");
        html.AppendLine("<p class=\"muted\">Rows are items, columns are the eleven processes. A cell records self, coverage, source, the relation kinds, any gap and any suspect link. No score is computed.</p>");
        if (rows.Count == 0)
        {
            html.AppendLine("<p class=\"muted\">No entries.</p>");
            return;
        }

        html.AppendLine("<table class=\"matrix\"><thead><tr>");
        foreach (var header in headers)
        {
            html.AppendLine($"<th>{Encode(header)}</th>");
        }

        html.AppendLine("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            html.AppendLine("<tr>");
            foreach (var value in row)
            {
                html.AppendLine($"<td>{Encode(value)}</td>");
            }

            html.AppendLine("</tr>");
        }

        html.AppendLine("</tbody></table>");
    }

    private static void AppendReviews(StringBuilder html, TraceReviewPackage package)
    {
        if (package.Reviews.Count == 0)
        {
            return;
        }

        html.AppendLine("<h2>Reviews</h2>");
        html.AppendLine("<p class=\"muted\">Closed review sessions anchored to this baseline. They record discussion and conclusions, not signatures.</p>");
        foreach (var review in package.Reviews)
        {
            html.AppendLine("<section class=\"source\">");
            html.AppendLine($"<h3>{Encode(review.Title)}</h3>");
            html.AppendLine("<dl>");
            foreach (var (label, value) in TraceReviewContent.ReviewMetadata(review))
            {
                html.AppendLine($"<dt>{Encode(label)}</dt><dd>{Encode(value)}</dd>");
            }

            html.AppendLine("</dl>");
            AppendTable(
                html,
                "Comments",
                ["Time", "Author", "Item", "Kind", "Text"],
                TraceReviewContent.ReviewCommentRows(review));
            html.AppendLine("</section>");
        }
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
