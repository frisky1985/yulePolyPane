using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

/// <summary>
/// The facts one requirement confirmation signs. Field order is the canonical order, and the payload
/// is stored verbatim, so a later check never has to re-serialise it.
///
/// The point of signing is narrow and worth stating: without it, <c>confirmedBy</c> is a string that
/// anyone who can edit the record can rewrite together with the hash it refers to. A signature is the
/// only part of the record a forger cannot recompute.
/// </summary>
public sealed record ReqGenConfirmClaim
{
    public const string CurrentSchema = "polypane.reqgen-claim/1";

    [JsonPropertyName("schema")]
    public string Schema { get; init; } = CurrentSchema;

    [JsonPropertyName("requirementId")]
    public required string RequirementId { get; init; }

    /// <summary><c>accepted</c>, <c>edited</c> or <c>rejected</c>.</summary>
    [JsonPropertyName("decision")]
    public required string Decision { get; init; }

    /// <summary>Hash of the slots the reviewer approved; any wording change makes it differ.</summary>
    [JsonPropertyName("contentHash")]
    public required string ContentHash { get; init; }

    /// <summary>Hash of the prose on disk; empty for a rejection, which writes nothing.</summary>
    [JsonPropertyName("documentHash")]
    public required string DocumentHash { get; init; }

    /// <summary>The person as declared by the signer. Not proof of identity on its own.</summary>
    [JsonPropertyName("actor")]
    public required string Actor { get; init; }

    [JsonPropertyName("at")]
    public required string At { get; init; }

    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("templateVersion")]
    public required string TemplateVersion { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    /// <summary>Identifier of the signing key: the first 16 bytes of the SPKI hash, Base64url.</summary>
    [JsonPropertyName("keyId")]
    public required string KeyId { get; init; }
}

