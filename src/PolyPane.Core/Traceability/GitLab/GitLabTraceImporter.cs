using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

public sealed record GitLabImportResult
{
    public required TraceScanResult Scan { get; init; }
    public IReadOnlyList<GitLabMergeRequestRecord> MergeRequests { get; init; } = [];
    public IReadOnlyDictionary<long, TraceDeclaration> IssueDeclarations { get; init; } =
        new Dictionary<long, TraceDeclaration>();
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Issues mapped in this run (cache misses).</summary>
    public int Mapped { get; init; }

    /// <summary>Issues reused from the snapshot because their content did not change.</summary>
    public int Unchanged { get; init; }

    /// <summary>Issues that carry a mapped kind (whether or not their content changed).</summary>
    public int Considered { get; init; }
}

/// <summary>
/// Turns GitLab issues, their links and merged merge requests into trace declarations.
/// Identity comes from a label, the kind from a label mapping, and code units from merge
/// request IIDs; nothing is guessed from the issue number.
/// </summary>
public sealed class GitLabTraceImporter
{
    private static readonly Regex ClosingReference = new(
        @"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?|implement(?:s|ed)?)\b[^\n#]{0,40}?#(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ProcessToken = new(
        @"^[A-Za-z]{2,4}\.\d$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly char[] ProcessSeparators = [',', ';', '，', '；', '/'];

    public GitLabImportResult Build(
        GitLabProjectConfig config,
        IReadOnlyList<GitLabIssueInput> issues,
        IReadOnlyList<GitLabMergeRequestRecord> mergeRequests,
        GitLabSyncState? cache = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(mergeRequests);

        var diagnostics = new List<TraceDiagnostic>();
        var identities = ReadIdentities(config, issues, diagnostics);
        var declarations = new List<TraceDeclaration>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var firstSeen = new Dictionary<string, TraceSourceLocation>(StringComparer.Ordinal);
        var issueDeclarations = new Dictionary<long, TraceDeclaration>();
        var pending = new List<IssueIdentity>();

        var mapped = 0;
        var unchanged = 0;

        foreach (var identity in identities.Values.OrderBy(item => item.Iid))
        {
            var key = TraceIdentity.CreateKey(identity.Id);
            if (!firstSeen.TryAdd(key, SourceFor(config, identity.Iid)))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DuplicateId,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = identity.Id,
                    Source = SourceFor(config, identity.Iid),
                    Message = $"Business code '{identity.Id}' is bound more than once " +
                              $"({firstSeen[key].DisplayName} and {SourceFor(config, identity.Iid).DisplayName}); keeping the first issue."
                });
                continue;
            }

            var fingerprint = GitLabSyncState.ComputeFingerprint(config, identity.Input.Issue);
            var reused = cache?.TryReuse(identity.Iid, fingerprint);
            if (reused is not null)
            {
                unchanged++;
                index[key] = declarations.Count;
                declarations.Add(reused);
                continue;
            }

