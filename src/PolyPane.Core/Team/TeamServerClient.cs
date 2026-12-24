using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace PolyPane.Core.Team;

/// <summary>
/// Desktop side of the team service. It only pushes snapshots and reads the project list; there
/// is no write-back to the Markdown workspace, so a team server can never change local facts.
/// </summary>
public sealed class TeamServerClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly Uri _root;
    private readonly string? _token;

    public TeamServerClient(HttpClient httpClient, Uri root, string? token = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _token = string.IsNullOrWhiteSpace(token) ? null : token;
        _ownsHttpClient = false;
    }

    private TeamServerClient(HttpClient httpClient, Uri root, string? token, bool ownsHttpClient)
        : this(httpClient, root, token)
    {
        _ownsHttpClient = ownsHttpClient;
    }

    public static TeamServerClient Create(Uri root, string? token = null, TimeSpan? timeout = null)
    {
        var http = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        return new TeamServerClient(http, root, token, ownsHttpClient: true);
    }

    /// <summary>Reads <c>POLYPANE_TEAM_SERVER</c> and <c>POLYPANE_TEAM_TOKEN</c>; null when unset.</summary>
    public static TeamServerClient? TryCreateFromEnvironment()
    {
        var server = Environment.GetEnvironmentVariable("POLYPANE_TEAM_SERVER");
        if (string.IsNullOrWhiteSpace(server))
        {
            return null;
        }

        return Uri.TryCreate(server, UriKind.Absolute, out var root)
            ? Create(root, Environment.GetEnvironmentVariable("POLYPANE_TEAM_TOKEN"))
            : null;
    }

    public async Task<TeamPushResult> PushAsync(TeamSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_root, $"api/projects/{Uri.EscapeDataString(snapshot.ProjectId)}/snapshots"))
        {
            Content = JsonContent.Create(snapshot, options: TeamJson.Options)
        };
        ApplyToken(request);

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
        ApplyToken(request);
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

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private void ApplyToken(HttpRequestMessage request)
    {
        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }
    }

    private static string Short(string revision) =>
        revision.Length <= 8 ? revision : revision[..8];

    private static string Excerpt(string body)
    {
        var text = body.ReplaceLineEndings(" ").Trim();
        return text.Length <= 200 ? text : text[..200];
    }
}
