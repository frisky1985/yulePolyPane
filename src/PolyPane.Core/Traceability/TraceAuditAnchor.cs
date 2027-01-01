using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// A point the audit chain is pinned to. The chain alone only proves that the file is internally
/// consistent: anyone who can write it can rebuild it. Pinning a head into a signed file that is
/// committed makes a rebuild visible, because the anchor no longer matches the history it claims.
/// </summary>
public sealed record TraceAuditAnchor
{
    public const string CurrentSchema = "polypane.anchor/1";

    [JsonPropertyName("schema")]
    public string Schema { get; init; } = CurrentSchema;

    [JsonPropertyName("at")]
    public required string At { get; init; }

    [JsonPropertyName("auditCount")]
    public required long AuditCount { get; init; }

    [JsonPropertyName("auditHead")]
    public required string AuditHead { get; init; }

    /// <summary>Key that signed the anchor, when it was signed. Empty means unsigned.</summary>
    [JsonPropertyName("keyId")]
    public string KeyId { get; init; } = string.Empty;

    /// <summary>Baseline the anchor was taken with, when one existed.</summary>
    [JsonPropertyName("baselineId")]
    public string BaselineId { get; init; } = string.Empty;

    [JsonPropertyName("baselineDigest")]
    public string BaselineDigest { get; init; } = string.Empty;
}