            pending.Add(identity);
        }

        foreach (var identity in pending)
        {
            var key = TraceIdentity.CreateKey(identity.Id);
            var declaration = MapIssue(config, identity, diagnostics);
            mapped++;
            index[key] = declarations.Count;
            declarations.Add(declaration);
        }

        ApplyLinks(config, identities, declarations, index, diagnostics);

        foreach (var pair in identities)
        {
            if (index.TryGetValue(TraceIdentity.CreateKey(pair.Value.Id), out var position))
            {
                issueDeclarations[pair.Key] = declarations[position];
            }
        }

        var codeUnits = new List<TraceDeclaration>();
        foreach (var mergeRequest in mergeRequests)
        {
            if (config.OnlyMergedMergeRequests && !mergeRequest.IsMerged)
            {
                continue;
            }

            var codeUnitId = config.CodeUnitPrefix + mergeRequest.Iid.ToString(CultureInfo.InvariantCulture);
            if (!TryAddCodeUnit(config, codeUnitId, mergeRequest, declarations, index, diagnostics, codeUnits))
            {
                continue;
            }

            var references = ExtractIssueReferences(mergeRequest);
            foreach (var iid in references)
            {
                if (!identities.TryGetValue(iid, out var issue))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.DanglingTarget,
                        Severity = TraceDiagnosticSeverity.Warning,
                        Message = $"Merge request !{mergeRequest.Iid} references issue #{iid}, which is not part of the graph."
                    });
                    continue;
                }

                AddImplements(declarations, index, issue, codeUnitId);
                foreach (var unit in codeUnits)
                {
                    AddImplements(declarations, index, issue, unit.Id);
                }
            }
        }

        // The cache must see the declarations after merge-request links were attached,
        // otherwise a reused declaration would lose its Implements edges on the next run.
        foreach (var pair in issueDeclarations)
        {
            cache?.StoreDeclaration(pair.Key, FindById(declarations, index, pair.Value));
        }

        var scanRevision = ComputeScanRevision(issues, mergeRequests);
        return new GitLabImportResult
        {
            Scan = new TraceScanResult
            {
                RootPath = $"gitlab://{config.Project}",
                Revision = scanRevision,
                Declarations = declarations,
                Diagnostics = diagnostics
            },
            MergeRequests = mergeRequests,
            IssueDeclarations = issueDeclarations,
            Mapped = mapped,
            Unchanged = unchanged,
            Considered = identities.Count
        };
    }

    private static Dictionary<long, IssueIdentity> ReadIdentities(
        GitLabProjectConfig config,
        IReadOnlyList<GitLabIssueInput> issues,
        List<TraceDiagnostic> diagnostics)
    {
        var identities = new Dictionary<long, IssueIdentity>();
        foreach (var input in issues)
        {
            var iid = GitLabJson.ReadLong(input.Issue, "iid");
            if (iid <= 0)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidJson,
                    Severity = TraceDiagnosticSeverity.Warning,
                    Message = "A GitLab issue payload has no numeric iid and was skipped."
                });
                continue;
            }

            var labels = GitLabJson.ReadLabels(input.Issue);
            var kind = ResolveKind(labels, config.Kinds);
            if (kind is null)
            {
                // The project may track many issues that are not traceability items.
                continue;
            }

            var id = ResolveId(labels, config.IdLabelPrefix);
            if (id.Length == 0)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.MissingId,
                    Severity = TraceDiagnosticSeverity.Error,
                    Source = SourceFor(config, iid),
                    Message = $"GitLab issue #{iid} is mapped to '{kind}' but carries no label starting with '{config.IdLabelPrefix}'."
                });
                continue;
            }

            identities[iid] = new IssueIdentity(iid, id, kind.Value, labels, input);
        }

        return identities;
    }

    private static TraceDeclaration MapIssue(
        GitLabProjectConfig config,
        IssueIdentity identity,
        List<TraceDiagnostic> diagnostics)
    {
        var source = SourceFor(config, identity.Iid);
        var processes = ReadProcesses(identity.Labels, identity.Id, source, diagnostics);
        var attributes = ReadAttributes(config.AttributeLabels, identity.Labels, identity.Id, source, diagnostics);
        var title = GitLabJson.ReadString(identity.Input.Issue, "title");
        return new TraceDeclaration
        {
            Id = identity.Id,
            Kind = identity.Kind,
            Title = string.IsNullOrWhiteSpace(title) ? identity.Id : title.Trim(),
            Processes = processes,
            Attributes = attributes,
            Links = [],
            Source = source,
            Revision = CreateRevision(identity.Input.Issue)
        };
    }

    /// <summary>
    /// Links are applied after every declaration exists, because a reciprocal GitLab link
    /// (<c>is_blocked_by</c>) produces an edge that starts at the other issue.
    /// </summary>
    private static void ApplyLinks(
        GitLabProjectConfig config,
        IReadOnlyDictionary<long, IssueIdentity> identities,
        List<TraceDeclaration> declarations,
        Dictionary<string, int> index,
        List<TraceDiagnostic> diagnostics)
    {
        foreach (var identity in identities.Values.OrderBy(item => item.Iid))
        {
            var source = SourceFor(config, identity.Iid);
            foreach (var link in identity.Input.Links)
            {
                var targetIid = GitLabJson.ReadLong(link, "iid");
                if (!identities.TryGetValue(targetIid, out var target))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.DanglingTarget,
                        Severity = TraceDiagnosticSeverity.Warning,
                        NodeId = identity.Id,
                        Source = source,
                        Message = $"Issue '{identity.Id}' links to issue #{targetIid}, which is not part of the graph."
                    });
                    continue;
                }

                var type = GitLabJson.ReadString(link, "link_type") ?? "relates_to";
                if (!TryResolveRelation(config, identity.Kind, target.Kind, type, out var relation, out var reversed))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.UnknownRelationKind,
                        Severity = TraceDiagnosticSeverity.Warning,
                        NodeId = identity.Id,
                        Source = source,
                        Message = $"Issue link '{identity.Id}' --{type}--> '{target.Id}' has no declared or inferable trace relation."
                    });
                    continue;
                }

                var from = reversed ? target.Id : identity.Id;
                var to = reversed ? identity.Id : target.Id;
                if (TraceIdentity.IsSameId(from, to) ||
                    !index.TryGetValue(TraceIdentity.CreateKey(from), out var position))
                {
                    continue;
                }

                var declaration = declarations[position];
                if (declaration.Links.Any(item =>
                        item.Kind == relation && TraceIdentity.IsSameId(item.Target, to)))
                {
                    continue;
                }

                declarations[position] = declaration with
                {
                    Links = [.. declaration.Links, new TraceLinkDeclaration(relation, to)]
                };
            }
        }
    }

    private static bool TryAddCodeUnit(
        GitLabProjectConfig config,
        string codeUnitId,
        GitLabMergeRequestRecord mergeRequest,
        List<TraceDeclaration> declarations,
        Dictionary<string, int> index,
        List<TraceDiagnostic> diagnostics,
        List<TraceDeclaration> added)
    {
        added.Clear();
        var key = TraceIdentity.CreateKey(codeUnitId);
        if (index.ContainsKey(key))
        {
            diagnostics.Add(new TraceDiagnostic
            {
                Code = TraceDiagnosticCode.DuplicateId,
                Severity = TraceDiagnosticSeverity.Error,
                NodeId = codeUnitId,
                Message = $"Merge request !{mergeRequest.Iid} maps to '{codeUnitId}', which is already used by another item."
            });
            return false;
        }

        var unit = new TraceDeclaration
        {
            Id = codeUnitId,
            Kind = TraceNodeKind.CodeUnit,
            Title = string.IsNullOrWhiteSpace(mergeRequest.Title) ? codeUnitId : mergeRequest.Title.Trim(),
            Processes = [],
            Attributes = ReadMergeRequestAttributes(mergeRequest),
            Links = [],
            Source = new TraceSourceLocation(
                $"gitlab://{config.Project}/-/merge_requests/{mergeRequest.Iid.ToString(CultureInfo.InvariantCulture)}",
                1),
            Revision = $"gitlab:{mergeRequest.Sha}"
        };
        index[key] = declarations.Count;
        declarations.Add(unit);

        if (!config.IncludeCommits)
        {
            return true;
        }

        foreach (var commit in mergeRequest.Commits)
        {
            var shortSha = commit.Sha.Length > 8 ? commit.Sha[..8] : commit.Sha;
            if (shortSha.Length == 0)
            {
                continue;
            }

            var commitId = config.CommitPrefix + shortSha;
            var commitKey = TraceIdentity.CreateKey(commitId);
            if (!index.TryAdd(commitKey, declarations.Count))
            {
                continue;
            }

            var declaration = new TraceDeclaration
            {
                Id = commitId,
                Kind = TraceNodeKind.CodeUnit,
                Title = string.IsNullOrWhiteSpace(commit.Title) ? commitId : commit.Title.Trim(),
                Processes = [],
                Attributes = ReadCommitAttributes(commit),
                Links = [],
                Source = new TraceSourceLocation(
                    commit.WebUrl ?? $"gitlab://{config.Project}/-/commit/{commit.Sha}",
                    1),
                Revision = $"gitlab:{commit.Sha}"
            };
            declarations.Add(declaration);
            added.Add(declaration);
        }

        return true;
    }

    private static void AddImplements(
        List<TraceDeclaration> declarations,
        Dictionary<string, int> index,
        IssueIdentity issue,
        string codeUnitId)
    {
        var key = TraceIdentity.CreateKey(issue.Id);
        if (!index.TryGetValue(key, out var position))
        {
            return;
        }

        var declaration = declarations[position];
        if (declaration.Links.Any(link =>
                link.Kind == TraceRelationKind.Implements && TraceIdentity.IsSameId(link.Target, codeUnitId)))
        {
            return;
        }

        declarations[position] = declaration with
        {
            Links = [.. declaration.Links, new TraceLinkDeclaration(TraceRelationKind.Implements, codeUnitId)]
        };
    }

    private static TraceDeclaration FindById(
        List<TraceDeclaration> declarations,
        Dictionary<string, int> index,
        TraceDeclaration original)
    {
        var key = TraceIdentity.CreateKey(original.Id);
        return index.TryGetValue(key, out var position) ? declarations[position] : original;
    }

    private static IReadOnlyList<string> ReadProcesses(
        IReadOnlyList<string> labels,
        string id,
        TraceSourceLocation source,
        List<TraceDiagnostic> diagnostics)
    {
        var processes = new List<string>();
        foreach (var label in labels)
        {
            foreach (var part in label.Split(ProcessSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TraceProcessValues.IsKnown(part))
                {
                    var canonical = TraceProcessValues.Canonicalize(part);
                    if (!processes.Contains(canonical, StringComparer.Ordinal))
                    {
                        processes.Add(canonical);
                    }

                    continue;
                }

                if (ProcessToken.IsMatch(part))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.UnknownProcess,
                        Severity = TraceDiagnosticSeverity.Warning,
                        NodeId = id,
                        Source = source,
                        Message = $"'{id}' references the unknown process area '{part}' through label '{label}'."
                    });
                }
            }
        }

        return processes;
    }

    private static IReadOnlyList<TraceAttribute> ReadAttributes(
        IReadOnlyDictionary<string, string> mapping,
        IReadOnlyList<string> labels,
        string id,
        TraceSourceLocation source,
        List<TraceDiagnostic> diagnostics)
    {
        if (mapping.Count == 0)
        {
            return [];
        }

        var attributes = new List<TraceAttribute>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in mapping)
        {
            var name = TraceAttributeNames.Normalize(pair.Key);
            if (name.Length == 0 || !seen.Add(name) || string.IsNullOrWhiteSpace(pair.Value))
            {
                continue;
            }

            var label = labels.FirstOrDefault(candidate =>
                candidate.StartsWith(pair.Value, StringComparison.OrdinalIgnoreCase));
            if (label is null)
            {
                continue;
            }

            var value = label[pair.Value.Length..].Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (!TraceAttributeNames.IsKnownValue(name, value))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidAttributeValue,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = id,
                    Source = source,
                    Message = $"Node '{id}' uses the unsupported {name} value '{value}' from label '{label}'."
                });
            }

            attributes.Add(new TraceAttribute { Name = name, Value = value });
        }

        return attributes;
    }

    private static IReadOnlyList<TraceAttribute> ReadMergeRequestAttributes(GitLabMergeRequestRecord mergeRequest)
    {
        var attributes = new List<TraceAttribute>();
        Add(attributes, "gitlab_sha", mergeRequest.Sha);
        Add(attributes, "gitlab_state", mergeRequest.State);
        Add(
            attributes,
            "gitlab_merged_at",
            mergeRequest.MergedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Add(attributes, "gitlab_pipeline", mergeRequest.Pipeline);
        Add(attributes, "gitlab_branch", mergeRequest.Branch);
        Add(attributes, TraceAttributeNames.Owner, mergeRequest.Author);
        return attributes;
    }

    private static IReadOnlyList<TraceAttribute> ReadCommitAttributes(GitLabCommitRecord commit)
    {
        var attributes = new List<TraceAttribute>();
        Add(attributes, "gitlab_sha", commit.Sha);
        Add(
            attributes,
            "gitlab_committed_at",
            commit.CommittedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Add(attributes, TraceAttributeNames.Owner, commit.Author);
        return attributes;
    }

    private static void Add(List<TraceAttribute> attributes, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            attributes.Add(new TraceAttribute { Name = name, Value = value.Trim() });
        }
    }

    /// <summary>
    /// Declared link rules win. An <c>is_blocked_by</c> link reuses the <c>blocks</c> rule
    /// with the direction reversed, because GitLab stores both sides of the same link.
    /// </summary>
    private static bool TryResolveRelation(
        GitLabProjectConfig config,
        TraceNodeKind declaring,
        TraceNodeKind linked,
        string linkType,
        out TraceRelationKind relation,
        out bool reversed)
    {
        foreach (var rule in config.Links)
        {
            if (string.Equals(rule.Type, linkType, StringComparison.OrdinalIgnoreCase))
            {
                relation = rule.Relation;
                reversed = false;
                return true;
            }
        }

        if (string.Equals(linkType, "is_blocked_by", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var rule in config.Links)
            {
                if (string.Equals(rule.Type, "blocks", StringComparison.OrdinalIgnoreCase))
                {
                    relation = rule.Relation;
                    reversed = true;
                    return true;
                }
            }
        }

        if (TryInferRelation(declaring, linked, out relation))
        {
            reversed = false;
            return true;
        }

        if (TryInferRelation(linked, declaring, out relation))
        {
            reversed = true;
            return true;
        }

        relation = default;
        reversed = false;
        return false;
    }

    private static bool TryInferRelation(TraceNodeKind from, TraceNodeKind to, out TraceRelationKind relation)
    {
        if (IsTestKind(to) && IsVerifiedBySource(from))
        {
            relation = TraceRelationKind.VerifiedBy;
            return true;
        }

        if ((from == TraceNodeKind.SoftwareRequirement &&
             to is TraceNodeKind.SoftwareArchitecture or TraceNodeKind.SoftwareDetailedDesign or TraceNodeKind.CodeUnit) ||
            (from == TraceNodeKind.SoftwareArchitecture &&
             to is TraceNodeKind.SoftwareDetailedDesign or TraceNodeKind.CodeUnit) ||
            (from == TraceNodeKind.SoftwareDetailedDesign && to == TraceNodeKind.CodeUnit))
        {
            relation = TraceRelationKind.Implements;
            return true;
        }

        if ((from == TraceNodeKind.SystemRequirement &&
             to is TraceNodeKind.SystemArchitecture or TraceNodeKind.SoftwareArchitecture) ||
            (from == TraceNodeKind.SystemArchitecture &&
             to is TraceNodeKind.SystemArchitecture or TraceNodeKind.SoftwareArchitecture))
        {
            relation = TraceRelationKind.AllocatedTo;
            return true;
        }

        if ((from == TraceNodeKind.SoftwareRequirement && to == TraceNodeKind.SystemRequirement) ||
            (from == TraceNodeKind.SystemRequirement && to == TraceNodeKind.StakeholderRequirement))
        {
            relation = TraceRelationKind.Refines;
            return true;
        }

        if (from is TraceNodeKind.Problem or TraceNodeKind.ChangeRequest &&
            to is not (TraceNodeKind.Problem or TraceNodeKind.ChangeRequest))
        {
            relation = TraceRelationKind.Affects;
            return true;
        }

        relation = default;
        return false;
    }

    private static bool IsVerifiedBySource(TraceNodeKind kind) => kind is
        TraceNodeKind.SystemRequirement or
        TraceNodeKind.SystemArchitecture or
        TraceNodeKind.SoftwareRequirement or
        TraceNodeKind.SoftwareArchitecture or
        TraceNodeKind.SoftwareDetailedDesign or
        TraceNodeKind.HardwareRequirement or
        TraceNodeKind.HardwareArchitecture or
        TraceNodeKind.CodeUnit;

    private static bool IsTestKind(TraceNodeKind kind) => kind is
        TraceNodeKind.UnitTest or
        TraceNodeKind.SoftwareIntegrationTest or
        TraceNodeKind.SoftwareQualificationTest or
        TraceNodeKind.SystemIntegrationTest or
        TraceNodeKind.SystemQualificationTest or
        TraceNodeKind.HardwareQualificationTest;

    internal static string ResolveId(IReadOnlyList<string> labels, string prefix)
    {
        foreach (var label in labels)
        {
            if (label.Length > prefix.Length &&
                label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var id = TraceIdentity.Normalize(label[prefix.Length..]);
                if (id.Length > 0)
                {
                    return id;
                }
            }
        }

        return string.Empty;
    }

    internal static TraceNodeKind? ResolveKind(
        IReadOnlyList<string> labels,
        IReadOnlyList<GitLabLabelKind> mappings)
    {
        foreach (var mapping in mappings)
        {
            if (labels.Contains(mapping.Label, StringComparer.OrdinalIgnoreCase))
            {
                return mapping.Kind;
            }
        }

        return null;
    }

    internal static IReadOnlyList<long> ExtractIssueReferences(GitLabMergeRequestRecord mergeRequest)
    {
        var text = string.Join('\n', mergeRequest.Title, mergeRequest.Description ?? string.Empty);
        var references = new List<long>();
        foreach (Match match in ClosingReference.Matches(text))
        {
            if (long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iid) &&
                iid > 0 &&
                !references.Contains(iid))
            {
                references.Add(iid);
            }
        }

        return references;
    }

    private static TraceSourceLocation SourceFor(GitLabProjectConfig config, long iid) =>
        new($"gitlab://{config.Project}/-/issues/{iid.ToString(CultureInfo.InvariantCulture)}", 1);

    private static string CreateRevision(JsonElement issue)
    {
        var raw = issue.ValueKind == JsonValueKind.Undefined ? "{}" : issue.GetRawText();
        return $"gitlab:{Hash(raw)}";
    }

    private static string ComputeScanRevision(
        IReadOnlyList<GitLabIssueInput> issues,
        IReadOnlyList<GitLabMergeRequestRecord> mergeRequests)
    {
        var parts = issues
            .Select(input => string.Create(
                CultureInfo.InvariantCulture,
                $"issue:{GitLabJson.ReadLong(input.Issue, "iid")}:{GitLabJson.ReadString(input.Issue, "updated_at")}"))
            .Concat(mergeRequests.Select(request => string.Create(
                CultureInfo.InvariantCulture,
                $"mr:{request.Iid}:{request.Sha}:{request.State}")))
            .OrderBy(value => value, StringComparer.Ordinal);
        return $"gitlab:{Hash(string.Join('\n', parts))}";
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record IssueIdentity(
        long Iid,
        string Id,
        TraceNodeKind Kind,
        IReadOnlyList<string> Labels,
        GitLabIssueInput Input);
}
