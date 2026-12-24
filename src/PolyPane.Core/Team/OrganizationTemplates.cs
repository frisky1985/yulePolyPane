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
            Documents = AspiceDocuments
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
