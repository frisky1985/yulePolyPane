using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

public static class ReqGenSessionSchema
{
    public const string Current = "polypane.reqgen.session/1";
}

public static class ReqGenCandidateStates
{
    public const string Draft = "draft";
    public const string Ready = "ready";
    public const string Confirmed = "confirmed";
    public const string Rejected = "rejected";
}

/// <summary>One turn of the dialogue: what the assistant said, when, and with which model and template.</summary>
public sealed record ReqGenTurn
{
    /// <summary><c>user</c> or <c>assistant</c>.</summary>
    public required string Role { get; init; }

    public required string At { get; init; }

    /// <summary><c>ask</c>, <c>propose</c>, <c>summary</c>, <c>note</c> or <c>manual</c>.</summary>
    public required string Action { get; init; }

    public string Model { get; init; } = string.Empty;
    public string TemplateVersion { get; init; } = string.Empty;

    /// <summary>Hash of the raw model output or of the manual entry.</summary>
    public string ContentHash { get; init; } = string.Empty;

    /// <summary>Question, summary or note text; never the whole prompt.</summary>
    public string Text { get; init; } = string.Empty;
}

/// <summary>A requirement candidate as it stands after the last turn. Slots only, no file yet.</summary>
public sealed record ReqGenCandidate
{
    public required ReqGenSlots Slots { get; init; }
    public string State { get; init; } = ReqGenCandidateStates.Draft;
    public int Turn { get; init; }

    /// <summary>Hash of the slots the candidate carries, using the same function the confirmation records.</summary>
    public string ContentHash { get; init; } = string.Empty;

    /// <summary>Links the model suggested; a person still has to keep them in the review panel.</summary>
    public IReadOnlyList<string> SuggestedLinks { get; init; } = [];
}

/// <summary>
/// One elicitation session: the fixed frame (process, item kind, parents), the turns, and the current
/// candidate. Sessions are working state, not evidence — the record written by the confirmation is
/// what a reviewer reads (spec §5.1).
/// </summary>
public sealed record ReqGenSession
{
    public string Schema { get; init; } = ReqGenSessionSchema.Current;
    public required string SessionId { get; init; }
    public required string CreatedAt { get; init; }
    public string CreatedBy { get; init; } = string.Empty;
    public string Process { get; init; } = string.Empty;
    public TraceNodeKind ItemKind { get; init; } = TraceNodeKind.SystemRequirement;
    public IReadOnlyList<string> Parents { get; init; } = [];

    public string Model { get; init; } = "manual";
    public string TemplateVersion { get; init; } = ReqGenPrompt.TemplateVersion;
    public IReadOnlyList<ReqGenTurn> Turns { get; init; } = [];
    public IReadOnlyList<ReqGenCandidate> Candidates { get; init; } = [];

    [JsonIgnore]
    public ReqGenCandidate? Candidate => Candidates.Count == 0 ? null : Candidates[^1];

    public static ReqGenCandidate EmptyCandidate(ReqGenSession session) => new()
    {
        Slots = new ReqGenSlots
        {
            Id = string.Empty,
            Kind = session.ItemKind,
            Process = session.Process,
            Links = session.Parents
        }
    };
}

/// <summary>
/// Sessions live under <c>.polypane/trace/reqgen/sessions/&lt;sessionId&gt;.json</c>. Unlike the evidence
/// records these are working documents: they are rewritten turn by turn, and the default project
/// policy is to keep them out of the commit (spec §5.1).
/// </summary>
public sealed class ReqGenSessionStore
{
    public const string FolderName = "sessions";

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates =
        new(StringComparer.Ordinal);

    private static readonly Regex SessionIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9-]{0,79}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _projectRoot;

    public ReqGenSessionStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
        FolderPath = Path.Combine(_projectRoot, ".polypane", "trace", ReqGenStore.FolderName, FolderName);
    }

    public string FolderPath { get; }

    public string PathOf(string sessionId) => Path.Combine(FolderPath, RequireSessionId(sessionId) + ".json");

    public async Task SaveAsync(ReqGenSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!string.Equals(session.Schema, ReqGenSessionSchema.Current, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Sessions must use schema '{ReqGenSessionSchema.Current}'.",
                nameof(session));
        }

        var path = PathOf(session.SessionId);
        var gate = FileGates.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(FolderPath);
            var json = JsonSerializer.Serialize(session, ReqGenJson.Options) + "\n";
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, json, ReqGenJson.Utf8, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ReqGenSession?> LoadAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var path = PathOf(sessionId);
        if (!File.Exists(path))
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(path, text);
    }

    public async Task<IReadOnlyList<ReqGenSession>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(FolderPath))
        {
            return [];
        }

        var sessions = new List<ReqGenSession>();
        foreach (var file in Directory
                     .EnumerateFiles(FolderPath, "*.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            sessions.Add(Parse(file, await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)));
        }

        return sessions;
    }

    private static ReqGenSession Parse(string path, string text)
    {
        ReqGenSession? session;
        try
        {
            session = JsonSerializer.Deserialize<ReqGenSession>(text, ReqGenJson.Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} is not a valid {ReqGenSessionSchema.Current} session: {exception.Message}",
                exception);
        }

        if (session is null)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} contains no session.");
        }

        if (!string.Equals(session.Schema, ReqGenSessionSchema.Current, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} declares the unsupported schema '{session.Schema}'.");
        }

        return session;
    }

    private static string RequireSessionId(string sessionId)
    {
        var value = sessionId?.Trim() ?? string.Empty;
        if (!SessionIdPattern.IsMatch(value))
        {
            throw new ArgumentException($"'{sessionId}' is not a usable session identifier.", nameof(sessionId));
        }

        return value;
    }
}
