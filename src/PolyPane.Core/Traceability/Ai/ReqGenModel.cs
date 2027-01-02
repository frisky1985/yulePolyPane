using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// The slots a requirement has to fill before anyone may confirm it. A model — or a person, when no
/// model is configured — only ever fills slots. Nothing reaches disk until a decision record exists.
/// </summary>
public sealed record ReqGenSlots
{
    public required string Id { get; init; }
    public TraceNodeKind Kind { get; init; } = TraceNodeKind.SystemRequirement;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    /// <summary>Verifiable statements; at least one is required.</summary>
    public IReadOnlyList<string> Acceptance { get; init; } = [];

    /// <summary>One of <see cref="TraceAttributeNames.VerificationValues"/>.</summary>
    public string Verification { get; init; } = string.Empty;

    /// <summary>ASPICE process the requirement belongs to, e.g. <c>SYS.2</c>.</summary>
    public string Process { get; init; } = string.Empty;

    public string Owner { get; init; } = string.Empty;

    /// <summary>Parent items. Only identifiers that already exist are accepted; a model may suggest them.</summary>
    public IReadOnlyList<string> Links { get; init; } = [];

    public string Rationale { get; init; } = string.Empty;

    [JsonIgnore]
    public IReadOnlyList<string> AcceptanceLines => [.. Acceptance
        .Select(line => line?.Trim() ?? string.Empty)
        .Where(line => line.Length > 0)];
}

/// <summary>One reason a candidate requirement cannot be confirmed, or cannot be confirmed quietly.</summary>
public sealed record ReqGenProblem(string Field, string Message, bool IsBlocking);

/// <summary>
/// Slot checks that run before a confirmation is recorded. Blocking problems stop the confirmation;
/// non-blocking ones are shown to the reviewer — an unverifiable acceptance criterion is a warning,
/// never a silent pass (spec FR-2.1).
/// </summary>
public static class ReqGenValidator
{
    public const int MinimumAcceptanceLength = 8;

