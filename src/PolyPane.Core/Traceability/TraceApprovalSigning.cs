using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// The minimal fact set an approval signs. Field order is the canonical order, so a record can be
/// verified byte for byte later without re-serialising it: the payload string is stored verbatim.
/// </summary>
public sealed record TraceApprovalClaim
{
    public const string CurrentSchema = "polypane.approval/1";

    [JsonPropertyName("schema")]
    public string Schema { get; init; } = CurrentSchema;

    [JsonPropertyName("documentId")]
    public required string DocumentId { get; init; }

    [JsonPropertyName("version")]
    public required string Version { get; init; }

    /// <summary>Hash of the document block as approved; a later edit makes the signature stale.</summary>
    [JsonPropertyName("contentHash")]
    public required string ContentHash { get; init; }

    /// <summary>Target lifecycle state, for example <c>Approved</c>.</summary>
    [JsonPropertyName("decision")]
    public required string Decision { get; init; }

    /// <summary>The person as declared by the signer. Not proof of identity on its own.</summary>
    [JsonPropertyName("actor")]
    public required string Actor { get; init; }

    [JsonPropertyName("at")]
    public required string At { get; init; }

    /// <summary>Identifier of the signing key: the first 16 bytes of the SPKI hash, Base64url.</summary>
    [JsonPropertyName("keyId")]
    public required string KeyId { get; init; }
}

public static class TraceApprovalClaims
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    /// <summary>The exact bytes that get signed. Never reorder or re-indent this.</summary>
    public static string Canonicalize(TraceApprovalClaim claim) => JsonSerializer.Serialize(claim, Options);

    public static TraceApprovalClaim? TryParse(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TraceApprovalClaim>(payload, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string ContentHash(string content) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
}

/// <summary>One signed approval. The payload is kept as signed, not re-generated for verification.</summary>
public sealed record TraceApprovalRecord(string Payload, string Signature);

public enum TraceSignatureStatus
{
    /// <summary>Nothing signed, yet the document claims an approved state.</summary>
    Missing,
    Verified,
    /// <summary>Signature holds, but the document content changed after it was signed.</summary>
    Stale,
    /// <summary>Signature holds, but the key is not in the trust store.</summary>
    Unverified,
    /// <summary>Signature does not verify, or the payload cannot be read.</summary>
    Invalid
}

public sealed record TraceSignatureCheck
{
    public required TraceSignatureStatus Status { get; init; }
    public string Problem { get; init; } = string.Empty;

    public static TraceSignatureCheck Of(TraceSignatureStatus status, string problem = "") =>
        new() { Status = status, Problem = problem };
}

/// <summary>
/// A local P-256 signing key. Chosen over Ed25519 because the runtime ships it: no package needed,
/// and randomised signatures do not make verification any less deterministic.
/// </summary>
public sealed class TraceSigningKey : IDisposable
{
    private readonly ECDsa _key;

    private TraceSigningKey(ECDsa key)
    {
        _key = key;
        KeyId = ComputeKeyId(key.ExportSubjectPublicKeyInfo());
    }

    public string KeyId { get; }

    public static TraceSigningKey Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static TraceSigningKey Load(string privateKeyPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPem);
        var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        return new TraceSigningKey(key);
    }

    public string ExportPrivatePem() => _key.ExportPkcs8PrivateKeyPem();

    public string ExportPublicPem() => _key.ExportSubjectPublicKeyInfoPem();

    /// <summary>Base64 DER signature over the canonical payload.</summary>
    public string Sign(string payload) =>
        Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256));

    public static string ComputeKeyId(byte[] subjectPublicKeyInfo)
    {
        var hash = SHA256.HashData(subjectPublicKeyInfo);
        return Convert.ToBase64String(hash.AsSpan(0, 16))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public void Dispose() => _key.Dispose();
}

public static class TraceApprovalVerifier
{
    /// <summary>
    /// Checks one record against the current document content and the trusted key set.
    /// Order matters: an unreadable payload is invalid before anything else is considered.
    /// </summary>
    public static TraceSignatureCheck Check(
        TraceApprovalRecord? record,
        string currentContent,
        IReadOnlyDictionary<string, string> trustedPublicKeys)
    {
        if (record is null)
        {
            return TraceSignatureCheck.Of(TraceSignatureStatus.Missing, "No signature recorded.");
        }

        var claim = TraceApprovalClaims.TryParse(record.Payload);
        if (claim is null)
        {
            return TraceSignatureCheck.Of(TraceSignatureStatus.Invalid, "The signed payload cannot be read.");
        }

        if (!trustedPublicKeys.TryGetValue(claim.KeyId, out var publicPem))
        {
            return TraceSignatureCheck.Of(
                TraceSignatureStatus.Unverified,
                $"Key {claim.KeyId[..Math.Min(8, claim.KeyId.Length)]} is not in the trust store.");
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicPem);
            var valid = key.VerifyData(
                Encoding.UTF8.GetBytes(record.Payload),
                Convert.FromBase64String(record.Signature),
                HashAlgorithmName.SHA256);
            if (!valid)
            {
                return TraceSignatureCheck.Of(
                    TraceSignatureStatus.Invalid,
                    "The signature does not match the payload.");
            }
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return TraceSignatureCheck.Of(TraceSignatureStatus.Invalid, exception.Message);
        }

        var current = TraceApprovalClaims.ContentHash(currentContent);
        return claim.ContentHash == current
            ? TraceSignatureCheck.Of(TraceSignatureStatus.Verified)
            : TraceSignatureCheck.Of(
                TraceSignatureStatus.Stale,
                "The signed content changed after approval.");
    }
}
