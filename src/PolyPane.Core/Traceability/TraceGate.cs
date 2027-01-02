namespace PolyPane.Core.Traceability;

/// <summary>One thing a pipeline run has to look at, and whether it blocks.</summary>
public sealed record TraceGateFinding(string Code, string Message, bool IsError)
{
    public static TraceGateFinding Error(string code, string message) => new(code, message, true);
    public static TraceGateFinding Warning(string code, string message) => new(code, message, false);
}

public sealed record TraceGateReport
{
    public required string Root { get; init; }
    public required IReadOnlyList<TraceGateFinding> Findings { get; init; }

    /// <summary>Requirement confirmation tally, so a clean run is distinguishable from a blind one.</summary>
    public ReqGenSignatureSummary? RequirementSignatures { get; init; }

    public bool Pass => Findings.All(finding => !finding.IsError);
    public int ErrorCount => Findings.Count(finding => finding.IsError);
    public int WarningCount => Findings.Count(finding => !finding.IsError);
}

/// <summary>
/// The checks a CI job can run without a display: is the audit chain intact, does it still match the
/// anchor that was committed, are approvals signed over the bytes on disk, and does the trace graph
/// still have gaps. Everything here is read-only.
/// </summary>
public static class TraceGate
{
    public static async Task<TraceGateReport> RunAsync(
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var root = Path.GetFullPath(projectRoot);
        var findings = new List<TraceGateFinding>();

        var audit = await new TraceAuditLog(root).VerifyAsync(cancellationToken).ConfigureAwait(false);
        if (!audit.IsValid)
        {
            findings.Add(TraceGateFinding.Error(
                "audit.chain",
                $"The audit chain is broken at entry {audit.BrokenSequence}: {audit.Problem}"));
        }

        var approvals = new TraceApprovalStore(root);
        var trusted = approvals.LoadTrustedKeys();
        var anchors = new TraceAnchorStore(root);
        var entries = (await new TraceAuditLog(root).ReadAsync(int.MaxValue, cancellationToken)
                .ConfigureAwait(false))
            .OrderBy(entry => entry.Sequence)
            .ToList();
        var anchorCheck = TraceAnchorVerifier.Check(anchors.ReadLatest(), entries, trusted);
        switch (anchorCheck.Status)
        {
            case TraceAnchorStatus.Missing:
                findings.Add(TraceGateFinding.Warning("anchor.missing", anchorCheck.Problem));
                break;
            case TraceAnchorStatus.Broken:
            case TraceAnchorStatus.Invalid:
                findings.Add(TraceGateFinding.Error("anchor.broken", anchorCheck.Problem));
                break;
            case TraceAnchorStatus.Unverified:
            case TraceAnchorStatus.Unsigned:
                findings.Add(TraceGateFinding.Warning("anchor.unverified", anchorCheck.Problem));
                break;
        }

        var documents = (await new SupDocumentScanner().ScanAsync(root, cancellationToken).ConfigureAwait(false))
            .Documents;

        // A committed private key is worse than no signature at all: every "verified" claim becomes
        // reproducible by whoever cloned the repository, so it blocks rather than warns.
        var hygiene = await TraceKeyHygiene.CheckAsync(root, cancellationToken).ConfigureAwait(false);
        if (hygiene.IsExposed)
        {
            findings.Add(TraceGateFinding.Error("key.exposed", hygiene.Text));
        }
        else if (hygiene.NeedsIgnore)
        {
            findings.Add(TraceGateFinding.Warning("key.exposed", hygiene.Text));
        }
        foreach (var document in documents)
        {
            if (!document.IsApproved)
            {
                continue;
            }

            string content;
            try
            {
                content = await File.ReadAllTextAsync(document.Source.FilePath, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(TraceGateFinding.Error("document.unreadable", $"{document.Id}: {exception.Message}"));
                continue;
            }

            var check = TraceApprovalVerifier.Check(approvals.ReadLatest(document.Id), content, trusted);
            switch (check.Status)
            {
                case TraceSignatureStatus.Verified:
                    break;
                case TraceSignatureStatus.Missing:
                    findings.Add(TraceGateFinding.Warning(
                        "approval.unsigned",
                        $"{document.Id} is approved without a signature."));
                    break;
                case TraceSignatureStatus.Stale:
                    findings.Add(TraceGateFinding.Error(
                        "approval.stale",
                        $"{document.Id} was edited after approval; the signature no longer covers it."));
                    break;
                case TraceSignatureStatus.Unverified:
                    findings.Add(TraceGateFinding.Warning(
                        "approval.unverified",
                        $"{document.Id}: {check.Problem}"));
                    break;
                case TraceSignatureStatus.Invalid:
                    findings.Add(TraceGateFinding.Error(
                        "approval.invalid",
                        $"{document.Id}: {check.Problem}"));
                    break;
            }
        }

        var scan = await new MarkdownTraceScanner().ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var graph = TraceGraphBuilder.Build(scan);
        var gaps = graph.Diagnostics.Count(diagnostic => TraceGapCodes.IsGap(diagnostic.Code));
        if (gaps > 0)
        {
            findings.Add(TraceGateFinding.Error("trace.gaps", $"{gaps} trace gap(s) remain."));
        }

        var confirmations = await ReqGenGate.RunAsync(root, scan, cancellationToken).ConfigureAwait(false);
        findings.AddRange(confirmations.Findings);

        return new TraceGateReport
        {
            Root = root,
            Findings = findings,
            RequirementSignatures = confirmations.Summary
        };
    }
}
