using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record TraceDiffExportFile(
    TraceExportFormat Format,
    string Name,
    string Sha256);

public sealed record TraceBaselineDiffManifest
{
    public required string LeftId { get; init; }
    public required string LeftContentHash { get; init; }
    public required string LeftGraphDigest { get; init; }
    public required string LeftRevision { get; init; }
    public required DateTimeOffset LeftFrozenAt { get; init; }
    public required string RightId { get; init; }
    public required string RightContentHash { get; init; }
    public required string RightGraphDigest { get; init; }
    public required string RightRevision { get; init; }
    public required DateTimeOffset RightFrozenAt { get; init; }
    public required DateTimeOffset ExportedAt { get; init; }
    public required int AddedCount { get; init; }
    public required int RemovedCount { get; init; }
    public required int ChangedCount { get; init; }
    public required int LinkAddedCount { get; init; }
    public required int LinkRemovedCount { get; init; }
    public required int DocumentChangedCount { get; init; }
    public required IReadOnlyList<TraceDiffExportFile> Files { get; init; }
}

public sealed record TraceBaselineDiffExportResult(
    string DirectoryPath,
    string LeftId,
    string RightId,
    string ManifestPath,
    IReadOnlyList<TraceDiffExportFile> Files);

/// <summary>
/// Writes a baseline-to-baseline comparison as a standalone attachment. Both
/// baseline ids and content hashes are recorded so a reader can re-derive the diff.
/// </summary>
public sealed class TraceBaselineDiffExporter
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _projectRoot;

    public TraceBaselineDiffExporter(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public string ExportsRoot => Path.Combine(_projectRoot, "exports", "diff");

    public async Task<TraceBaselineDiffExportResult> ExportAsync(
        TraceBaselineDiff diff,
        IEnumerable<TraceExportFormat> formats,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(formats);

        var selected = formats.Distinct().ToList();
        if (selected.Any(format => format is not (TraceExportFormat.Html or TraceExportFormat.Pdf)))
        {
            throw new ArgumentException("The baseline diff attachment supports HTML and PDF only.", nameof(formats));
        }

        if (selected.Count == 0)
        {
            throw new ArgumentException("Select at least one export format.", nameof(formats));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var projectName = new DirectoryInfo(_projectRoot).Name;
        Directory.CreateDirectory(ExportsRoot);
        var packageName = CreatePackageName(diff.LeftId, diff.RightId, exportedAt);
        var destination = Path.Combine(ExportsRoot, packageName);
        for (var suffix = 2; Directory.Exists(destination); suffix++)
        {
            destination = Path.Combine(ExportsRoot, $"{packageName}-{suffix}");
        }

        var temporary = Path.Combine(ExportsRoot, $".{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            var files = new List<TraceDiffExportFile>();
            foreach (var format in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = $"diff.{format.ToString().ToLowerInvariant()}";
                var path = Path.Combine(temporary, name);
                if (format == TraceExportFormat.Html)
                {
                    await File.WriteAllTextAsync(
                        path,
                        TraceBaselineDiffHtml.Render(projectName, diff, exportedAt),
                        Utf8,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    TraceBaselineDiffPdf.Write(path, projectName, diff, exportedAt);
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                files.Add(new TraceDiffExportFile(
                    format,
                    name,
                    TraceBaselineHasher.ComputeSha256(bytes)));
            }

            var manifest = new TraceBaselineDiffManifest
            {
                LeftId = diff.LeftId,
                LeftContentHash = diff.LeftContentHash,
                LeftGraphDigest = diff.LeftGraphDigest,
                LeftRevision = diff.LeftRevision,
                LeftFrozenAt = diff.LeftFrozenAt,
                RightId = diff.RightId,
                RightContentHash = diff.RightContentHash,
                RightGraphDigest = diff.RightGraphDigest,
                RightRevision = diff.RightRevision,
                RightFrozenAt = diff.RightFrozenAt,
                ExportedAt = exportedAt,
                AddedCount = diff.AddedCount,
                RemovedCount = diff.RemovedCount,
                ChangedCount = diff.ChangedCount,
                LinkAddedCount = diff.LinkAddedCount,
                LinkRemovedCount = diff.LinkRemovedCount,
                DocumentChangedCount = diff.DocumentChangedCount,
                Files = files
            };
            var manifestPath = Path.Combine(temporary, "manifest.json");
            await File.WriteAllTextAsync(
                manifestPath,
                JsonSerializer.Serialize(manifest, ManifestOptions),
                Utf8,
                cancellationToken).ConfigureAwait(false);

            Directory.Move(temporary, destination);
            return new TraceBaselineDiffExportResult(
                destination,
                diff.LeftId,
                diff.RightId,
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

    private static string CreatePackageName(string leftId, string rightId, DateTimeOffset exportedAt)
    {
        var left = Safe(leftId);
        var right = Safe(rightId);
        return $"diff-{left}-to-{right}-{exportedAt.ToUniversalTime():yyyyMMdd-HHmmss}";
    }

    private static string Safe(string value) =>
        string.Concat(value.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-'));
}

internal static class TraceBaselineDiffContent
{
    public static IReadOnlyList<(string Label, string Value)> Metadata(
        string projectName,
        TraceBaselineDiff diff,
        DateTimeOffset exportedAt) =>
    [
        ("Project", projectName),
        ("From baseline", diff.LeftId),
        ("From content hash", diff.LeftContentHash),
        ("From graph digest", diff.LeftGraphDigest),
        ("From revision", diff.LeftRevision),
        ("From frozen (UTC)", diff.LeftFrozenAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("To baseline", diff.RightId),
        ("To content hash", diff.RightContentHash),
        ("To graph digest", diff.RightGraphDigest),
        ("To revision", diff.RightRevision),
        ("To frozen (UTC)", diff.RightFrozenAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("Compared (UTC)", exportedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")),
        ("Items", $"{diff.AddedCount} added · {diff.RemovedCount} removed · {diff.ChangedCount} changed"),
        ("Links", $"{diff.LinkAddedCount} added · {diff.LinkRemovedCount} removed"),
        ("Documents", $"{diff.DocumentChangedCount} changed"),
        ("Source", "Two frozen baselines; the workspace is not read")
    ];

    public static IReadOnlyList<IReadOnlyList<string>> ItemRows(TraceBaselineDiff diff) =>
    [
        .. diff.ChangedNodes.Select(node => (IReadOnlyList<string>)
        [
            node.Id,
            node.Kind.ToString(),
            StateLabel(node.State),
            node.Left?.Revision ?? string.Empty,
            node.Right?.Revision ?? string.Empty
        ])
    ];

    public static IReadOnlyList<IReadOnlyList<string>> LinkRows(TraceBaselineDiff diff) =>
    [
        .. diff.ChangedRelations.Select(relation => (IReadOnlyList<string>)
        [
            relation.Relation.From,
            relation.Relation.Kind.ToDeclarationName(),
            relation.Relation.To,
            StateLabel(relation.State)
        ])
    ];

    public static IReadOnlyList<IReadOnlyList<string>> DocumentRows(TraceBaselineDiff diff) =>
    [
        .. diff.Documents
            .Where(document => document.State != TraceDiffState.Unchanged)
            .Select(document => (IReadOnlyList<string>)
            [
                document.RelativePath,
                document.Title,
                StateLabel(document.State),
                document.LeftSha256,
                document.RightSha256
            ])
    ];

    public static string StateLabel(TraceDiffState state) => state switch
    {
        TraceDiffState.Added => "added",
        TraceDiffState.Removed => "removed",
        TraceDiffState.Changed => "changed",
        _ => "unchanged"
    };
}

internal static class TraceBaselineDiffHtml
{
    public static string Render(string projectName, TraceBaselineDiff diff, DateTimeOffset exportedAt)
    {
        ArgumentNullException.ThrowIfNull(diff);
        var html = new StringBuilder();
        html.AppendLine("<!doctype html>");
        html.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.AppendLine($"<title>{Encode(projectName)} · Baseline diff</title>");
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
        html.AppendLine($"<h1>{Encode(projectName)} · Baseline diff</h1>");
        html.AppendLine("<p class=\"notice\">Two frozen baselines compared by stable identity. Only state and revisions are recorded.</p>");
        html.AppendLine("<dl>");
        foreach (var (label, value) in TraceBaselineDiffContent.Metadata(projectName, diff, exportedAt))
        {
            html.AppendLine($"<dt>{Encode(label)}</dt><dd>{Encode(value)}</dd>");
        }

        html.AppendLine("</dl>");
        AppendTable(
            html,
            "Items",
            ["ID", "Kind", "Change", "Revision in from", "Revision in to"],
            TraceBaselineDiffContent.ItemRows(diff),
            "Removed items only exist in the from-baseline; added items only in the to-baseline.");
        AppendTable(
            html,
            "Links",
            ["From", "Type", "To", "Change"],
            TraceBaselineDiffContent.LinkRows(diff),
            "Links are matched by from, type and to; status changes are not part of a baseline diff.");
        AppendTable(
            html,
            "Source documents",
            ["Path", "Title", "Change", "SHA-256 in from", "SHA-256 in to"],
            TraceBaselineDiffContent.DocumentRows(diff),
            "Document hashes come from the frozen source snapshots.");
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