    private static readonly Regex IdPattern = new(
        "^[A-Za-z][A-Za-z0-9]*(?:-[A-Za-z0-9]+)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] JudgmentMarkers =
    [
        "=", ">", "<", "≥", "≤", "±", "%",
        "等于", "大于", "小于", "不超过", "不低于", "不少于", "至少", "至多", "不得", "仅",
        "shall", "must", "at least", "no more than", "within", "equals", "rejects", "returns"
    ];

    /// <summary>
    /// Required slot names that are still blank. The dialogue engine asks for these and nothing else;
    /// the confirmation panel refuses to start while the list is not empty.
    /// </summary>
    public static IReadOnlyList<string> MissingRequired(ReqGenSlots slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var missing = new List<string>();
        if (!IsValidId(slots.Id))
        {
            missing.Add("id");
        }

        if (slots.Title.Trim().Length == 0)
        {
            missing.Add("title");
        }

        if (slots.Description.Trim().Length == 0)
        {
            missing.Add("description");
        }

        if (slots.AcceptanceLines.Count == 0)
        {
            missing.Add("acceptance");
        }

        if (slots.Verification.Trim().Length == 0)
        {
            missing.Add("verification");
        }

        if (slots.Process.Trim().Length == 0)
        {
            missing.Add("process");
        }

        if (slots.Owner.Trim().Length == 0)
        {
            missing.Add("owner");
        }

        return missing;
    }

    /// <param name="existingIds">Identifiers already used in the project.</param>
    /// <param name="allowExistingId">
    /// The identifier of the record being re-confirmed; it is allowed to collide with itself.
    /// </param>
    public static IReadOnlyList<ReqGenProblem> Validate(
        ReqGenSlots slots,
        IEnumerable<string>? existingIds = null,
        string? allowExistingId = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var problems = new List<ReqGenProblem>();

        if (!IsValidId(slots.Id))
        {
            problems.Add(Blocking("id", "An identifier such as SYS-REQ-0042 is required."));
        }
        else if (existingIds is not null &&
                 !TraceIdentity.IsSameId(slots.Id, allowExistingId) &&
                 existingIds.Any(existing => TraceIdentity.IsSameId(existing, slots.Id)))
        {
            problems.Add(Blocking("id", $"'{TraceIdentity.Normalize(slots.Id)}' is already used in this project."));
        }

        if (!Enum.IsDefined(slots.Kind))
        {
            problems.Add(Blocking("kind", "Select a valid item kind."));
        }

        if (slots.Title.Trim().Length == 0)
        {
            problems.Add(Blocking("title", "A one-line title is required."));
        }

        if (slots.Description.Trim().Length == 0)
        {
            problems.Add(Blocking("description", "The requirement text is required."));
        }

        var acceptance = slots.AcceptanceLines;
        if (acceptance.Count == 0)
        {
            problems.Add(Blocking("acceptance", "At least one acceptance criterion is required."));
        }
        else
        {
            for (var index = 0; index < acceptance.Count; index++)
            {
                if (!IsJudgeable(acceptance[index]))
                {
                    problems.Add(new ReqGenProblem(
                        "acceptance",
                        $"Acceptance criterion {index + 1} has no observable outcome; add a measurable condition.",
                        false));
                }
            }
        }

        if (!TraceAttributeNames.IsKnownValue(TraceAttributeNames.Verification, slots.Verification))
        {
            problems.Add(Blocking(
                "verification",
                $"Verification must be one of {string.Join(", ", TraceAttributeNames.VerificationValues)}."));
        }

        if (!TraceProcessValues.IsKnown(slots.Process.Trim()))
        {
            problems.Add(Blocking(
                "process",
                $"Process must be one of {string.Join(", ", TraceProcessValues.All)}."));
        }
        else if (Enum.IsDefined(slots.Kind) &&
                 TraceProcessRules.Find(TraceProcessValues.Canonicalize(slots.Process.Trim()), slots.Kind) is null)
        {
            problems.Add(Blocking(
                "process",
                $"'{slots.Kind}' is not assessed under {TraceProcessValues.Canonicalize(slots.Process.Trim())}."));
        }

        if (slots.Owner.Trim().Length == 0)
        {
            problems.Add(Blocking("owner", "An accountable owner is required."));
        }

        var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in slots.Links)
        {
            var target = TraceIdentity.Normalize(link);
            if (!IsValidId(target))
            {
                problems.Add(Blocking("links", $"'{link}' is not a usable identifier."));
                continue;
            }

            if (!seenLinks.Add(target))
            {
                continue;
            }

            if (existingIds is not null && !existingIds.Any(existing => TraceIdentity.IsSameId(existing, target)))
            {
                problems.Add(Blocking("links", $"'{target}' does not exist in this project; links are never guessed."));
            }
        }

        return problems;
    }

