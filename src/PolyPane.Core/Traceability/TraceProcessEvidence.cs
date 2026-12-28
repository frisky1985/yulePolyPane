namespace PolyPane.Core.Traceability;

public enum TraceProcessEvidenceState
{
    Available,
    NeedsReview,
    Missing,
    NotApplicable
}

/// <summary>One catalog slot evaluated against the declared documents of a project.</summary>
public sealed record TraceProcessEvidenceEntry
{
    public required string Process { get; init; }
    public required string Area { get; init; }
    public required string SlotId { get; init; }
    public required string SlotTitle { get; init; }
    public required IReadOnlyList<string> GpGroups { get; init; }
    public required bool Required { get; init; }
    public required string OwnerRole { get; init; }
    public required string EvidenceType { get; init; }
    public required TraceProcessEvidenceState State { get; init; }
    public string DocumentId { get; init; } = string.Empty;
    public string DocumentTitle { get; init; } = string.Empty;
    public string Owner { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string SourcePath { get; init; } = string.Empty;
    public string Revision { get; init; } = string.Empty;
    public string Approval { get; init; } = string.Empty;
    public string Rationale { get; init; } = string.Empty;
    public string ExternalRef { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;

    public string GpGroupText => string.Join(" / ", GpGroups);

    public string StateText => State switch
    {
        TraceProcessEvidenceState.Available => "Available",
        TraceProcessEvidenceState.NeedsReview => "Needs review",
        TraceProcessEvidenceState.NotApplicable => "Not applicable",
        _ => "Missing"
    };

    public bool IsGap => State is TraceProcessEvidenceState.Missing or TraceProcessEvidenceState.NeedsReview;
}

public sealed record TraceProcessEvidenceSummary(
    int Available,
    int NeedsReview,
    int Missing,
    int NotApplicable,
    int RequiredGaps)
{
    public int Total => Available + NeedsReview + Missing + NotApplicable;

    public string Text =>
        $"{Available} available · {NeedsReview} needs review · {Missing} missing · {NotApplicable} not applicable";
}

/// <summary>
/// Evaluates catalog slots against <c>polypane-doc</c> records. It reports facts only:
/// a state never means "compliant", and a missing record is never inferred from tool
/// behaviour or from an external URL.
/// </summary>
public static class TraceProcessEvidence
{
    public static IReadOnlyList<TraceProcessEvidenceEntry> Evaluate(
        IEnumerable<SupDocument>? documents,
        TraceEvidencePolicy? policy = null)
    {
        var documentList = documents?.ToList() ?? [];
        policy ??= TraceEvidencePolicy.Default;
        var results = new List<TraceProcessEvidenceEntry>();
        foreach (var definition in Aspice31EvidenceCatalog.Processes)
        {
            foreach (var slot in definition.Slots)
            {
                var matches = documentList
                    .Where(document => MatchesSlot(document, definition.Process, slot))
                    .ToList();
                results.Add(EvaluateSlot(definition, slot, matches, policy));
            }
        }

        return results;
    }

    public static TraceProcessEvidenceSummary Summarize(
        IReadOnlyList<TraceProcessEvidenceEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new TraceProcessEvidenceSummary(
            entries.Count(entry => entry.State == TraceProcessEvidenceState.Available),
            entries.Count(entry => entry.State == TraceProcessEvidenceState.NeedsReview),
            entries.Count(entry => entry.State == TraceProcessEvidenceState.Missing),
            entries.Count(entry => entry.State == TraceProcessEvidenceState.NotApplicable),
            entries.Count(entry => entry.Required &&
                                   entry.State is TraceProcessEvidenceState.Missing or TraceProcessEvidenceState.NeedsReview));
    }

    /// <summary>
    /// Strict mode adds only required evidence gaps. Not-applicable records stay
    /// visible in reports but never block freezing.
    /// </summary>
    public static IReadOnlyList<TraceDiagnostic> GetBlockers(
        IReadOnlyList<TraceProcessEvidenceEntry> entries,
        TraceEvidencePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        policy ??= TraceEvidencePolicy.Default;
        if (policy.Mode != TraceEvidencePolicyMode.Block)
        {
            return [];
        }

        var blockers = new List<TraceDiagnostic>();
        foreach (var entry in entries)
        {
            if (!entry.Required || !entry.IsGap)
            {
                continue;
            }

            blockers.Add(new TraceDiagnostic
            {
                Code = entry.State == TraceProcessEvidenceState.Missing
                    ? TraceDiagnosticCode.MissingProcessEvidence
                    : TraceDiagnosticCode.UnreviewedProcessEvidence,
                Severity = TraceDiagnosticSeverity.Error,
                Message = entry.State == TraceProcessEvidenceState.Missing
                    ? $"{entry.Process} evidence slot '{entry.SlotId}' ({entry.SlotTitle}) has no matching record."
                    : $"{entry.Process} evidence slot '{entry.SlotId}' ({entry.SlotTitle}) needs review: {entry.Reason}"
            });
        }

        return blockers;
    }

    private static TraceProcessEvidenceEntry EvaluateSlot(
        AspiceProcessEvidenceDefinition definition,
        AspiceEvidenceSlot slot,
        IReadOnlyList<SupDocument> matches,
        TraceEvidencePolicy policy)
    {
        var required = policy.IsRequired(slot);
        var exemption = matches.FirstOrDefault(document =>
            document.NotApplicable &&
            document.IsApproved &&
            document.Owner.Length > 0 &&
            document.Rationale.Length > 0);
        if (exemption is not null)
        {
            return Build(definition, slot, required, TraceProcessEvidenceState.NotApplicable, exemption,
                "Exempted by an approved record with owner and rationale.");
        }

        if (matches.Count == 0)
        {
            return Build(definition, slot, required, TraceProcessEvidenceState.Missing, null,
                required ? "No record matches this required slot." : "No record matches this optional slot.");
        }

        var approved = matches
            .Where(document => document.IsApproved && !document.NotApplicable)
            .OrderBy(document => document.Id, StringComparer.Ordinal)
            .ToList();
        foreach (var document in approved)
        {
            if (document.Owner.Length == 0)
            {
                return Build(definition, slot, required, TraceProcessEvidenceState.NeedsReview, document,
                    "Approved record has no owner.");
            }

            if (document.ExternalRef.Length == 0)
            {
                return Build(definition, slot, required, TraceProcessEvidenceState.Available, document,
                    "Approved record with a source and revision.");
            }
        }

        var candidate = approved.FirstOrDefault() ??
                        matches.OrderBy(document => document.Id, StringComparer.Ordinal).First();
        return Build(definition, slot, required, TraceProcessEvidenceState.NeedsReview, candidate, Reason(candidate));
    }

    private static string Reason(SupDocument document)
    {
        if (document.ExternalRef.Length > 0)
        {
            return "External reference is recorded but not verified by PolyPane.";
        }

        if (document.NotApplicable)
        {
            return "Exemption needs an approved record with owner and rationale.";
        }

        if (!document.IsApproved)
        {
            return $"Record is {document.Status} and not approved.";
        }

        if (document.Owner.Length == 0)
        {
            return "Approved record has no owner.";
        }

        return "Record does not satisfy the slot.";
    }

    private static TraceProcessEvidenceEntry Build(
        AspiceProcessEvidenceDefinition definition,
        AspiceEvidenceSlot slot,
        bool required,
        TraceProcessEvidenceState state,
        SupDocument? document,
        string reason) => new()
    {
        Process = definition.Process,
        Area = definition.Area,
        SlotId = slot.SlotId,
        SlotTitle = slot.Title,
        GpGroups = slot.GpGroups,
        Required = required,
        OwnerRole = slot.OwnerRole,
        EvidenceType = slot.EvidenceType,
        State = state,
        DocumentId = document?.Id ?? string.Empty,
        DocumentTitle = document?.DisplayTitle ?? string.Empty,
        Owner = document?.Owner ?? string.Empty,
        Source = document?.Source.DisplayName ?? string.Empty,
        SourcePath = document?.Source.FilePath ?? string.Empty,
        Revision = document?.Revision ?? string.Empty,
        Approval = document is null
            ? string.Empty
            : document.ApprovedBy.Length > 0
                ? $"{document.Status} · approved by {document.ApprovedBy}"
                : document.Status.ToString(),
        Rationale = document?.Rationale ?? string.Empty,
        ExternalRef = document?.ExternalRef ?? string.Empty,
        Reason = reason
    };

    private static bool MatchesSlot(SupDocument document, string process, AspiceEvidenceSlot slot)
    {
        var processes = document.Processes.Count == 0
            ? (IReadOnlyList<string>)(document.IsWiki ? [] : ["SUP.7"])
            : document.Processes;
        if (!processes.Contains(process, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (document.EvidenceType.Length == 0)
        {
            // Legacy documents declare no evidence type. A plain controlled document
            // also carries its approval and, once released, its release record.
            return slot.EvidenceType switch
            {
                "controlled-document" => true,
                "document-approval" => document.IsApproved,
                "document-release" => document.Status == SupDocumentStatus.Released,
                _ => false
            };
        }

        return string.Equals(slot.EvidenceType, document.EvidenceType, StringComparison.OrdinalIgnoreCase);
    }
}