public static class TraceAuditAnchorClaims
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static string Canonicalize(TraceAuditAnchor anchor) => JsonSerializer.Serialize(anchor, Options);

    public static TraceAuditAnchor? TryParse(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TraceAuditAnchor>(payload, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>An anchor plus its optional detached signature. Unsigned anchors are still useful.</summary>
public sealed record TraceAnchorRecord(string Payload, string Signature);

public enum TraceAnchorStatus
{
    /// <summary>No anchor exists: the chain has never been pinned.</summary>
    Missing,
    Verified,
    /// <summary>Signature absent, but the chain still matches the pinned head.</summary>
    Unsigned,
    /// <summary>Signature holds but the key is not trusted.</summary>
    Unverified,
    /// <summary>Signature does not verify.</summary>
    Invalid,
    /// <summary>The audit history no longer produces the pinned head: it was rebuilt or truncated.</summary>
    Broken
}

public sealed record TraceAnchorCheck
{
    public required TraceAnchorStatus Status { get; init; }
    public string Problem { get; init; } = string.Empty;

    /// <summary>True when the anchor names a baseline that is still the current one.</summary>
    public bool BaselineMatches { get; init; } = true;

    public static TraceAnchorCheck Of(TraceAnchorStatus status, string problem = "", bool baselineMatches = true) =>
        new() { Status = status, Problem = problem, BaselineMatches = baselineMatches };
}

public sealed class TraceAnchorStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public TraceAnchorStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        DirectoryPath = Path.Combine(ProjectRoot, ".polypane", "trace", "anchors");
    }

    public string ProjectRoot { get; }

    public string DirectoryPath { get; }

    /// <summary>Writes the anchor under a name that sorts by time, then by pinned head.</summary>
    public string Write(TraceAnchorRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var anchor = TraceAuditAnchorClaims.TryParse(record.Payload)
                     ?? throw new ArgumentException("The anchor payload cannot be read.", nameof(record));

        Directory.CreateDirectory(DirectoryPath);
        var stamp = anchor.At.Replace(':', '-').Replace('.', '-');
        var head = anchor.AuditHead[..Math.Min(8, anchor.AuditHead.Length)];
        var path = Path.Combine(DirectoryPath, $"{stamp}-{head}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, SerializerOptions) + "\n", Utf8);
        return path;
    }

    public TraceAnchorRecord? ReadLatest()
    {
        var path = LatestPath();
        if (path is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TraceAnchorRecord>(File.ReadAllText(path), SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> ListAnchors() =>
        Directory.Exists(DirectoryPath)
            ? [.. Directory.EnumerateFiles(DirectoryPath, "*.json").OrderBy(path => path, StringComparer.Ordinal)]
            : [];

    private string? LatestPath()
    {
        var anchors = ListAnchors();
        return anchors.Count == 0 ? null : anchors[^1];
    }
}

public static class TraceAuditAnchors
{
    /// <summary>
    /// Pins the current end of the audit chain. Signed when the project has a key, unsigned otherwise:
    /// an unsigned anchor still detects a rebuilt chain when the file itself is committed.
    /// </summary>
    public static async Task<TraceAnchorRecord> CaptureAsync(
        string projectRoot,
        TraceSigningKey? key,
        string baselineId = "",
        string baselineDigest = "",
        DateTimeOffset? at = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var log = new TraceAuditLog(projectRoot);
        var entries = await log.ReadAsync(int.MaxValue, cancellationToken).ConfigureAwait(false);
        var ordered = entries.OrderBy(entry => entry.Sequence).ToList();
        var anchor = new TraceAuditAnchor
        {
            At = (at ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O"),
            AuditCount = ordered.Count,
            AuditHead = ordered.Count == 0 ? string.Empty : ordered[^1].Hash,
            KeyId = key?.KeyId ?? string.Empty,
            BaselineId = baselineId,
            BaselineDigest = baselineDigest
        };
        var payload = TraceAuditAnchorClaims.Canonicalize(anchor);
        return new TraceAnchorRecord(payload, key?.Sign(payload) ?? string.Empty);
    }
}

public static class TraceAnchorVerifier
{
    /// <summary>
    /// Recomputes the chain up to the pinned sequence number. Appending afterwards is legitimate and
    /// still verifies; rewriting history is not, and surfaces as <see cref="TraceAnchorStatus.Broken"/>.
    /// </summary>
    public static TraceAnchorCheck Check(
        TraceAnchorRecord? record,
        IReadOnlyList<TraceAuditEntry> entries,
        IReadOnlyDictionary<string, string> trustedPublicKeys,
        string currentBaselineDigest = "")
    {
        if (record is null)
        {
            return TraceAnchorCheck.Of(TraceAnchorStatus.Missing, "The audit chain has never been anchored.");
        }

        var anchor = TraceAuditAnchorClaims.TryParse(record.Payload);
        if (anchor is null)
        {
            return TraceAnchorCheck.Of(TraceAnchorStatus.Invalid, "The anchor payload cannot be read.");
        }

        var baselineMatches = anchor.BaselineDigest.Length == 0 ||
                              string.Equals(anchor.BaselineDigest, currentBaselineDigest, StringComparison.Ordinal);

        var signatureStatus = CheckSignature(record, anchor, trustedPublicKeys);
        if (signatureStatus is { } failed)
        {
            return failed with { BaselineMatches = baselineMatches };
        }
        var prefix = entries.Where(entry => entry.Sequence <= anchor.AuditCount)
            .OrderBy(entry => entry.Sequence)
            .ToList();
        if (prefix.Count != anchor.AuditCount)
        {
            return TraceAnchorCheck.Of(
                TraceAnchorStatus.Broken,
                $"The anchor pins {anchor.AuditCount} entries but only {prefix.Count} are left.",
                baselineMatches);
        }

        var previous = string.Empty;
        foreach (var entry in prefix)
        {
            if (entry.PreviousHash != previous || entry.Hash != TraceAuditLog.ComputeHash(entry))
            {
                return TraceAnchorCheck.Of(
                    TraceAnchorStatus.Broken,
                    $"Entry {entry.Sequence} no longer fits the chain the anchor pinned.",
                    baselineMatches);
            }

            previous = entry.Hash;
        }

        if (!string.Equals(previous, anchor.AuditHead, StringComparison.Ordinal))
        {
            return TraceAnchorCheck.Of(
                TraceAnchorStatus.Broken,
                "The audit chain head does not match the anchored head.",
                baselineMatches);
        }

        return record.Signature.Length == 0
            ? TraceAnchorCheck.Of(TraceAnchorStatus.Unsigned, "The anchor is not signed.", baselineMatches)
            : TraceAnchorCheck.Of(TraceAnchorStatus.Verified, string.Empty, baselineMatches);
    }

    private static TraceAnchorCheck? CheckSignature(
        TraceAnchorRecord record,
        TraceAuditAnchor anchor,
        IReadOnlyDictionary<string, string> trustedPublicKeys)
    {
        if (record.Signature.Length == 0)
        {
            return null;
        }

        if (anchor.KeyId.Length == 0)
        {
            return TraceAnchorCheck.Of(
                TraceAnchorStatus.Invalid,
                "The anchor is signed but names no key.");
        }

        if (!trustedPublicKeys.TryGetValue(anchor.KeyId, out var publicPem))
        {
            return TraceAnchorCheck.Of(
                TraceAnchorStatus.Unverified,
                $"Key {anchor.KeyId[..Math.Min(8, anchor.KeyId.Length)]} is not in the trust store.");
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicPem);
            var valid = key.VerifyData(
                Encoding.UTF8.GetBytes(record.Payload),
                Convert.FromBase64String(record.Signature),
                HashAlgorithmName.SHA256);
            return valid
                ? null
                : TraceAnchorCheck.Of(TraceAnchorStatus.Invalid, "The anchor signature does not match its payload.");
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return TraceAnchorCheck.Of(TraceAnchorStatus.Invalid, exception.Message);
        }
    }
}
