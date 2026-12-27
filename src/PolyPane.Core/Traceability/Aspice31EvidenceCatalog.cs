namespace PolyPane.Core.Traceability;

/// <summary>
/// One auditable record an assessor expects for a process. Slots are catalog data,
/// not trace rules: they never change the fifteen engineering process rules or the
/// V-model, and matching a slot never declares a process compliant.
/// </summary>
public sealed record AspiceEvidenceSlot
{
    public required string SlotId { get; init; }

    public required string Title { get; init; }

    public bool Required { get; init; } = true;

    public required string OwnerRole { get; init; }

    /// <summary>Value of <c>evidenceType</c> that records use to match this slot.</summary>
    public required string EvidenceType { get; init; }

    /// <summary>ASPICE 3.1 generic practice groups, e.g. <c>GP 2.1</c> and <c>GP 2.2</c>.</summary>
    public required IReadOnlyList<string> GpGroups { get; init; }

    /// <summary>Responsibility, plan, resource, monitoring, review, configuration…</summary>
    public required IReadOnlyList<string> EvidenceDimensions { get; init; }

    /// <summary>Human-readable record sources an auditor may accept for this slot.</summary>
    public required IReadOnlyList<string> Sources { get; init; }

    public required string ApprovalRequirement { get; init; }
}

public sealed record AspiceGpPractice
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    /// <summary>What an assessor expects to find; the catalog never infers it from tool activity.</summary>
    public required string Expectation { get; init; }
}

public sealed record AspiceProcessEvidenceDefinition
{
    public required string Process { get; init; }

    public required string Area { get; init; }

    public required string Purpose { get; init; }

    /// <summary>
    /// Engineering processes are evidenced by the trace graph itself, so their slot
    /// list stays empty in P0. Support and management processes declare slots here.
    /// </summary>
    public required IReadOnlyList<AspiceEvidenceSlot> Slots { get; init; }

    /// <summary>
    /// The twelve GP 2.1/GP 2.2 generic practices every process is assessed against.
    /// They are descriptive checkpoints, not a compliance score.
    /// </summary>
    public required IReadOnlyList<AspiceGpPractice> GpPractices { get; init; }
}

/// <summary>
/// Versioned ASPICE 3.1 process evidence catalog. It lists the twenty-two processes
/// PolyPane reports on: the fifteen engineering processes whose trace rules already
/// exist plus the seven management/support processes backed by <c>polypane-doc</c>
/// records. <see cref="TraceProcessValues.All"/> is intentionally not changed.
/// </summary>
public static class Aspice31EvidenceCatalog
{
    public const string Standard = "ASPICE 3.1";

    /// <summary>Bump when slots change; baselines keep the version they froze with.</summary>
    public const string CatalogVersion = "aspice31-evidence-2";

    /// <summary>GP 2.1 and GP 2.2 generic practices from ASPICE 3.1, shared by every process.</summary>
    private static readonly IReadOnlyList<AspiceGpPractice> GenericPractices =
    [
        Gp("GP 2.1.1", "Identify the objectives", "The process objectives are recorded in a declared source."),
        Gp("GP 2.1.2", "Plan the performance", "A plan names the activities, sequence and schedule."),
        Gp("GP 2.1.3", "Monitor the performance", "Monitoring records compare actual progress with the plan."),
        Gp("GP 2.1.4", "Adjust the performance", "Corrective actions are recorded when the plan is not met."),
        Gp("GP 2.1.5", "Define responsibilities", "Authorities and responsibilities are assigned to named roles."),
        Gp("GP 2.1.6", "Make resources available", "The resources needed by the plan are identified and provided."),
        Gp("GP 2.2.1", "Define work product requirements", "Work product requirements are recorded and agreed."),
        Gp("GP 2.2.2", "Define structure and content", "The structure and content of each work product are defined."),
        Gp("GP 2.2.3", "Define interfaces", "Interfaces between work products are identified and recorded."),
        Gp("GP 2.2.4", "Analyze work products", "Work products are analysed against their requirements."),
        Gp("GP 2.2.5", "Verify work products", "Verification records name the method and the result."),
        Gp("GP 2.2.6", "Validate work products", "Validation records show fitness for the intended use.")
    ];

