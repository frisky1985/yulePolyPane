using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace PolyPane.Core.Team;

/// <summary>Result of a submit, decide or withdraw call; server errors become messages.</summary>
public sealed record ApprovalResult(bool Success, string Message, ApprovalRequest? Request)
{
    public static ApprovalResult Ok(string message, ApprovalRequest? request = null) => new(true, message, request);

    public static ApprovalResult Fail(string message) => new(false, message, null);
}

/// <summary>
/// Desktop side of the team service. It only pushes snapshots, reads the project list and works
/// with approval requests; there is no write-back to the Markdown workspace, so a team server can
/// never change local facts.
/// </summary>
public sealed class TeamServerClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly Uri _root;
    private readonly string? _token;
    private readonly TeamRole _role;

    public TeamServerClient(HttpClient httpClient, Uri root, string? token = null, TeamRole? role = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _token = string.IsNullOrWhiteSpace(token) ? null : token;
        _role = role ?? TeamRole.Admin;
        _ownsHttpClient = false;
    }

    private TeamServerClient(HttpClient httpClient, Uri root, string? token, TeamRole role, bool ownsHttpClient)
        : this(httpClient, root, token, role)
    {
        _ownsHttpClient = ownsHttpClient;
    }

    public static TeamServerClient Create(
        Uri root,
        string? token = null,
        TimeSpan? timeout = null,
        TeamRole? role = null)
    {
        var http = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        return new TeamServerClient(http, root, token, role ?? TeamRole.Admin, ownsHttpClient: true);
    }

    /// <summary>
    /// Reads <c>POLYPANE_TEAM_SERVER</c>, <c>POLYPANE_TEAM_TOKEN</c> and <c>POLYPANE_TEAM_ROLE</c>;
    /// null when no server is configured.
    /// </summary>
    public static TeamServerClient? TryCreateFromEnvironment()
    {
        var server = Environment.GetEnvironmentVariable("POLYPANE_TEAM_SERVER");
        if (string.IsNullOrWhiteSpace(server))
        {
            return null;
        }

        return Uri.TryCreate(server, UriKind.Absolute, out var root)
            ? Create(
                root,
                Environment.GetEnvironmentVariable("POLYPANE_TEAM_TOKEN"),
                role: TeamRoles.Parse(Environment.GetEnvironmentVariable("POLYPANE_TEAM_ROLE")))
            : null;
    }

    public TeamRole Role => _role;

    public async Task<TeamPushResult> PushAsync(TeamSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_root, $"api/projects/{Uri.EscapeDataString(snapshot.ProjectId)}/snapshots"))
        {
            Content = JsonContent.Create(snapshot, options: TeamJson.Options)
        };
        ApplyHeaders(request);

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return TeamPushResult.Ok($"Pushed {snapshot.Counts.Nodes} item(s) as revision {Short(snapshot.Revision)}.");
            }

            return TeamPushResult.Fail($"The server answered {(int)response.StatusCode}: {Excerpt(body)}");
        }
        catch (HttpRequestException exception)
        {
            return TeamPushResult.Fail($"Cannot reach the team server: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return TeamPushResult.Fail("The team server did not answer in time.");
        }
    }

    public async Task<IReadOnlyList<TeamProjectSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_root, "api/projects"));
        ApplyHeaders(request);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The team server answered {(int)response.StatusCode}.");
        }

        var projects = await response.Content
            .ReadFromJsonAsync<List<TeamProjectSummary>>(TeamJson.Options, cancellationToken)
            .ConfigureAwait(false);
        return projects ?? [];
    }

    public async Task<TeamPushResult> PushAuditAsync(
        string projectId,
        IReadOnlyList<TeamAuditRecord> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(entries);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_root, $"api/projects/{Uri.EscapeDataString(projectId)}/audit"))
        {
            Content = JsonContent.Create(new TeamAuditUpload { Entries = entries }, options: TeamJson.Options)
        };
        ApplyHeaders(request);

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? TeamPushResult.Ok($"Uploaded {ReadAccepted(body)} new audit line(s).")
                : TeamPushResult.Fail($"The server answered {(int)response.StatusCode}: {Excerpt(body)}");
        }
        catch (HttpRequestException exception)
        {
            return TeamPushResult.Fail($"Cannot reach the team server: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return TeamPushResult.Fail("The team server did not answer in time.");
        }
    }

    public async Task<TeamAuditQueryResult> QueryAuditAsync(
        string? projectId = null,
        DateTimeOffset? since = null,
        string? action = null,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(projectId))
        {
            query.Add($"projectId={Uri.EscapeDataString(projectId)}");
        }

        if (!string.IsNullOrEmpty(action))
        {
            query.Add($"action={Uri.EscapeDataString(action)}");
        }

        if (since is { } from)
        {
            query.Add($"since={Uri.EscapeDataString(from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}");
        }

        var path = query.Count == 0 ? "api/audit" : $"api/audit?{string.Join("&", query)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_root, path));
        ApplyHeaders(request);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The team server answered {(int)response.StatusCode}.");
        }

        var result = await response.Content
            .ReadFromJsonAsync<TeamAuditQueryResult>(TeamJson.Options, cancellationToken)
            .ConfigureAwait(false);
        return result ?? new TeamAuditQueryResult { Summary = TeamAuditSummary.Build([]) };
    }

    public async Task<ApprovalResult> SubmitApprovalAsync(
        ApprovalSubmission submission,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(submission);
        return await PostAsync(
            new Uri(_root, "api/approvals"),
            submission,
            "Submitted for review.",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ApprovalResult> DecideApprovalAsync(
        string id,
        bool approve,
        string actor,
        string note = "",
        CancellationToken cancellationToken = default)
    {
        var decision = new ApprovalDecision { Approve = approve, Actor = actor, Note = note };
        return await PostAsync(
            new Uri(_root, $"api/approvals/{Uri.EscapeDataString(id)}/decide"),
            decision,
            approve ? "Approved." : "Rejected.",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ApprovalResult> WithdrawApprovalAsync(
        string id,
        string actor,
        CancellationToken cancellationToken = default)
    {
        return await PostAsync(
            new Uri(_root, $"api/approvals/{Uri.EscapeDataString(id)}/withdraw"),
            new ApprovalWithdrawal { Actor = actor },
            "Withdrawn.",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ApprovalRequest>> ListApprovalsAsync(
        string? projectId = null,
        ApprovalState? state = null,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(projectId))
        {
            query.Add($"projectId={Uri.EscapeDataString(projectId)}");
        }

        if (state is { } value)
        {
            query.Add($"state={value}");
        }

        var path = query.Count == 0 ? "api/approvals" : $"api/approvals?{string.Join("&", query)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_root, path));
        ApplyHeaders(request);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The team server answered {(int)response.StatusCode}.");
        }

        var approvals = await response.Content
            .ReadFromJsonAsync<List<ApprovalRequest>>(TeamJson.Options, cancellationToken)
            .ConfigureAwait(false);
        return approvals ?? [];
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private async Task<ApprovalResult> PostAsync<T>(
        Uri uri,
        T body,
        string success,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(body, options: TeamJson.Options)
        };
        ApplyHeaders(request);

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return ApprovalResult.Fail($"The server answered {(int)response.StatusCode}: {Excerpt(payload)}");
            }

            var stored = string.IsNullOrWhiteSpace(payload)
                ? null
                : JsonSerializer.Deserialize<ApprovalRequest>(payload, TeamJson.Options);
            return ApprovalResult.Ok(success, stored);
        }
        catch (HttpRequestException exception)
        {
            return ApprovalResult.Fail($"Cannot reach the team server: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            return ApprovalResult.Fail("The team server did not answer in time.");
        }
    }

    private void ApplyHeaders(HttpRequestMessage request)
    {
        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        request.Headers.TryAddWithoutValidation(TeamRoles.HeaderName, TeamRoles.ToHeaderValue(_role));
    }

    private static string Short(string revision) =>
        revision.Length <= 8 ? revision : revision[..8];

    private static int ReadAccepted(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("accepted", out var value) &&
                   value.TryGetInt32(out var accepted)
                ? accepted
                : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static string Excerpt(string body)
    {
        var text = body.ReplaceLineEndings(" ").Trim();
        return text.Length <= 200 ? text : text[..200];
    }
}
