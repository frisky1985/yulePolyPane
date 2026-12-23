using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Traceability;

public enum TraceLinkDecisionKind
{
    Accepted,
    Retracted
}

/// <summary>
/// A reviewer decision about a suspect or unwanted relation. Decisions live next to
/// the snapshot instead of inside the Markdown, so source documents are never rewritten.
/// </summary>
public sealed record TraceLinkDecision
{
    public required string From { get; init; }
    public required string To { get; init; }
    public required TraceRelationKind Kind { get; init; }
    public required TraceLinkDecisionKind Decision { get; init; }

    /// <summary>The upstream revision that was reviewed; empty means "any revision".</summary>
    public string ConfirmedRevision { get; init; } = string.Empty;

    public required DateTimeOffset DecidedAt { get; init; }

    public static string CreateKey(string? from, string? to, TraceRelationKind kind) =>
        $"{TraceIdentity.CreateKey(from)}\u001f{TraceIdentity.CreateKey(to)}\u001f{kind}";
}

public static class TraceLinkDecisions
{
    /// <summary>
    /// Applies reviewer decisions on top of the reconciled graph. Accepting a relation
    /// only holds while the reviewed upstream revision is unchanged; a later edit makes
    /// it suspect again.
    /// </summary>
    public static TraceGraph Apply(TraceGraph graph, IReadOnlyList<TraceLinkDecision>? decisions)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (decisions is null || decisions.Count == 0)
        {
            return graph;
        }

        var byKey = new Dictionary<string, TraceLinkDecision>(StringComparer.Ordinal);
        foreach (var decision in decisions)
        {
            byKey[TraceLinkDecision.CreateKey(decision.From, decision.To, decision.Kind)] = decision;
        }

        var changed = false;
        var relations = new List<TraceRelation>(graph.Relations.Count);
        foreach (var relation in graph.Relations)
        {
            var status = relation.Status;
            if (byKey.TryGetValue(
                    TraceLinkDecision.CreateKey(relation.From, relation.To, relation.Kind),
                    out var decision))
            {
                status = decision.Decision switch
                {
                    TraceLinkDecisionKind.Retracted => TraceLinkStatus.Retracted,
                    TraceLinkDecisionKind.Accepted when IsConfirmed(graph, relation, decision) => TraceLinkStatus.Active,
                    _ => status
                };
            }

            if (status == relation.Status)
            {
                relations.Add(relation);
                continue;
            }

            changed = true;
            relations.Add(relation with { Status = status });
        }

        return changed
            ? new TraceGraph(graph.Nodes, relations, graph.StructuralDiagnostics, graph.InlineReferences)
            : graph;
    }

    private static bool IsConfirmed(TraceGraph graph, TraceRelation relation, TraceLinkDecision decision)
    {
        if (decision.ConfirmedRevision.Length == 0)
        {
            return true;
        }

        return graph.TryGetNode(relation.From, out var upstream) &&
               IsConfirmedAt(decision.ConfirmedRevision, upstream.Revision);
    }

    /// <summary>
    /// A revision is <c>gitHead:contentHash</c> inside a repository and
    /// <c>sha256:contentHash</c> outside it. Only the block content decides whether a
    /// review still holds, so an unrelated commit must not expire every decision.
    /// </summary>
    internal static bool IsConfirmedAt(string confirmedRevision, string nodeRevision)
    {
        if (confirmedRevision.Length == 0)
        {
            return true;
        }

        return string.Equals(confirmedRevision, nodeRevision, StringComparison.Ordinal) ||
               string.Equals(ContentHash(confirmedRevision), ContentHash(nodeRevision), StringComparison.Ordinal);
    }

    private static string ContentHash(string revision)
    {
        var separator = revision.LastIndexOf(':');
        return separator >= 0 ? revision[(separator + 1)..] : revision;
    }
}

/// <summary>Project store for reviewer decisions, kept beside the trace snapshots.</summary>
public sealed class TraceLinkDecisionStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public TraceLinkDecisionStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        FilePath = Path.Combine(
            Path.GetFullPath(projectRoot), ".polypane", "trace", "links.json");
    }

    public string FilePath { get; }

    public static string Serialize(IReadOnlyList<TraceLinkDecision> decisions) =>
        JsonSerializer.Serialize(
            new TraceLinkDecisionFile { Decisions = [.. decisions] },
            SerializerOptions);

    public static IReadOnlyList<TraceLinkDecision> Deserialize(string json)
    {
        var file = JsonSerializer.Deserialize<TraceLinkDecisionFile>(json, SerializerOptions);
        return file?.Decisions ?? [];
    }

    public async Task<IReadOnlyList<TraceLinkDecision>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return [];
            }

            var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            try
            {
                return Deserialize(json);
            }
            catch (JsonException)
            {
                // A damaged decision file must not block scanning; the reviewer can
                // recreate the decisions they still care about.
                return [];
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        IReadOnlyList<TraceLinkDecision> decisions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(FilePath)!;
        var temporaryPath = Path.Combine(directory, $"links-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                    temporaryPath, Serialize(decisions), new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            _gate.Release();
        }
    }

    private sealed record TraceLinkDecisionFile
    {
        public IReadOnlyList<TraceLinkDecision> Decisions { get; init; } = [];
    }
}
