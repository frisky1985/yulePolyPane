using PolyPane.Core.Traceability;

namespace PolyPane.Core.Team;

/// <summary>One rule override carried by an organization template.</summary>
public sealed record TemplateRulePreset
{
    public required string Code { get; init; }

    public bool Enabled { get; init; } = true;

    public TraceDiagnosticSeverity? Severity { get; init; }
}

/// <summary>A document the organization expects every project to keep.</summary>
public sealed record TemplateDocument
{
    public required string FileName { get; init; }

    public required string Title { get; init; }

    /// <summary>ASPICE process the document belongs to, e.g. <c>SYS.2</c>.</summary>
    public string Process { get; init; } = string.Empty;
}

/// <summary>
/// Organization-level preset: which rules a project should run and which documents it should
/// contain. Applying it writes rule tailoring to <c>.polypane/trace/config.json</c>; documents are
/// only checked, never created, so a template cannot invent evidence.
/// </summary>
public sealed record OrganizationTemplate
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public IReadOnlyList<TemplateRulePreset> Rules { get; init; } = [];

    public IReadOnlyList<TemplateDocument> Documents { get; init; } = [];

    public TemplatePublication Publication { get; init; } = new();

    /// <summary>Turns the presets into a project configuration; unknown or non-rule codes are rejected.</summary>
    public TraceRuleConfiguration ToRuleConfiguration()
    {
        var settings = new Dictionary<TraceDiagnosticCode, TraceRuleSetting>();
        foreach (var preset in Rules)
        {
            if (!Enum.TryParse<TraceDiagnosticCode>(preset.Code, ignoreCase: true, out var code) ||
                !TraceRuleCatalog.IsRule(code))
            {
                throw new InvalidDataException($"'{preset.Code}' is not a rule code that can be tailored.");
            }

            settings[code] = new TraceRuleSetting { Enabled = preset.Enabled, Severity = preset.Severity };
        }

        return TraceRuleConfiguration.FromSettings(settings);
    }
}

public sealed record TemplateDocumentStatus(TemplateDocument Document, bool Present);

public sealed record TemplatePublication
{
    public string CoverTitle { get; init; } = string.Empty;
    public string LogoPath { get; init; } = string.Empty;
    public string DocumentNumberPrefix { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
}

/// <summary>A Draft skeleton the organization may create for a support-process record.</summary>
public sealed record EvidenceDocumentTemplate
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string Process { get; init; }

    public required string EvidenceType { get; init; }

    public required string FileName { get; init; }

    /// <summary>Fields the author must fill before the record can be reviewed.</summary>
    public required IReadOnlyList<string> RequiredFields { get; init; }
}

/// <summary>
/// Skeleton catalog for MAN/SUP records. Creating one is always an explicit user
/// action; the skeleton is a Draft with empty owner and no approval, and PolyPane
/// never fills in risk conclusions, approvals or problem closures.
/// </summary>
public static class OrganizationEvidenceTemplateCatalog
{
    public static IReadOnlyList<EvidenceDocumentTemplate> All { get; } =
    [
        Template(
            "project-plan",
            "Project plan",
            "MAN.3",
            "project-plan",
            "01-project-plan.md",
            ["owner"]),
        Template(
            "risk-register",
            "Risk register",
            "MAN.5",
            "risk-register",
            "02-risk-register.md",
            ["owner"]),
        Template(
            "quality-plan",
            "Quality assurance plan",
            "SUP.1",
            "quality-plan",
            "03-quality-assurance-plan.md",
            ["owner"]),
        Template(
            "problem-record",
            "Problem record",
            "SUP.9",
            "problem-record",
            "04-problem-record.md",
            ["owner"]),
        Template(
            "change-request",
            "Change request",
            "SUP.10",
            "change-request",
            "05-change-request.md",
            ["owner"]),
        Template(
            "configuration-management",
            "Configuration management",
            "SUP.8",
            "configuration-item-list",
            "06-configuration-management.md",
            ["owner"])
    ];

