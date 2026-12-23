namespace PolyPane.Core.Traceability;

public sealed record VModelEvidenceSummary
{
    public required string PackageId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string SourceRevision { get; init; }
    public string? BaselineId { get; init; }
    public string? BaselineHash { get; init; }
    public required TraceAssessmentStatus Status { get; init; }
    public required IReadOnlyList<string> Processes { get; init; }
    public required int FileCount { get; init; }
    public IReadOnlyList<TraceEvidenceFile> Files { get; init; } = [];

    public static VModelEvidenceSummary FromCatalogEntry(TraceEvidenceCatalogEntry entry) => new()
    {
        PackageId = entry.Package.Manifest.PackageId,
        CreatedAt = entry.Package.Manifest.CreatedAt,
        SourceRevision = entry.Package.Manifest.SourceRevision,
        BaselineId = entry.Package.Manifest.BaselineId,
        BaselineHash = entry.Package.Manifest.BaselineHash,
        Status = entry.Package.Manifest.Status,
        FileCount = entry.Package.Manifest.Files.Count,
        Files = entry.Package.Manifest.Files,
        Processes = [.. entry.Processes
            .Where(process => process.NodeCount > 0 && VModelStations.Contains(process.Process))
            .Select(process => process.Process)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(VModelStations.VOrderOf)]
    };
}

/// <summary>
/// Maps evidence packages onto V stations. A package contributes a chip to the
/// first station it covers and a shared marker to the rest, so a package that
/// assesses every process does not repeat itself eleven times.
/// </summary>
public sealed record VModelStationEvidence
{
    public required string Process { get; init; }
    public required IReadOnlyList<string> PackageIds { get; init; }
    public string? PackageId => PackageIds.Count > 0 ? PackageIds[0] : null;
    public string? BaselineId { get; init; }
    public required int SharedCount { get; init; }
    public bool HasEvidence => PackageIds.Count > 0;
}

public static class VModelEvidenceMap
{
    public static IReadOnlyDictionary<string, VModelStationEvidence> Build(
        IReadOnlyList<VModelEvidenceSummary> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);

        var ordered = packages
            .OrderByDescending(package => package.CreatedAt)
            .ThenBy(package => package.PackageId, StringComparer.Ordinal)
            .ToList();

        var result = new Dictionary<string, VModelStationEvidence>(StringComparer.Ordinal);
        foreach (var station in VModelStations.All)
        {
            var covering = ordered
                .Where(package => package.Processes.Contains(station.Process, StringComparer.Ordinal))
                .ToList();
            var newest = covering.FirstOrDefault();
            var isPrimary = newest is not null &&
                            newest.Processes
                                .OrderBy(VModelStations.VOrderOf)
                                .FirstOrDefault() == station.Process;
            result[station.Process] = new VModelStationEvidence
            {
                Process = station.Process,
                PackageIds = [.. covering.Select(package => package.PackageId)],
                BaselineId = covering
                    .Select(package => package.BaselineId)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
                SharedCount = isPrimary ? newest!.Processes.Count - 1 : 0
            };
        }

        return result;
    }
}

public sealed record VModelMatrixCell(string PackageId, bool IsCovered);

public sealed record VModelMatrixRow(
    string Process,
    string Title,
    TraceAssessmentStatus Status,
    int NodeCount,
    string? BaselineId,
    int GapCount,
    IReadOnlyList<VModelMatrixCell> Cells);

public static class VModelMatrix
{
    public static IReadOnlyList<VModelMatrixRow> Build(
        IReadOnlyList<TraceProcessAssessment> assessments,
        IReadOnlyList<VModelEvidenceSummary> packages)
    {
        ArgumentNullException.ThrowIfNull(assessments);
        ArgumentNullException.ThrowIfNull(packages);

        var byProcess = assessments
            .GroupBy(assessment => assessment.Process, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var rows = new List<VModelMatrixRow>(VModelStations.All.Count);
        foreach (var station in VModelStations.All)
        {
            byProcess.TryGetValue(station.Process, out var assessment);
            var covering = packages
                .Where(package => package.Processes.Contains(station.Process, StringComparer.Ordinal))
                .OrderByDescending(package => package.CreatedAt)
                .ToList();
            rows.Add(new VModelMatrixRow(
                station.Process,
                station.Title,
                assessment?.Status ?? TraceAssessmentStatus.NotStarted,
                assessment?.NodeCount ?? 0,
                covering.Select(package => package.BaselineId)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
                assessment?.GapCount ?? 0,
                [.. packages.Select(package => new VModelMatrixCell(
                    package.PackageId,
                    covering.Any(cover => cover.PackageId == package.PackageId)))]));
        }

        return rows;
    }
}
