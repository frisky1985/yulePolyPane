namespace PolyPane.Core.Traceability;

public enum TraceNodeKind
{
    StakeholderRequirement,
    SystemRequirement,
    SystemArchitecture,
    SystemIntegrationTest,
    SystemQualificationTest,
    SoftwareRequirement,
    SoftwareArchitecture,
    SoftwareDetailedDesign,
    CodeUnit,
    UnitTest,
    SoftwareIntegrationTest,
    SoftwareQualificationTest,
    Problem,
    ChangeRequest,
    Evidence,
    HardwareRequirement,
    HardwareArchitecture,
    HardwareDetailedDesign,
    HardwareQualificationTest
}

public enum TraceRelationKind
{
    Refines,
    AllocatedTo,
    Implements,
    VerifiedBy,
    Affects
}

public enum TraceLinkStatus
{
    Active,
    Suspect,
    Retracted
}

public enum TraceDiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public enum TraceDiagnosticCode
{
    InvalidJson,
    MissingId,
    DuplicateId,
    UnknownNodeKind,
    UnknownRelationKind,
    UnknownProcess,
    DanglingTarget,
    MissingLinkTarget,
    DuplicateRelation,
    IsolatedNode,
    MissingAllocation,
    MissingImplementation,
    MissingVerification,
    MissingRefinement,
    MissingImpact,
    MissingUpstreamTrace,
    UnexpectedProcessAssignment,
    SuspectRelation,
    UnknownInlineReference,
    SelfInlineReference,
    UnreadableFile,
    InvalidDocumentJson,
    MissingDocumentId,
    DuplicateDocumentId,
    UnknownDocumentStatus,
    MissingDocumentVersion,
    UnknownDocumentLink,
    UnapprovedDocument,
    UnknownDocumentProcess,
    UnknownDocumentEvidenceType,
    UnknownDocumentKind,
    IncompleteNotApplicableDocument,
    InvalidEvidencePolicy,
    MissingProcessEvidence,
    UnreviewedProcessEvidence,
    InvalidAttributeValue,
    MissingTestResult
}

/// <summary>
/// Lifecycle and ownership attributes declared in a polypane block's
/// <c>attributes</c> object. Unknown names are kept so projects can add their own
/// fields without changing the scanner.
/// </summary>
public static class TraceAttributeNames
{
    public const string Owner = "owner";
    public const string Status = "status";
    public const string Verification = "verification";

    /// <summary>Recorded test result, one of <see cref="ResultValues"/>.</summary>
    public const string Result = "result";

    /// <summary>ISO-8601 date or date-time the test last ran.</summary>
    public const string ExecutedAt = "executed_at";

    /// <summary>Short label of the machine or bench the test ran on.</summary>
    public const string Environment = "environment";

    /// <summary>Identifier of the problem or change request the result points at.</summary>
    public const string Defect = "defect";

    public const int EnvironmentMaxLength = 120;

    public static readonly IReadOnlyList<string> All =
        [Owner, Status, Verification, Result, ExecutedAt, Environment, Defect];

    public static readonly IReadOnlyList<string> StatusValues =
        ["draft", "in_review", "approved", "rejected", "obsolete"];

    public static readonly IReadOnlyList<string> VerificationValues =
        ["analysis", "inspection", "test", "demonstration"];

    public static readonly IReadOnlyList<string> ResultValues =
        ["pass", "fail", "blocked", "not_run"];

    public static string Normalize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim().ToLowerInvariant();

    public static bool IsKnownValue(string name, string value) => Normalize(name) switch
    {
        Owner => value.Trim().Length > 0,
        Status => StatusValues.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase),
        Verification => VerificationValues.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase),
        Result => ResultValues.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase),
        ExecutedAt => DateTimeOffset.TryParse(
            value.Trim(),
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AllowWhiteSpaces,
            out _),
        Environment => value.Trim().Length > 0 && value.Trim().Length <= EnvironmentMaxLength,
        Defect => TraceIdentity.IsValid(value),
        _ => true
    };
}

public sealed record TraceAttribute
{
    public required string Name { get; init; }
    public required string Value { get; init; }
}

public static class TraceAttributeExtensions
{
    public static string? Find(this IReadOnlyList<TraceAttribute> attributes, string name)
    {
        var key = TraceAttributeNames.Normalize(name);
        foreach (var attribute in attributes)
        {
            if (string.Equals(TraceAttributeNames.Normalize(attribute.Name), key, StringComparison.Ordinal))
            {
                return attribute.Value;
            }
        }

        return null;
    }
}