    /// <summary>A judgement is only testable when it names a measurable outcome or a comparison.</summary>
    public static bool IsJudgeable(string criterion)
    {
        var text = criterion?.Trim() ?? string.Empty;
        if (text.Length < MinimumAcceptanceLength)
        {
            return false;
        }

        if (text.Any(char.IsDigit))
        {
            return true;
        }

        return JudgmentMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Letters, digits and single dashes; the shape the scanner and the file names both need.</summary>
    public static bool IsValidId(string? id) => IdPattern.IsMatch(TraceIdentity.Normalize(id));

    private static ReqGenProblem Blocking(string field, string message) => new(field, message, true);
}

/// <summary>What the reviewer decided about one candidate.</summary>
public enum ReqGenDecisionKind
{
    Accept,
    Edit,
    Reject
}

public static class ReqGenDecisionKinds
{
    public static string ToDecisionName(this ReqGenDecisionKind kind) => kind switch
    {
        ReqGenDecisionKind.Accept => ReqGenDecisionNames.Accepted,
        ReqGenDecisionKind.Edit => ReqGenDecisionNames.Edited,
        ReqGenDecisionKind.Reject => ReqGenDecisionNames.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public static class ReqGenDecisionNames
{
    public const string Accepted = "accepted";
    public const string Edited = "edited";
    public const string Rejected = "rejected";
}

/// <summary>One decision in the audit trail of a requirement; records are append-only.</summary>
public sealed record ReqGenDecision
{
    public required int Turn { get; init; }
    public required string Decision { get; init; }
    public required string ContentHash { get; init; }
    public required string By { get; init; }
    public required string At { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public static class ReqGenSchema
{
    public const string Current = "polypane.reqgen/1";
}

/// <summary>
/// The evidence for one requirement: which model and prompt template proposed it, who confirmed it,
/// which hash they saw, and what is on disk now. Stored next to the requirement so a reviewer can
/// check the chain from a clone alone (spec §5.2).
/// </summary>
public sealed record ReqGenRecord
{
    public string Schema { get; init; } = ReqGenSchema.Current;
    public required string RequirementId { get; init; }
    public string Process { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;

    /// <summary>Model identifier, or <c>manual</c> when a person filled the slots without a model.</summary>
    public string Model { get; init; } = "manual";

    public string TemplateVersion { get; init; } = string.Empty;
    public int Turns { get; init; }

    /// <summary><c>ai</c> or <c>manual</c>.</summary>
    public string GeneratedBy { get; init; } = "manual";

    public IReadOnlyList<ReqGenDecision> Decisions { get; init; } = [];
    public string ConfirmedBy { get; init; } = string.Empty;
    public string ConfirmedAt { get; init; } = string.Empty;

    /// <summary>Hash of the requirement content the reviewer approved.</summary>
    public string ContentHash { get; init; } = string.Empty;

    /// <summary>
    /// Hash of the requirement as the reviewer saw it: prose plus the <c>polypane</c> item block, with
    /// the <c>polypane-doc</c> lifecycle block left out (spec FR-4.2). Approving the document must not
    /// invalidate the confirmation.
    /// </summary>
    public string DocumentHash { get; init; } = string.Empty;

    /// <summary>Hash of the whole file, used only to refuse overwriting an unseen change.</summary>
    public string DocumentFileHash { get; init; } = string.Empty;

    public IReadOnlyList<string> Links { get; init; } = [];

    /// <summary>
    /// Signature over the confirmation claim. Absent in projects without a local key, and omitted from
    /// JSON in that case, so a record written before signing existed stays byte-identical.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReqGenSignature? Signature { get; init; }

    [JsonIgnore]
    public string LatestDecision => Decisions.Count == 0 ? string.Empty : Decisions[^1].Decision;

    [JsonIgnore]
    public bool IsRejected =>
        string.Equals(LatestDecision, ReqGenDecisionNames.Rejected, StringComparison.Ordinal);

    [JsonIgnore]
    public bool IsConfirmed =>
        ConfirmedBy.Length > 0 &&
        (string.Equals(LatestDecision, ReqGenDecisionNames.Accepted, StringComparison.Ordinal) ||
         string.Equals(LatestDecision, ReqGenDecisionNames.Edited, StringComparison.Ordinal));
}

public static class ReqGenJson
{
    /// <summary>Records fail to load on unknown members: a silent drop would forge evidence.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly UTF8Encoding Utf8 = new(false);
}

/// <summary>Raised when a candidate cannot be confirmed; carries every reason, not just the first.</summary>
public sealed class ReqGenValidationException : InvalidOperationException
{
    public ReqGenValidationException(IReadOnlyList<ReqGenProblem> problems)
        : base(problems.Count == 0
            ? "The candidate requirement is not valid."
            : string.Join(" ", problems.Select(problem => problem.Message)))
    {
        Problems = problems;
    }

    public IReadOnlyList<ReqGenProblem> Problems { get; }
}

/// <summary>Raised instead of overwriting a file that changed since the reviewer looked at it.</summary>
public sealed class ReqGenWriteConflictException : InvalidOperationException
{
    public ReqGenWriteConflictException(string relativePath, string message)
        : base(message)
    {
        RelativePath = relativePath;
    }

    public string RelativePath { get; }
}