    private static readonly IReadOnlyList<AspiceProcessEvidenceDefinition> Definitions =
    [
        Engineering("SYS.1", "System", "Stakeholder requirements are agreed and traced."),
        Engineering("SYS.2", "System", "System requirements are analysed and allocated."),
        Engineering("SYS.3", "System", "System architecture is defined and traced."),
        Engineering("SYS.4", "System", "System integration tests are planned and traced."),
        Engineering("SYS.5", "System", "System qualification tests are planned and traced."),
        Engineering("SWE.1", "Software", "Software requirements are analysed and traced."),
        Engineering("SWE.2", "Software", "Software architecture is defined and traced."),
        Engineering("SWE.3", "Software", "Detailed design and code units are traced."),
        Engineering("SWE.4", "Software", "Unit tests are planned and traced."),
        Engineering("SWE.5", "Software", "Software integration tests are planned and traced."),
        Engineering("SWE.6", "Software", "Software qualification tests are planned and traced."),
        Engineering("HWE.1", "Hardware", "Hardware requirements are analysed and traced."),
        Engineering("HWE.2", "Hardware", "Hardware architecture is defined and traced."),
        Engineering("HWE.3", "Hardware", "Hardware detailed design is traced."),
        Engineering("HWE.4", "Hardware", "Hardware qualification tests are planned and traced."),
        Management(
            "MAN.3",
            "Project plan, roles, resources and status are recorded.",
            Slot(
                "MAN.3-PLAN",
                "Project plan",
                "project-plan",
                "Project manager",
                ["GP 2.1", "GP 2.2"],
                ["plan", "resources"],
                ["polypane-doc"],
                "Approved plan naming scope, schedule and resources."),
            Slot(
                "MAN.3-RESPONSIBILITY",
                "Roles, responsibilities and resources",
                "responsibility-assignment",
                "Project manager",
                ["GP 2.1"],
                ["responsibility", "resources"],
                ["polypane-doc"],
                "Approved allocation of responsibilities and resources."),
            Slot(
                "MAN.3-STATUS",
                "Project status and monitoring records",
                "status-record",
                "Project manager",
                ["GP 2.2"],
                ["monitoring", "review"],
                ["polypane-doc", "review session"],
                "Dated status or monitoring record reviewed with the team.")),
        Management(
            "MAN.5",
            "Risks are identified, assessed, treated and reviewed.",
            Slot(
                "MAN.5-REGISTER",
                "Risk register",
                "risk-register",
                "Risk manager",
                ["GP 2.1"],
                ["plan", "monitoring"],
                ["polypane-doc"],
                "Approved risk register with owners."),
            Slot(
                "MAN.5-ASSESSMENT",
                "Risk assessment and treatment",
                "risk-assessment",
                "Risk manager",
                ["GP 2.1"],
                ["analysis", "plan"],
                ["polypane-doc"],
                "Approved assessment recording likelihood, impact and treatment."),
            Slot(
                "MAN.5-REVIEW",
                "Risk review records",
                "risk-review",
                "Risk manager",
                ["GP 2.2"],
                ["review", "monitoring"],
                ["polypane-doc", "review session"],
                "Reviewed risk status with date and reviewer.")),
        Management(
            "SUP.1",
            "Quality assurance is planned, reviewed and escalated.",
            Slot(
                "SUP.1-PLAN",
                "Quality assurance plan",
                "quality-plan",
                "Quality manager",
                ["GP 2.1"],
                ["plan", "responsibility"],
                ["polypane-doc"],
                "Approved quality assurance plan."),
            Slot(
                "SUP.1-REVIEW",
                "QA review records",
                "qa-review",
                "Quality manager",
                ["GP 2.2"],
                ["review"],
                ["polypane-doc", "review session"],
                "Review record naming the reviewed work product and outcome."),
            Slot(
                "SUP.1-NONCONFORMANCE",
                "Non-conformance and escalation records",
                "nonconformance-record",
                "Quality manager",
                ["GP 2.2"],
                ["problem", "escalation"],
                ["polypane-doc"],
                "Approved non-conformance record with escalation path.")),
        Management(
            "SUP.7",
            "Documents are identified, controlled, approved and released.",
            Slot(
                "SUP.7-CONTROLLED",
                "Controlled document register",
                "controlled-document",
                "Configuration manager",
                ["GP 2.1"],
                ["configuration"],
                ["polypane-doc"],
                "Controlled document with id, version and owner."),
            Slot(
                "SUP.7-APPROVAL",
                "Version, owner and approval records",
                "document-approval",
                "Configuration manager",
                ["GP 2.1", "GP 2.2"],
                ["approval", "review"],
                ["polypane-doc"],
                "Approved document naming the approver."),
            Slot(
                "SUP.7-RELEASE",
                "Release and retirement records",
                "document-release",
                "Configuration manager",
                ["GP 2.2"],
                ["release"],
                ["polypane-doc"],
                "Release or retirement record for a controlled document.")),
        Management(
            "SUP.8",
            "Configuration items, baselines, changes and audits are controlled.",
            Slot(
                "SUP.8-ITEMS",
                "Configuration item list",
                "configuration-item-list",
                "Configuration manager",
                ["GP 2.1"],
                ["configuration"],
                ["polypane-doc"],
                "Approved list of configuration items."),
            Slot(
                "SUP.8-BASELINES",
                "Configuration baselines",
                "baseline-record",
                "Configuration manager",
                ["GP 2.1"],
                ["configuration", "approval"],
                ["polypane-doc", "frozen baseline"],
                "Approved baseline record referencing the frozen content hash."),
            Slot(
                "SUP.8-CHANGE",
                "Change control records",
                "change-control-record",
                "Configuration manager",
                ["GP 2.2"],
                ["change", "approval"],
                ["polypane-doc"],
                "Approved change control record."),
            Slot(
                "SUP.8-AUDIT",
                "Configuration audits",
                "configuration-audit",
                "Configuration manager",
                ["GP 2.2"],
                ["review", "configuration"],
                ["polypane-doc"],
                "Audit record with scope and findings.")),
        Management(
            "SUP.9",
            "Problems are recorded, analysed and closed with evidence.",
            Slot(
                "SUP.9-REGISTER",
                "Problem register",
                "problem-record",
                "Problem manager",
                ["GP 2.1"],
                ["problem"],
                ["polypane-doc"],
                "Approved problem record with owner."),
            Slot(
                "SUP.9-ANALYSIS",
                "Root cause and action records",
                "problem-analysis",
                "Problem manager",
                ["GP 2.2"],
                ["analysis", "problem"],
                ["polypane-doc"],
                "Analysis naming the root cause and corrective action."),
            Slot(
                "SUP.9-CLOSURE",
                "Closure verification",
                "problem-closure",
                "Problem manager",
                ["GP 2.2"],
                ["verification", "problem"],
                ["polypane-doc"],
                "Closure record naming the verification evidence.")),
        Management(
            "SUP.10",
            "Change requests are analysed, approved, implemented and closed.",
            Slot(
                "SUP.10-REQUEST",
                "Change request register",
                "change-request",
                "Change manager",
                ["GP 2.1"],
                ["change"],
                ["polypane-doc"],
                "Approved change request with requester and owner."),
            Slot(
                "SUP.10-IMPACT",
                "Impact analysis",
                "impact-analysis",
                "Change manager",
                ["GP 2.2"],
                ["analysis", "change"],
                ["polypane-doc", "impact analysis export"],
                "Impact analysis naming affected items and tests."),
            Slot(
                "SUP.10-APPROVAL",
                "Change approval",
                "change-approval",
                "Change manager",
                ["GP 2.2"],
                ["approval", "review"],
                ["polypane-doc"],
                "Approval record naming the approver and decision."),
            Slot(
                "SUP.10-CLOSURE",
                "Implementation and closure records",
                "change-closure",
                "Change manager",
                ["GP 2.2"],
                ["verification", "change"],
                ["polypane-doc"],
                "Closure record naming the implemented change and verification."))
    ];