public static class ReqGenConfirmClaims
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    /// <summary>The exact bytes that get signed. Never reorder or re-indent this.</summary>
    public static string Canonicalize(ReqGenConfirmClaim claim) => JsonSerializer.Serialize(claim, Options);

    public static ReqGenConfirmClaim? TryParse(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ReqGenConfirmClaim>(payload, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>One signed confirmation. The payload is kept as signed, not regenerated for verification.</summary>
public sealed record ReqGenSignature(string Payload, string Signature);

public static class ReqGenSignatureVerifier
{
    /// <summary>
    /// Signs the record as it will be stored. Rejections sign an empty <c>documentHash</c> because
    /// nothing reaches disk; the decision itself is still covered.
    /// </summary>
    public static ReqGenSignature Sign(TraceSigningKey key, ReqGenRecord record)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        var last = record.Decisions.Count > 0 ? record.Decisions[^1] : null;
        var claim = new ReqGenConfirmClaim
        {
            RequirementId = TraceIdentity.Normalize(record.RequirementId),
            Decision = record.LatestDecision,
            ContentHash = record.ContentHash,
            DocumentHash = record.IsRejected ? string.Empty : record.DocumentHash,
            Actor = record.ConfirmedBy.Length > 0 ? record.ConfirmedBy : last?.By ?? string.Empty,
            At = record.ConfirmedAt.Length > 0 ? record.ConfirmedAt : last?.At ?? string.Empty,
            SessionId = record.SessionId,
            Model = record.Model,
            TemplateVersion = record.TemplateVersion,
            Turn = last?.Turn ?? record.Turns,
            KeyId = key.KeyId
        };
        var payload = ReqGenConfirmClaims.Canonicalize(claim);
        return new ReqGenSignature(payload, key.Sign(payload));
    }

    /// <summary>
    /// Checks one record against the current content on disk and the trusted key set. Order matters:
    /// an unreadable payload or a payload that belongs to another record is invalid before anything
    /// else is considered, because either one means the evidence was assembled, not signed.
    /// </summary>
    public static TraceSignatureCheck Check(
        ReqGenSignature? signature,
        ReqGenRecord record,
        string currentDocumentHash,
        IReadOnlyDictionary<string, string> trustedPublicKeys)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(trustedPublicKeys);

        if (signature is null || signature.Payload.Length == 0 || signature.Signature.Length == 0)
        {
            return TraceSignatureCheck.Of(TraceSignatureStatus.Missing, "No signature recorded.");
        }

        var claim = ReqGenConfirmClaims.TryParse(signature.Payload);
        if (claim is null)
        {
            return TraceSignatureCheck.Of(TraceSignatureStatus.Invalid, "The signed payload cannot be read.");
        }

        if (!TraceIdentity.IsSameId(claim.RequirementId, record.RequirementId) ||
            !string.Equals(claim.ContentHash, record.ContentHash, StringComparison.Ordinal) ||
            !string.Equals(claim.Decision, record.LatestDecision, StringComparison.Ordinal))
        {
            return TraceSignatureCheck.Of(
                TraceSignatureStatus.Invalid,
                "The signed payload does not describe this confirmation.");
        }

        // The gate compares the record's document hash with the file, so a forger who edits both must
        // not be able to keep the signature: the signed hash and the recorded one have to be the same.
        if (!string.Equals(
                claim.DocumentHash,
                record.IsRejected ? string.Empty : record.DocumentHash,
                StringComparison.Ordinal))
        {
            return TraceSignatureCheck.Of(
                TraceSignatureStatus.Invalid,
                "The signed document hash does not match the record.");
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
                Encoding.UTF8.GetBytes(signature.Payload),
                Convert.FromBase64String(signature.Signature),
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

        // A rejection wrote nothing, so there is no content to compare it with; forcing a comparison
        // would report every rejection as stale and train reviewers to ignore the flag.
        if (record.IsRejected)
        {
            return TraceSignatureCheck.Of(TraceSignatureStatus.Verified);
        }

        return string.Equals(claim.DocumentHash, currentDocumentHash, StringComparison.Ordinal)
            ? TraceSignatureCheck.Of(TraceSignatureStatus.Verified)
            : TraceSignatureCheck.Of(
                TraceSignatureStatus.Stale,
                "The signed content changed after confirmation.");
    }

    /// <summary>The short, stable name the exports carry instead of a sentence.</summary>
    public static string Label(TraceSignatureStatus status) => status switch
    {
        TraceSignatureStatus.Verified => "verified",
        TraceSignatureStatus.Stale => "stale",
        TraceSignatureStatus.Unverified => "unverified",
        TraceSignatureStatus.Invalid => "invalid",
        _ => "missing"
    };
}

/// <summary>What one requirement's confirmation record proves right now.</summary>
public sealed record ReqGenRecordCheckResult
{
    public required string RequirementId { get; init; }
    public required TraceSignatureStatus Status { get; init; }

    /// <summary>Why the status is what it is; empty for <see cref="TraceSignatureStatus.Verified"/>.</summary>
    public string Problem { get; init; } = string.Empty;

    /// <summary>One sentence for the UI, phrased so an unsigned record never reads as signed.</summary>
    public string Detail { get; init; } = string.Empty;

    public string Actor { get; init; } = string.Empty;
    public string At { get; init; } = string.Empty;
    public string KeyId { get; init; } = string.Empty;
    public bool HasRecord { get; init; }

    /// <summary>
    /// The record this verdict came from, relative to the project root. An auditor needs to know which
    /// file was read before the verdict means anything.
    /// </summary>
    public string RecordPath { get; init; } = string.Empty;

    /// <summary>Snapshot of the confirmed text, when one was kept; empty for older records.</summary>
    public string SnapshotPath { get; init; } = string.Empty;
}

/// <summary>
/// The offline check an auditor runs on a clone: read the record, re-verify the signature against the
/// committed trust store, and compare the signed document hash with the bytes on disk.
/// </summary>
public static class ReqGenRecordCheck
{
    /// <summary>Checks several requirements in one pass; the order of the input is kept.</summary>
    public static async Task<IReadOnlyList<ReqGenRecordCheckResult>> VerifyManyAsync(
        string projectRoot,
        IEnumerable<string> requirementIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requirementIds);
        var results = new List<ReqGenRecordCheckResult>();
        foreach (var id in requirementIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            results.Add(await VerifyAsync(projectRoot, id, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    public static async Task<ReqGenRecordCheckResult> VerifyAsync(
        string projectRoot,
        string requirementId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);
        var id = TraceIdentity.Normalize(requirementId);

        var store = new ReqGenStore(root);
        var latest = await store.ReadLatestAsync(id, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new ReqGenRecordCheckResult
            {
                RequirementId = id,
                Status = TraceSignatureStatus.Missing,
                Problem = "No confirmation record exists.",
                Detail = "No confirmation record was found for this requirement"
            };
        }

        var path = PathOf(root, latest);
        var current = File.Exists(path)
            ? ReqGenWriter.DocumentHashOfFile(path)
            : latest.DocumentHash;
        var approvals = new TraceApprovalStore(root);
        var check = ReqGenSignatureVerifier.Check(
            latest.Signature,
            latest,
            current,
            approvals.LoadTrustedKeys());

        var claim = latest.Signature is null ? null : ReqGenConfirmClaims.TryParse(latest.Signature.Payload);
        return new ReqGenRecordCheckResult
        {
            RequirementId = id,
            Status = check.Status,
            Problem = check.Problem,
            Detail = Describe(check, approvals, claim),
            Actor = claim?.Actor ?? latest.ConfirmedBy,
            At = claim?.At ?? latest.ConfirmedAt,
            KeyId = claim?.KeyId ?? string.Empty,
            HasRecord = true,
            RecordPath = store.RelativePathOf(id),
            SnapshotPath = ReqGenSnapshots.Read(root, id, latest.DocumentHash) is null
                ? string.Empty
                : ReqGenSnapshots.RelativePathOf(root, id, latest.DocumentHash)
        };
    }

    /// <summary>
    /// What changed in the text since it was confirmed. Null when the record predates snapshots, in
    /// which case the only honest statement is the hash comparison the gate already makes.
    /// </summary>
    public static async Task<TraceDocumentDiffResult?> DiffAsync(
        string projectRoot,
        string requirementId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);
        var id = TraceIdentity.Normalize(requirementId);
        var latest = await new ReqGenStore(root).ReadLatestAsync(id, cancellationToken).ConfigureAwait(false);
        if (latest is null || latest.DocumentHash.Length == 0 || latest.IsRejected)
        {
            return null;
        }

        var path = PathOf(root, latest);
        var current = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        return ReqGenSnapshots.Compare(root, id, latest.DocumentHash, current);
    }

    private static ReqGenRecordCheckResult Result(
        string id,
        TraceSignatureStatus status,
        string problem,
        string detail) =>
        new()
        {
            RequirementId = id,
            Status = status,
            Problem = problem,
            Detail = detail
        };

    private static string Describe(
        TraceSignatureCheck check,
        TraceApprovalStore approvals,
        ReqGenConfirmClaim? claim)
    {
        switch (check.Status)
        {
            case TraceSignatureStatus.Verified:
                var name = claim is null
                    ? string.Empty
                    : approvals.TrustedKeyName(claim.KeyId) ?? claim.Actor;
                var shortKey = claim is null ? string.Empty : claim.KeyId[..Math.Min(8, claim.KeyId.Length)];
                return $"Signed by {name} ({shortKey}) · {claim?.At}";
            case TraceSignatureStatus.Stale:
                return "Confirmed content changed after the confirmation";
            case TraceSignatureStatus.Unverified:
                return "Signed by a key that is not in the trust store";
            case TraceSignatureStatus.Invalid:
                return $"Signature does not verify: {check.Problem}";
            default:
                return "Confirmation is declared, not signed";
        }
    }

    private static string PathOf(string root, ReqGenRecord record)
    {
        try
        {
            return new ReqGenWriter(root).PathOf(new ReqGenSlots
            {
                Id = record.RequirementId,
                Process = record.Process
            });
        }
        catch (ArgumentException)
        {
            // A record with an unusable process cannot point at a file; an empty path makes the
            // comparison fall back to the recorded hash instead of inventing one.
            return string.Empty;
        }
    }
}