/// <summary>Diagnostic codes that mean "coverage is incomplete", as opposed to broken data.</summary>
public static class TraceGapCodes
{
    public static bool IsGap(TraceDiagnosticCode code) => code is
        TraceDiagnosticCode.MissingAllocation or
        TraceDiagnosticCode.MissingImplementation or
        TraceDiagnosticCode.MissingVerification or
        TraceDiagnosticCode.IsolatedNode;
}

public static class TraceProcessValues
{
    public static readonly IReadOnlyList<string> All =
    [
        "SYS.1", "SYS.2", "SYS.3", "SYS.4", "SYS.5",
        "SWE.1", "SWE.2", "SWE.3", "SWE.4", "SWE.5", "SWE.6",
        "HWE.1", "HWE.2", "HWE.3", "HWE.4"
    ];

    public static bool IsKnown(string process) =>
        All.Contains(process, StringComparer.OrdinalIgnoreCase);

    public static string Canonicalize(string process) =>
        All.First(value => string.Equals(value, process, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Declaration names for work product kinds. Enum names are accepted in any case and
/// with spaces, underscores or hyphens; a few unambiguous aliases and the process
/// shorthand (SYS.2, SWE.4, …) map to the same kinds so short declarations stay readable.
/// </summary>
public static class TraceNodeKindLabels
{
    private static readonly Dictionary<string, TraceNodeKind> Aliases = new(StringComparer.Ordinal)
    {
        ["stakeholder"] = TraceNodeKind.StakeholderRequirement,
        ["code"] = TraceNodeKind.CodeUnit,
        ["sourcecode"] = TraceNodeKind.CodeUnit,
        ["unittest"] = TraceNodeKind.UnitTest,
        ["sys1"] = TraceNodeKind.StakeholderRequirement,
        ["sys2"] = TraceNodeKind.SystemRequirement,
        ["sys3"] = TraceNodeKind.SystemArchitecture,
        ["sys4"] = TraceNodeKind.SystemIntegrationTest,
        ["sys5"] = TraceNodeKind.SystemQualificationTest,
        ["swe1"] = TraceNodeKind.SoftwareRequirement,
        ["swe2"] = TraceNodeKind.SoftwareArchitecture,
        ["swe3"] = TraceNodeKind.SoftwareDetailedDesign,
        ["swe4"] = TraceNodeKind.UnitTest,
        ["swe5"] = TraceNodeKind.SoftwareIntegrationTest,
        ["swe6"] = TraceNodeKind.SoftwareQualificationTest,
        ["hwe1"] = TraceNodeKind.HardwareRequirement,
        ["hwe2"] = TraceNodeKind.HardwareArchitecture,
        ["hwe3"] = TraceNodeKind.HardwareDetailedDesign,
        ["hwe4"] = TraceNodeKind.HardwareQualificationTest
    };

    /// <summary>Lower-case letters and digits only, so 'System Requirement' and 'system_requirement' agree.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    public static bool TryParse(string? value, out TraceNodeKind kind)
    {
        kind = default;
        var normalized = Normalize(value);
        if (normalized.Length == 0)
        {
            return false;
        }

        if (Aliases.TryGetValue(normalized, out kind))
        {
            return true;
        }

        foreach (var candidate in Enum.GetValues<TraceNodeKind>())
        {
            if (Normalize(candidate.ToString()) == normalized)
            {
                kind = candidate;
                return true;
            }
        }

        return false;
    }
}

public static class TraceRelationLabels
{
    public static string ToDeclarationName(this TraceRelationKind kind) => kind switch
    {
        TraceRelationKind.Refines => "refines",
        TraceRelationKind.AllocatedTo => "allocated_to",
        TraceRelationKind.Implements => "implements",
        TraceRelationKind.VerifiedBy => "verified_by",
        TraceRelationKind.Affects => "affects",
        _ => kind.ToString()
    };

    public static bool TryParseDeclaration(string? value, out TraceRelationKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var candidate in Enum.GetValues<TraceRelationKind>())
        {
            if (string.Equals(candidate.ToDeclarationName(), value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }

        return false;
    }

    public static string ToDisplayName(this TraceRelationKind kind) => kind switch
    {
        TraceRelationKind.Refines => "refines",
        TraceRelationKind.AllocatedTo => "allocated to",
        TraceRelationKind.Implements => "implemented by",
        TraceRelationKind.VerifiedBy => "verified by",
        TraceRelationKind.Affects => "affects",
        _ => kind.ToString()
    };
}

public sealed record TraceSourceLocation(string FilePath, int Line)
{
    public string DisplayName => $"{Path.GetFileName(FilePath)}:{Line}";
}

public sealed record TraceNode
{
    public required string Id { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<string> Processes { get; init; } = [];
    public IReadOnlyList<TraceAttribute> Attributes { get; init; } = [];
    public required TraceSourceLocation Source { get; init; }
    public required string Revision { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Id : Title;

    public string ProcessSummary => Processes.Count == 0 ? "Unassigned" : string.Join(", ", Processes);

    public string? GetAttribute(string name) => Attributes.Find(name);
}

public sealed record TraceRelation
{
    public required string From { get; init; }
    public required string To { get; init; }
    public required TraceRelationKind Kind { get; init; }
    public string Provenance { get; init; } = "markdown";
    public TraceLinkStatus Status { get; init; } = TraceLinkStatus.Active;
    public string? ObservedSourceRevision { get; init; }

    public string Describe() =>
        $"{From} --{Kind.ToDeclarationName()}--> {To}";
}

public sealed record TraceDiagnostic
{
    public required TraceDiagnosticCode Code { get; init; }
    public required TraceDiagnosticSeverity Severity { get; init; }
    public required string Message { get; init; }
    public string? NodeId { get; init; }
    public string? Process { get; init; }
    public TraceSourceLocation? Source { get; init; }
}

public sealed record TraceLinkDeclaration(TraceRelationKind Kind, string Target);

/// <summary>
/// A <c>[[ID]]</c> reference written in document body text. Unlike a declared
/// relation it is navigational only: it does not change coverage, but it lets a
/// reader jump from prose to the referenced item and back.
/// </summary>
public sealed record TraceInlineReference
{
    public required string TargetId { get; init; }
    public required TraceSourceLocation Source { get; init; }

    /// <summary>The item whose prose contains the reference, or null for document-level text.</summary>
    public string? OwnerId { get; init; }

    public string Label { get; init; } = string.Empty;

    /// <summary>The literal source text, e.g. <c>[[SYS-002|braking spec]]</c>.</summary>
    public string RawText { get; init; } = string.Empty;

    public string DisplayLabel => Label.Length == 0 ? TargetId : Label;
}

public sealed record TraceDeclaration
{
    public required string Id { get; init; }
    public required TraceNodeKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<string> Processes { get; init; } = [];
    public IReadOnlyList<TraceAttribute> Attributes { get; init; } = [];
    public IReadOnlyList<TraceLinkDeclaration> Links { get; init; } = [];
    public required TraceSourceLocation Source { get; init; }
    public required string Revision { get; init; }

    public string? GetAttribute(string name) => Attributes.Find(name);

    public TraceNode ToNode() => new()
    {
        Id = TraceIdentity.Normalize(Id),
        Kind = Kind,
        Title = Title,
        Processes = Processes,
        Attributes = Attributes,
        Source = Source,
        Revision = Revision
    };
}

public sealed record TraceScanResult
{
    public required string RootPath { get; init; }
    public required string Revision { get; init; }
    public IReadOnlyList<TraceDeclaration> Declarations { get; init; } = [];
    public IReadOnlyList<TraceInlineReference> References { get; init; } = [];
    public IReadOnlyList<TraceDiagnostic> Diagnostics { get; init; } = [];

    public static TraceScanResult Empty(string rootPath) => new()
    {
        RootPath = rootPath,
        Revision = string.Empty
    };
}

public sealed record TracePath
{
    public required IReadOnlyList<TraceNode> Nodes { get; init; }
    public required IReadOnlyList<TraceRelation> Relations { get; init; }

    public TraceNode Start => Nodes[0];
    public TraceNode End => Nodes[^1];
    public int Depth => Relations.Count;

    public string Describe()
    {
        var parts = new List<string> { Nodes[0].Id };
        for (var index = 0; index < Relations.Count; index++)
        {
            parts.Add($"--{Relations[index].Kind.ToDeclarationName()}-->");
            parts.Add(Nodes[index + 1].Id);
        }

        return string.Join(' ', parts);
    }
}
