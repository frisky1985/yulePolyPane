using System.Globalization;

namespace PolyPane.Core.Traceability;

public enum SupDocumentTransition
{
    SubmitForReview,
    ReturnToDraft,
    Approve,
    Release,
    Obsolete
}

public sealed record SupDocumentTransitionResult(
    bool Allowed,
    SupDocumentStatus From,
    SupDocumentStatus To,
    IReadOnlyList<string> Problems,
    SupDocument? Document);

/// <summary>
/// Guards the SUP.7 document lifecycle: Draft → In review → Approved → Released →
/// Obsolete, with an explicit return to draft for rejected reviews. The tool records
/// declared actors and timestamps; in local mode they are declarations, not an
/// authenticated identity, and no review or approval is invented.
/// </summary>
public static class SupDocumentLifecycle
{
    public const string LocalApprovalNotice =
        "Local mode records a declared reviewer. It is not an authenticated identity.";

    private static readonly Dictionary<(SupDocumentStatus From, SupDocumentTransition Transition), SupDocumentStatus>
        Transitions = new()
        {
            [(SupDocumentStatus.Draft, SupDocumentTransition.SubmitForReview)] = SupDocumentStatus.InReview,
            [(SupDocumentStatus.InReview, SupDocumentTransition.ReturnToDraft)] = SupDocumentStatus.Draft,
            [(SupDocumentStatus.InReview, SupDocumentTransition.Approve)] = SupDocumentStatus.Approved,
            [(SupDocumentStatus.Approved, SupDocumentTransition.Release)] = SupDocumentStatus.Released,
            [(SupDocumentStatus.Approved, SupDocumentTransition.Obsolete)] = SupDocumentStatus.Obsolete,
            [(SupDocumentStatus.Released, SupDocumentTransition.Obsolete)] = SupDocumentStatus.Obsolete
        };

    public static IReadOnlyList<SupDocumentTransition> AllowedTransitions(SupDocumentStatus status) =>
        [.. Transitions.Keys
            .Where(key => key.From == status)
            .Select(key => key.Transition)
            .OrderBy(transition => transition)];

    public static string Label(SupDocumentTransition transition) => transition switch
    {
        SupDocumentTransition.SubmitForReview => "Submit for review",
        SupDocumentTransition.ReturnToDraft => "Return to draft",
        SupDocumentTransition.Approve => "Approve",
        SupDocumentTransition.Release => "Release",
        _ => "Obsolete"
    };

    public static SupDocumentTransitionResult Apply(
        SupDocument document,
        SupDocumentTransition transition,
        string actor,
        string approvalId,
        string approvedAt)
    {
        ArgumentNullException.ThrowIfNull(document);
        var problems = new List<string>();
        if (!Transitions.TryGetValue((document.Status, transition), out var target))
        {
            problems.Add(
                $"Document '{document.Id}' is {document.Status} and cannot {Label(transition).ToLowerInvariant()}.");
            return new SupDocumentTransitionResult(false, document.Status, document.Status, problems, null);
        }

        var trimmedActor = actor?.Trim() ?? string.Empty;
        if (trimmedActor.Length == 0)
        {
            problems.Add("An actor is required so the transition can be audited.");
        }

        var trimmedApprovalId = approvalId?.Trim() ?? string.Empty;
        var trimmedApprovedAt = approvedAt?.Trim() ?? string.Empty;
        if (transition == SupDocumentTransition.Approve)
        {
            if (trimmedApprovalId.Length == 0)
            {
                problems.Add("An approval reference is required before a document can be approved.");
            }

            if (!DateTimeOffset.TryParse(
                    trimmedApprovedAt,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces,
                    out _))
            {
                problems.Add("An ISO-8601 approval time is required before a document can be approved.");
            }
        }

        if (problems.Count > 0)
        {
            return new SupDocumentTransitionResult(false, document.Status, document.Status, problems, null);
        }

        var updated = document with
        {
            Status = target,
            ApprovedBy = transition switch
            {
                SupDocumentTransition.Approve => trimmedActor,
                SupDocumentTransition.ReturnToDraft => string.Empty,
                _ => document.ApprovedBy
            },
            ApprovedAt = transition switch
            {
                SupDocumentTransition.Approve => trimmedApprovedAt,
                SupDocumentTransition.ReturnToDraft => string.Empty,
                _ => document.ApprovedAt
            },
            ApprovalId = transition switch
            {
                SupDocumentTransition.Approve => trimmedApprovalId,
                SupDocumentTransition.ReturnToDraft => string.Empty,
                _ => document.ApprovalId
            }
        };
        return new SupDocumentTransitionResult(true, document.Status, target, problems, updated);
    }

    /// <summary>Fields the markdown editor must write for a transition.</summary>
    public static IReadOnlyDictionary<string, string?> Fields(SupDocument updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["status"] = updated.Status.ToString(),
            ["approvedBy"] = updated.ApprovedBy,
            ["approvedAt"] = updated.ApprovedAt,
            ["approvalId"] = updated.ApprovalId
        };
    }
}
