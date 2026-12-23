using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record TraceImpactExportFile(
    TraceExportFormat Format,
    string Name,
    string Sha256);

public sealed record TraceImpactExportManifest
{
    public required string BaselineId { get; init; }
    public required string BaselineContentHash { get; init; }
    public required string BaselineGraphDigest { get; init; }
    public required string SourceRevision { get; init; }
    public required DateTimeOffset FrozenAt { get; init; }
    public required DateTimeOffset ExportedAt { get; init; }
    public required int ChangedCount { get; init; }
    public required int AddedCount { get; init; }
    public required int RemovedCount { get; init; }
    public required int AffectedCount { get; init; }
    public required int SuspectPathCount { get; init; }
    public required IReadOnlyList<TraceImpactExportFile> Files { get; init; }
}

public sealed record TraceImpactExportResult(
    string DirectoryPath,
    string BaselineId,
    string BaselineContentHash,
    string ManifestPath,
    IReadOnlyList<TraceImpactExportFile> Files);

/// <summary>
/// Writes the impact analysis as a standalone attachment next to the review
/// exports. The attachment records the baseline id, content hash and graph digest
/// it was compared against, so a reader can re-derive the same change set.
/// </summary>
public sealed class TraceImpactExporter
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _projectRoot;

    public TraceImpactExporter(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public string ExportsRoot => Path.Combine(_projectRoot, "exports", "impact");

    public async Task<TraceImpactExportResult> ExportAsync(
        TraceBaseline baseline,
        TraceGraph current,
        IEnumerable<TraceExportFormat> formats,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(formats);

        var selected = formats.Distinct().ToList();
        if (selected.Any(format => format is not (TraceExportFormat.Html or TraceExportFormat.Pdf)))
        {
            throw new ArgumentException("The impact attachment supports HTML and PDF only.", nameof(formats));
        }

        if (selected.Count == 0)
        {
            throw new ArgumentException("Select at least one export format.", nameof(formats));
        }

        if (!TraceBaselineHasher.Verify(baseline))
        {
            throw new InvalidDataException(
                $"Baseline '{baseline.BaselineId}' failed its integrity check and cannot be compared.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var overlay = TraceImpactOverlayBuilder.Build(baseline, current);
        var projectName = new DirectoryInfo(_projectRoot).Name;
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
            var files = new List<TraceImpactExportFile>();
            foreach (var format in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = $"impact.{format.ToString().ToLowerInvariant()}";
                var path = Path.Combine(temporary, name);
                if (format == TraceExportFormat.Html)
                {
                    await File.WriteAllTextAsync(
                        path,
                        TraceImpactHtml.Render(projectName, overlay, exportedAt),
                        Utf8,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    TraceImpactPdf.Write(path, projectName, overlay, exportedAt);
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                files.Add(new TraceImpactExportFile(
                    format,
                    name,
                    TraceBaselineHasher.ComputeSha256(bytes)));
            }

            var manifest = new TraceImpactExportManifest
            {
                BaselineId = baseline.BaselineId,
                BaselineContentHash = baseline.ContentHash,
                BaselineGraphDigest = baseline.GraphDigest,
                SourceRevision = baseline.SourceRevision,
                FrozenAt = baseline.FrozenAt,
                ExportedAt = exportedAt,
                ChangedCount = overlay.ChangedCount,
                AddedCount = overlay.AddedCount,
                RemovedCount = overlay.RemovedCount,
                AffectedCount = overlay.Report.Impacted.Count,
                SuspectPathCount = overlay.SuspectPathCount,
                Files = files
            };
            var manifestPath = Path.Combine(temporary, "manifest.json");
            await File.WriteAllTextAsync(
                manifestPath,
                JsonSerializer.Serialize(manifest, ManifestOptions),
                Utf8,
                cancellationToken).ConfigureAwait(false);

            Directory.Move(temporary, destination);
            return new TraceImpactExportResult(
                destination,
                baseline.BaselineId,
                baseline.ContentHash,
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

    private static string CreatePackageName(string baselineId, DateTimeOffset exportedAt)
    {
        var safeId = string.Concat(baselineId.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-'));
        return $"impact-{safeId}-{exportedAt.ToUniversalTime():yyyyMMdd-HHmmss}";
    }
}

internal static class TraceImpactContent
{
    public static IReadOnlyList<(string Label, string Value)> Metadata(
        string projectName,
        TraceImpactOverlay overlay,
        DateTimeOffset exportedAt) =>
    [
        ("Project", projectName),
        ("Baseline", overlay.BaselineId),
        ("Baseline content hash", overlay.BaselineContentHash),
        ("Baseline graph digest", overlay.BaselineGraphDigest),
        ("Baseline revision", overlay.BaselineSourceRevision),
        ("Frozen (UTC)", overlay.BaselineFrozenAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("Compared (UTC)", exportedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("Changes", $"{overlay.ChangedCount} changed · {overlay.AddedCount} added · {overlay.RemovedCount} removed"),
        ("Downstream", $"{overlay.Report.Impacted.Count} item(s), {overlay.SuspectPathCount} through a suspect link"),
        ("Removed links", overlay.RemovedLinkCount.ToString()),
        ("Source", "Markdown workspace; this attachment is derived from the frozen baseline")
    ];

    public static IReadOnlyList<IReadOnlyList<string>> ChangeRows(TraceImpactOverlay overlay) =>
    [
        .. overlay.Changes.Select(change => (IReadOnlyList<string>)
        [
            change.NodeId,
            change.NodeKind.ToString(),
            change.Summary,
            change.Before?.Revision ?? string.Empty,
            change.After?.Revision ?? string.Empty
        ])
    ];

    public static IReadOnlyList<IReadOnlyList<string>> ImpactRows(TraceImpactOverlay overlay) =>
    [
        .. overlay.Impacted.Select(item => (IReadOnlyList<string>)
        [
            item.Node.Id,
            item.Node.Kind.ToString(),
            item.RootId,
            item.SuspectPath ? "yes" : string.Empty,
            item.Path.Describe()
        ])
    ];

    public static IReadOnlyList<IReadOnlyList<string>> SuspectPathRows(TraceImpactOverlay overlay) =>
    [
        .. overlay.SuspectPaths.Select(item => (IReadOnlyList<string>)
        [
            item.RootId,
            item.Node.Id,
            item.Path.Describe(),
            string.Join("; ", item.Path.Relations
                .Where(relation => relation.Status == TraceLinkStatus.Suspect)
                .Select(relation => relation.Describe()))
        ])
    ];
}

internal static class TraceImpactHtml
{
    public static string Render(string projectName, TraceImpactOverlay overlay, DateTimeOffset exportedAt)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        var html = new StringBuilder();
        html.AppendLine("<!doctype html>");
        html.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.AppendLine($"<title>{Encode(projectName)} · Change impact</title>");
        html.AppendLine("""
            <style>
            :root{color-scheme:light;--ink:#17212b;--muted:#5e6b78;--line:#d7dee5;--soft:#f4f7fa;--accent:#155eef}
            *{box-sizing:border-box}body{margin:0 auto;max-width:1400px;padding:32px;color:var(--ink);font:14px/1.55 "Segoe UI",Arial,sans-serif}
            h1{font-size:26px;margin:0 0 6px}h2{font-size:18px;margin:28px 0 10px;border-bottom:2px solid var(--accent);padding-bottom:5px}
            p{margin:7px 0}.muted,small{color:var(--muted)}
            dl{display:grid;grid-template-columns:210px 1fr;gap:5px 14px;background:var(--soft);padding:16px;border:1px solid var(--line);border-radius:6px}
            dt{font-weight:600}dd{margin:0;overflow-wrap:anywhere}table{width:100%;border-collapse:collapse;font-size:12px;margin:8px 0 16px}
            th{text-align:left;background:#eaf0f6;color:#26384a}th,td{border:1px solid var(--line);padding:6px;vertical-align:top;overflow-wrap:anywhere}
            tr:nth-child(even) td{background:#fafcfd}
            .notice{border-left:3px solid var(--accent);padding:6px 12px;color:var(--muted)}
            code{font:12px Consolas,monospace}
            @page{size:A4 landscape;margin:14mm}@media print{body{max-width:none;padding:0;font-size:11px}table{font-size:9px}h2{break-after:avoid}}
            </style></head><body>
            """);
        html.AppendLine($"<h1>{Encode(projectName)} · Change impact</h1>");
        html.AppendLine("<p class=\"notice\">Compared against a frozen baseline. The overlay only records state; nothing is scored.</p>");
        html.AppendLine("<dl>");
        foreach (var (label, value) in TraceImpactContent.Metadata(projectName, overlay, exportedAt))
        {
            html.AppendLine($"<dt>{Encode(label)}</dt><dd>{Encode(value)}</dd>");
        }

        html.AppendLine("</dl>");
        AppendTable(
            html,
            "Changes since the baseline",
            ["ID", "Kind", "Change", "Revision before", "Revision after"],
            TraceImpactContent.ChangeRows(overlay),
            "A removed item is kept as a placeholder; its links are marked as baseline only.");
        AppendTable(
            html,
            "Affected downstream closure",
            ["ID", "Kind", "Changed root", "Suspect path", "Path"],
            TraceImpactContent.ImpactRows(overlay),
            "Every item reachable from a change. Suspect paths cross a link whose upstream revision moved.");
        AppendTable(
            html,
            "Paths through suspect links",
            ["Changed root", "Affected item", "Path", "Suspect links"],
            TraceImpactContent.SuspectPathRows(overlay),
            "These paths are called out separately so a reviewer can re-confirm the links.");
        html.AppendLine("</body></html>");
        return html.ToString();
    }

    private static void AppendTable(
        StringBuilder html,
        string title,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        string hint)
    {
        html.AppendLine($"<h2>{Encode(title)}</h2>");
        html.AppendLine($"<p class=\"muted\">{Encode(hint)}</p>");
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

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
