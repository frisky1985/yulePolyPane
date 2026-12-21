using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public sealed record TraceEvidenceFile(string Name, string Sha256, long Length);

public sealed record TraceEvidenceManifest
{
    public required string PackageId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string SourceRevision { get; init; }
    public required string? BaselineId { get; init; }
    public required string? BaselineHash { get; init; }
    public required TraceAssessmentStatus Status { get; init; }
    public required IReadOnlyList<TraceEvidenceFile> Files { get; init; }
}

public sealed record TraceEvidencePackage
{
    public required string DirectoryPath { get; init; }
    public required TraceEvidenceManifest Manifest { get; init; }
    public required string ManifestSha256 { get; init; }
}

public sealed record TraceEvidenceVerification(bool IsValid, IReadOnlyList<string> Problems);

public sealed record TraceEvidenceFinding(
    TraceDiagnosticCode Code,
    TraceDiagnosticSeverity Severity,
    string Message,
    string? NodeId);

public sealed record TraceProcessAssessmentDocument(
    string Process,
    TraceAssessmentStatus Status,
    int NodeCount,
    int GapCount,
    int SuspectCount,
    int ErrorCount,
    IReadOnlyList<TraceEvidenceFinding> Findings);

public sealed record TraceAssessmentDocument(
    string SourceRevision,
    DateTimeOffset CreatedAt,
    TraceAssessmentStatus Status,
    int NodeCount,
    int GapCount,
    int ErrorCount,
    IReadOnlyList<TraceProcessAssessmentDocument> Processes)
{
    public static TraceAssessmentDocument From(
        TraceAssuranceReport report,
        string sourceRevision,
        DateTimeOffset createdAt) => new(
        sourceRevision,
        createdAt,
        report.Status,
        report.NodeCount,
        report.GapCount,
        report.ErrorCount,
        [.. report.Processes.Select(process => new TraceProcessAssessmentDocument(
            process.Process,
            process.Status,
            process.NodeCount,
            process.GapCount,
            process.SuspectCount,
            process.ErrorCount,
            [.. process.Findings.Select(finding => new TraceEvidenceFinding(
                finding.Code,
                finding.Severity,
                finding.Message,
                finding.NodeId))]))]);
}

/// <summary>
/// Writes immutable assessment evidence packages under
/// <c>.polypane/trace/evidence/</c>, each with hashes for snapshot, assessment
/// and manifest. Packages are moved into place atomically and never overwritten.
/// </summary>
public sealed class TraceEvidenceStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public TraceEvidenceStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        DirectoryPath = Path.Combine(Path.GetFullPath(projectRoot), ".polypane", "trace", "evidence");
    }

    public string DirectoryPath { get; }

    public async Task<TraceEvidencePackage> CreateAsync(
        TraceGraph graph,
        string sourceRevision,
        TraceBaseline? baseline,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var snapshot = TraceSnapshot.Capture(graph, sourceRevision, createdAt);
        var snapshotBytes = new UTF8Encoding(false).GetBytes(TraceSnapshotStore.Serialize(snapshot));
        var report = TraceAssurance.Assess(graph);
        var assessment = TraceAssessmentDocument.From(report, sourceRevision, createdAt);
        var assessmentBytes = JsonSerializer.SerializeToUtf8Bytes(assessment, SerializerOptions);

        var snapshotHash = TraceBaselineHasher.ComputeSha256(snapshotBytes);
        var assessmentHash = TraceBaselineHasher.ComputeSha256(assessmentBytes);
        var packageId = $"EP-{createdAt.ToUniversalTime():yyyyMMdd'T'HHmmssfff'Z'}-{snapshotHash[..8]}";

        Directory.CreateDirectory(DirectoryPath);
        var packageName = packageId;
        for (var index = 2; Directory.Exists(Path.Combine(DirectoryPath, packageName)); index++)
        {
            packageName = $"{packageId}-{index}";
        }

        var temporaryDirectory = Path.Combine(DirectoryPath, $".{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporaryDirectory);
        try
        {
            await File.WriteAllBytesAsync(
                Path.Combine(temporaryDirectory, "snapshot.json"),
                snapshotBytes,
                cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(
                Path.Combine(temporaryDirectory, "assessment.json"),
                assessmentBytes,
                cancellationToken).ConfigureAwait(false);

            var manifest = new TraceEvidenceManifest
            {
                PackageId = packageName,
                CreatedAt = createdAt,
                SourceRevision = sourceRevision,
                BaselineId = baseline?.BaselineId,
                BaselineHash = baseline?.ContentHash,
                Status = report.Status,
                Files =
                [
                    new TraceEvidenceFile("assessment.json", assessmentHash, assessmentBytes.LongLength),
                    new TraceEvidenceFile("snapshot.json", snapshotHash, snapshotBytes.LongLength)
                ]
            };
            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, SerializerOptions);
            var manifestHash = TraceBaselineHasher.ComputeSha256(manifestBytes);
            await File.WriteAllBytesAsync(
                Path.Combine(temporaryDirectory, "manifest.json"),
                manifestBytes,
                cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(
                Path.Combine(temporaryDirectory, "manifest.sha256"),
                manifestHash + "\n",
                new UTF8Encoding(false),
                cancellationToken).ConfigureAwait(false);

            var packageDirectory = Path.Combine(DirectoryPath, packageName);
            Directory.Move(temporaryDirectory, packageDirectory);
            return new TraceEvidencePackage
            {
                DirectoryPath = packageDirectory,
                Manifest = manifest,
                ManifestSha256 = manifestHash
            };
        }
        catch
        {
            TryDeleteDirectory(temporaryDirectory);
            throw;
        }
    }

    public static async Task<TraceEvidenceVerification> VerifyAsync(
        string packageDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        var problems = new List<string>();
        var manifestPath = Path.Combine(packageDirectory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return new TraceEvidenceVerification(false, ["manifest.json is missing."]);
        }

        var manifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        var manifestHash = TraceBaselineHasher.ComputeSha256(manifestBytes);
        var hashPath = Path.Combine(packageDirectory, "manifest.sha256");
        if (!File.Exists(hashPath))
        {
            problems.Add("manifest.sha256 is missing.");
        }
        else
        {
            var expected = (await File.ReadAllTextAsync(hashPath, cancellationToken).ConfigureAwait(false)).Trim();
            if (!string.Equals(expected, manifestHash, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add("manifest.json does not match manifest.sha256.");
            }
        }

        TraceEvidenceManifest? manifest = null;
        try
        {
            manifest = JsonSerializer.Deserialize<TraceEvidenceManifest>(manifestBytes, SerializerOptions);
        }
        catch (JsonException)
        {
            problems.Add("manifest.json is not valid JSON.");
        }

        if (manifest is not null)
        {
            foreach (var file in manifest.Files)
            {
                var path = Path.Combine(packageDirectory, file.Name);
                if (!File.Exists(path))
                {
                    problems.Add($"{file.Name} is missing.");
                    continue;
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                if (bytes.LongLength != file.Length)
                {
                    problems.Add($"{file.Name} changed length.");
                }

                if (!string.Equals(
                        TraceBaselineHasher.ComputeSha256(bytes),
                        file.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{file.Name} hash does not match the manifest.");
                }
            }
        }

        return new TraceEvidenceVerification(problems.Count == 0, problems);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