    public static EvidenceDocumentTemplate? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(template => string.Equals(template.Id, id, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> MissingFields(EvidenceDocumentTemplate template, SupDocument document)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(document);
        var missing = new List<string>();
        foreach (var field in template.RequiredFields)
        {
            var value = field switch
            {
                "owner" => document.Owner,
                "approvedBy" => document.ApprovedBy,
                "rationale" => document.Rationale,
                _ => string.Empty
            };
            if (string.IsNullOrWhiteSpace(value))
            {
                missing.Add(field);
            }
        }

        return missing;
    }

    public static string CreateSkeletonMarkdown(
        EvidenceDocumentTemplate template,
        string id,
        string version)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var json = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = TraceIdentity.Normalize(id),
            ["title"] = template.Title,
            ["version"] = string.IsNullOrWhiteSpace(version) ? "0.1" : version.Trim(),
            ["status"] = "Draft",
            ["owner"] = string.Empty,
            ["processes"] = new System.Text.Json.Nodes.JsonArray(template.Process),
            ["evidenceType"] = template.EvidenceType
        };
        var body = json.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        return $"# {template.Title}\n\n```polypane-doc\n{body}\n```\n\n" +
               $"> Draft skeleton for {template.Process} / {template.EvidenceType}. " +
               $"Fill {string.Join(", ", template.RequiredFields)} and the real record before submitting for review. " +
               "PolyPane does not create approvals, risk conclusions or closure evidence.\n";
    }

    private static EvidenceDocumentTemplate Template(
        string id,
        string title,
        string process,
        string evidenceType,
        string fileName,
        IReadOnlyList<string> requiredFields) => new()
    {
        Id = id,
        Title = title,
        Process = process,
        EvidenceType = evidenceType,
        FileName = fileName,
        RequiredFields = requiredFields
    };
}


public static class OrganizationTemplateCatalog
{
    private static readonly TemplateDocument[] AspiceDocuments =
    [
        Document("01-stakeholder-and-system.md", "Stakeholder and system requirements", "SYS.1/SYS.2"),
        Document("02-system-architecture.md", "System architecture", "SYS.3"),
        Document("03-software-requirement.md", "Software requirements", "SWE.1"),
        Document("04-software-architecture.md", "Software architecture", "SWE.2"),
        Document("05-software-detailed-design.md", "Software detailed design", "SWE.3"),
        Document("06-software-unit-verification.md", "Software unit verification", "SWE.4"),
        Document("07-software-integration-and-qualification.md", "Integration and qualification", "SWE.5/SWE.6")
    ];

    /// <summary>Built-in presets; a team can pick one per project, nothing is loaded from the network.</summary>
    public static IReadOnlyList<OrganizationTemplate> All { get; } =
    [
        new()
        {
            Id = "aspice-baseline",
            Name = "ASPICE baseline",
            Description = "Built-in rules plus the seven process documents; no overrides.",
            Documents = AspiceDocuments,
            Publication = new TemplatePublication
            {
                CoverTitle = "ASPICE engineering traceability review",
                LogoPath = "assets/aspice-logo.png",
                DocumentNumberPrefix = "PP-TRACE",
                Version = "1.0"
            }
        },
        new()
        {
            Id = "aspice-strict",
            Name = "ASPICE strict",
            Description = "Test results become errors, suspect relations and unexpected processes are raised.",
            Rules =
            [
                new() { Code = "MissingTestResult", Severity = TraceDiagnosticSeverity.Error },
                new() { Code = "SuspectRelation", Severity = TraceDiagnosticSeverity.Error },
                new() { Code = "UnexpectedProcessAssignment", Severity = TraceDiagnosticSeverity.Warning }
            ],
            Documents = AspiceDocuments
        },
        new()
        {
            Id = "lightweight-review",
            Name = "Lightweight review",
            Description = "For review-only workspaces: process and impact findings are informational.",
            Rules =
            [
                new() { Code = "UnexpectedProcessAssignment", Severity = TraceDiagnosticSeverity.Info },
                new() { Code = "MissingImpact", Severity = TraceDiagnosticSeverity.Info },
                new() { Code = "MissingTestResult", Enabled = false }
            ],
            Documents =
            [
                Document("01-stakeholder-and-system.md", "Stakeholder and system requirements", "SYS.1/SYS.2"),
                Document("03-software-requirement.md", "Software requirements", "SWE.1"),
                Document("04-verification.md", "Verification", "SWE.4")
            ]
        }
    ];

    public static OrganizationTemplate? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(template => string.Equals(template.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Matches the template documents against the files a project actually contains.</summary>
    public static IReadOnlyList<TemplateDocumentStatus> CheckDocuments(
        OrganizationTemplate template,
        IEnumerable<string> projectFiles)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(projectFiles);
        var names = new HashSet<string>(
            projectFiles.Select(Path.GetFileName).Where(name => !string.IsNullOrEmpty(name))!,
            StringComparer.OrdinalIgnoreCase);
        return template.Documents
            .Select(document => new TemplateDocumentStatus(document, names.Contains(document.FileName)))
            .ToList();
    }

    private static TemplateDocument Document(string fileName, string title, string process) => new()
    {
        FileName = fileName,
        Title = title,
        Process = process
    };
}