    private static readonly Dictionary<string, AspiceProcessEvidenceDefinition> ByProcess =
        Definitions.ToDictionary(item => item.Process, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, AspiceEvidenceSlot> SlotsById =
        Definitions.SelectMany(definition => definition.Slots)
            .ToDictionary(slot => slot.SlotId, StringComparer.Ordinal);

    public static IReadOnlyList<AspiceProcessEvidenceDefinition> Processes => Definitions;

    public static IReadOnlyList<string> ProcessNames { get; } =
        [.. Definitions.Select(definition => definition.Process)];

    public static IReadOnlyList<AspiceEvidenceSlot> AllSlots { get; } =
        [.. Definitions.SelectMany(definition => definition.Slots)];

    public static IReadOnlyList<AspiceGpPractice> GpPractices => GenericPractices;

    public static bool IsKnownProcess(string? process) =>
        !string.IsNullOrWhiteSpace(process) &&
        ByProcess.ContainsKey(process.Trim());

    public static AspiceProcessEvidenceDefinition? Find(string? process) =>
        string.IsNullOrWhiteSpace(process)
            ? null
            : ByProcess.GetValueOrDefault(process.Trim());

    public static AspiceEvidenceSlot? FindSlot(string? slotId) =>
        string.IsNullOrWhiteSpace(slotId) ? null : SlotsById.GetValueOrDefault(slotId);

    public static string Canonicalize(string process) =>
        Find(process)?.Process ?? process;

    private static AspiceProcessEvidenceDefinition Engineering(
        string process,
        string area,
        string purpose) => new()
    {
        Process = process,
        Area = area,
        Purpose = purpose,
        Slots = [],
        GpPractices = GenericPractices
    };

    private static AspiceProcessEvidenceDefinition Management(
        string process,
        string purpose,
        params AspiceEvidenceSlot[] slots) => new()
    {
        Process = process,
        Area = "Management/Support",
        Purpose = purpose,
        Slots = slots,
        GpPractices = GenericPractices
    };

    private static AspiceGpPractice Gp(string id, string title, string expectation) => new()
    {
        Id = id,
        Title = title,
        Expectation = expectation
    };

    private static AspiceEvidenceSlot Slot(
        string slotId,
        string title,
        string evidenceType,
        string ownerRole,
        IReadOnlyList<string> gpGroups,
        IReadOnlyList<string> dimensions,
        IReadOnlyList<string> sources,
        string approvalRequirement) => new()
    {
        SlotId = slotId,
        Title = title,
        Required = true,
        OwnerRole = ownerRole,
        EvidenceType = evidenceType,
        GpGroups = gpGroups,
        EvidenceDimensions = dimensions,
        Sources = sources,
        ApprovalRequirement = approvalRequirement
    };
}
