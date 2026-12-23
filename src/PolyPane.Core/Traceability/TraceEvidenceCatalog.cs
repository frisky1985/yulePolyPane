using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed record TraceEvidenceCatalogEntry
{
    public required TraceEvidencePackage Package { get; init; }
    public required IReadOnlyList<TraceProcessAssessmentDocument> Processes { get; init; }
}

/// <summary>
/// Read-only view of the sealed packages under <c>.polypane/trace/evidence/</c>.
/// Broken or half-written directories are skipped instead of failing a scan.
/// </summary>
public static class TraceEvidenceCatalog
{
    public static async Task<IReadOnlyList<TraceEvidenceCatalogEntry>> LoadAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return [];
        }

        var directory = new TraceEvidenceStore(projectRoot).DirectoryPath;
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var entries = new List<TraceEvidenceCatalogEntry>();
        foreach (var packageDirectory in Directory.GetDirectories(directory).Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(packageDirectory).StartsWith('.'))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var entry = await TryLoadAsync(packageDirectory, cancellationToken).ConfigureAwait(false);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return [.. entries
            .OrderBy(entry => entry.Package.Manifest.CreatedAt)
            .ThenBy(entry => entry.Package.Manifest.PackageId, StringComparer.Ordinal)];
    }

    private static async Task<TraceEvidenceCatalogEntry?> TryLoadAsync(
        string packageDirectory,
        CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(packageDirectory, "manifest.json");
        var assessmentPath = Path.Combine(packageDirectory, "assessment.json");
        if (!File.Exists(manifestPath) || !File.Exists(assessmentPath))
        {
            return null;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<TraceEvidenceManifest>(
                await File.ReadAllBytesAsync(manifestPath, cancellationToken).ConfigureAwait(false),
                TraceEvidenceStore.SerializerOptions);
            var assessment = JsonSerializer.Deserialize<TraceAssessmentDocument>(
                await File.ReadAllBytesAsync(assessmentPath, cancellationToken).ConfigureAwait(false),
                TraceEvidenceStore.SerializerOptions);
            if (manifest is null || assessment is null)
            {
                return null;
            }

            var hashPath = Path.Combine(packageDirectory, "manifest.sha256");
            var manifestHash = File.Exists(hashPath)
                ? (await File.ReadAllTextAsync(hashPath, cancellationToken).ConfigureAwait(false)).Trim()
                : string.Empty;

            return new TraceEvidenceCatalogEntry
            {
                Package = new TraceEvidencePackage
                {
                    DirectoryPath = packageDirectory,
                    Manifest = manifest,
                    ManifestSha256 = manifestHash
                },
                Processes = assessment.Processes
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or JsonException)
        {
            return null;
        }
    }
}
