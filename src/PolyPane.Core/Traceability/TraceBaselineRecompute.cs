namespace PolyPane.Core.Traceability;

public sealed record TraceBaselineRecomputeResult(
    bool IsConsistent,
    IReadOnlyList<string> Problems,
    IReadOnlyList<TraceProcessEvidenceEntry> ReplayedEvidence);

/// <summary>
/// Replays a frozen baseline with the configuration stored inside it. It never reads
/// the current workspace, so a later rule or policy edit cannot change the replay,
/// and it reports each mismatch instead of silently accepting it.
/// </summary>
public static class TraceBaselineRecompute
{
    public static TraceBaselineRecomputeResult Verify(TraceBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var problems = new List<string>();
        if (!TraceBaselineHasher.Verify(baseline))
        {
            problems.Add($"Baseline '{baseline.BaselineId}' failed its digest, context hash or content hash check.");
        }

        VerifyProcesses(baseline, problems);

        IReadOnlyList<TraceProcessEvidenceEntry> replayed = [];
        if (baseline.ExecutionContext is { } context)
        {
            var policy = TraceEvidencePolicy.Parse(context.EvidencePolicyJson);
            if (!policy.IsValid)
            {
                problems.AddRange(policy.Diagnostics.Select(diagnostic => diagnostic.Message));
            }

            var missingSlots = baseline.ProcessEvidence
                .Select(entry => entry.SlotId)
                .Where(slotId => Aspice31EvidenceCatalog.FindSlot(slotId) is null)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (missingSlots.Count > 0)
            {
                problems.Add(
                    $"Baseline '{baseline.BaselineId}' references slot(s) this build no longer defines: " +
                    string.Join(", ", missingSlots));
            }

            replayed = TraceProcessEvidence.Evaluate(baseline.Documents, policy.Policy);
            VerifyEvidence(baseline, replayed, problems);
        }
        else if (baseline.ProcessEvidence.Count > 0)
        {
            problems.Add(
                $"Baseline '{baseline.BaselineId}' stores process evidence without an execution context and cannot be replayed.");
        }

        return new TraceBaselineRecomputeResult(problems.Count == 0, problems, replayed);
    }

    private static void VerifyProcesses(TraceBaseline baseline, List<string> problems)
    {
        var replayed = TraceAssurance.Assess(baseline.ToGraph()).Processes
            .ToDictionary(process => process.Process, StringComparer.OrdinalIgnoreCase);
        foreach (var stored in baseline.Processes)
        {
            if (!replayed.TryGetValue(stored.Process, out var current))
            {
                problems.Add($"Process '{stored.Process}' cannot be replayed from the frozen graph.");
                continue;
            }

            if (stored.Status != current.Status ||
                stored.NodeCount != current.NodeCount ||
                stored.GapCount != current.GapCount ||
                stored.SuspectCount != current.SuspectCount ||
                stored.ErrorCount != current.ErrorCount)
            {
                problems.Add(
                    $"Process '{stored.Process}' replay differs: " +
                    $"stored {stored.Status}/{stored.NodeCount} items/{stored.GapCount} gaps/" +
                    $"{stored.SuspectCount} suspect/{stored.ErrorCount} errors, " +
                    $"replayed {current.Status}/{current.NodeCount} items/{current.GapCount} gaps/" +
                    $"{current.SuspectCount} suspect/{current.ErrorCount} errors.");
            }
        }
    }

    private static void VerifyEvidence(
        TraceBaseline baseline,
        IReadOnlyList<TraceProcessEvidenceEntry> replayed,
        List<string> problems)
    {
        var stored = baseline.ProcessEvidence
            .ToDictionary(entry => entry.SlotId, StringComparer.Ordinal);
        var current = replayed
            .ToDictionary(entry => entry.SlotId, StringComparer.Ordinal);
        foreach (var slotId in stored.Keys.Union(current.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!stored.TryGetValue(slotId, out var saved))
            {
                problems.Add($"Evidence slot '{slotId}' was not stored but replays as '{current[slotId].State}'.");
                continue;
            }

            if (!current.TryGetValue(slotId, out var now))
            {
                problems.Add($"Evidence slot '{slotId}' was stored as '{saved.State}' but is not in the catalog.");
                continue;
            }

            if (saved.State != now.State ||
                !string.Equals(saved.DocumentId, now.DocumentId, StringComparison.OrdinalIgnoreCase) ||
                saved.Required != now.Required)
            {
                problems.Add(
                    $"Evidence slot '{slotId}' replay differs: stored {saved.State}/{saved.DocumentId}/required={saved.Required}, " +
                    $"replayed {now.State}/{now.DocumentId}/required={now.Required}.");
            }
        }
    }
}
