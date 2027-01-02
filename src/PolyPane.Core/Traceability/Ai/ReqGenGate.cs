using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Gate rules for the requirement confirmation chain (spec FR-6.1/6.2).
///
/// A requirement can be complete, traceable and still be unverifiable as evidence when nobody
/// recorded who confirmed it. These checks only report; raising them to errors is a project decision
/// taken in <c>.polypane/trace/gate.json</c>.
/// </summary>
public static class ReqGenGate
{
    public const string MissingCode = "reqgen.missing";
    public const string StaleCode = "reqgen.stale";
    public const string RejectedCode = "reqgen.rejected";

    /// <summary>Confirmed, but nothing proves who confirmed it.</summary>
    public const string UnsignedCode = "reqgen.unsigned";

    /// <summary>Signed with a key that fails verification or is not in the trust store.</summary>
    public const string UntrustedCode = "reqgen.untrusted";

    public const string SettingsRelativePath = ".polypane/trace/gate.json";

    public static bool IsRequirementKind(TraceNodeKind kind) => kind is
        TraceNodeKind.StakeholderRequirement or
        TraceNodeKind.SystemRequirement or
        TraceNodeKind.SoftwareRequirement or
        TraceNodeKind.HardwareRequirement;

    public static async Task<IReadOnlyList<TraceGateFinding>> EvaluateAsync(
        string projectRoot,
        TraceScanResult scan,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(scan);

        var root = Path.GetFullPath(projectRoot);
        var records = await new ReqGenStore(root).ReadAllAsync(cancellationToken).ConfigureAwait(false);
        var trustedKeys = new TraceApprovalStore(root).LoadTrustedKeys();
        var severities = LoadSeverities(root);
        var findings = new List<TraceGateFinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var declaration in scan.Declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsRequirementKind(declaration.Kind))
            {
                continue;
            }

            var id = TraceIdentity.Normalize(declaration.Id);
            if (!seen.Add(id))
            {
                continue;
            }

            if (!records.TryGetValue(id, out var history) || history.Count == 0)
            {
                findings.Add(Create(
                    severities,
                    MissingCode,
                    $"{id} has no confirmation record under {ReqGenStore.FolderName}."));
                continue;
            }

            var latest = history[^1];
            if (latest.IsRejected)
            {
                findings.Add(Create(
                    severities,
                    RejectedCode,
                    $"{id} was rejected at the last recorded decision; the text on disk is not a confirmed version."));
                continue;
            }

            if (!File.Exists(declaration.Source.FilePath))
            {
                continue;
            }

            if (!string.Equals(
                    ReqGenWriter.DocumentHashOfFile(declaration.Source.FilePath),
                    latest.DocumentHash,
                    StringComparison.Ordinal))
            {
                findings.Add(Create(
                    severities,
                    StaleCode,
                    $"{id} was edited after confirmation; {latest.ConfirmedBy} confirmed a different version."));
                continue;
            }

            // The record matches the file, so the remaining question is whether anyone can prove who
            // wrote it. A stale signature is already covered by the check above; these two are not.
            var signature = ReqGenSignatureVerifier.Check(
                latest.Signature,
                latest,
                ReqGenWriter.DocumentHashOfFile(declaration.Source.FilePath),
                trustedKeys);
            if (signature.Status == TraceSignatureStatus.Missing)
            {
                findings.Add(Create(
                    severities,
                    UnsignedCode,
                    $"{id} is confirmed without a signature; anyone with write access can rewrite the " +
                    "record. Create a signing key from the DOCUMENT panel to make confirmations verifiable."));
            }
            else if (signature.Status is TraceSignatureStatus.Unverified or TraceSignatureStatus.Invalid)
            {
                findings.Add(Create(
                    severities,
                    UntrustedCode,
                    $"{id} carries a signature that cannot be trusted: {signature.Problem}"));
            }
        }

        return findings;
    }

    /// <summary>
    /// <c>{"severity": {"reqgen.missing": "error"}}</c>. Unknown codes and malformed files keep the
    /// defaults: a gate that fails to read its own configuration still has to report.
    /// </summary>
    private static Dictionary<string, bool> LoadSeverities(string root)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(root, SettingsRelativePath);
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("severity", out var severities) ||
                severities.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var entry in severities.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                result[entry.Name] = string.Equals(entry.Value.GetString(), "error", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }

        return result;
    }

    private static TraceGateFinding Create(
        IReadOnlyDictionary<string, bool> severities,
        string code,
        string message) =>
        severities.TryGetValue(code, out var isError) && isError
            ? TraceGateFinding.Error(code, message)
            : TraceGateFinding.Warning(code, message);
}
