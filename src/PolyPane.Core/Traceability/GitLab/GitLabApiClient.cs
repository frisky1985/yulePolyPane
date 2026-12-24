using System.Globalization;
using System.Net;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed class GitLabApiException : Exception
{
    public GitLabApiException(int statusCode, string message, string? responseBody = null)
        : base(message)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    public int StatusCode { get; }

    public string? ResponseBody { get; }
}

/// <summary>One page of GitLab objects plus the page number the server suggests next.</summary>
public sealed record GitLabJsonPage(IReadOnlyList<JsonElement> Items, int? NextPage);

/// <summary>
/// Minimal read-only GitLab client: PRIVATE-TOKEN auth, page/per_page paging driven by
/// <c>X-Next-Page</c>, and 429/5xx backoff. No GitLab SDK is used, so the protocol is
/// explicit and testable with a fake handler.
/// </summary>
public sealed class GitLabApiClient : IDisposable
{
    public const int MaxPageSize = 100;
    private const int MaxRetries = 3;

    private readonly HttpClient _http;
    private readonly Uri _root;
    private readonly bool _ownsHttpClient;

    public GitLabApiClient(HttpClient httpClient, Uri? apiRoot = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _root = apiRoot ?? new Uri("https://gitlab.com/api/v4/");
        _ownsHttpClient = false;
    }

    private GitLabApiClient(HttpClient httpClient, Uri apiRoot, bool ownsHttpClient)
    {
        _http = httpClient;
        _root = apiRoot;
        _ownsHttpClient = ownsHttpClient;
    }

    public static GitLabApiClient CreateDefault(GitLabProjectConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        return new GitLabApiClient(http, GitLabEndpoints.ResolveRoot(config), ownsHttpClient: true);
    }

    public async Task<GitLabJsonPage> ListIssuesAsync(
        string token,
        string project,
        int page = 1,
        int perPage = MaxPageSize,
        DateTimeOffset? updatedAfter = null,
        CancellationToken cancellationToken = default)
    {
        EnsurePage(page, perPage);
        var query = $"?state=all&order_by=updated_at&sort=desc" +
                    $"&per_page={perPage.ToString(CultureInfo.InvariantCulture)}" +
                    $"&page={page.ToString(CultureInfo.InvariantCulture)}";
        if (updatedAfter is { } threshold)
        {
            query += "&updated_after=" + Uri.EscapeDataString(
                threshold.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        }

        var (body, nextPage) = await SendAsync(
            () => CreateAuthorizedRequest(HttpMethod.Get, $"projects/{project}/issues{query}", token),
            cancellationToken).ConfigureAwait(false);
        return new GitLabJsonPage(ParseArray(body), nextPage);
    }

    public async Task<GitLabJsonPage> ListMergeRequestsAsync(
        string token,
        string project,
        bool onlyMerged = true,
        int page = 1,
        int perPage = MaxPageSize,
        CancellationToken cancellationToken = default)
    {
        EnsurePage(page, perPage);
        var query = $"?state={(onlyMerged ? "merged" : "all")}&order_by=updated_at&sort=desc" +
                    $"&per_page={perPage.ToString(CultureInfo.InvariantCulture)}" +
                    $"&page={page.ToString(CultureInfo.InvariantCulture)}";

        var (body, nextPage) = await SendAsync(
            () => CreateAuthorizedRequest(HttpMethod.Get, $"projects/{project}/merge_requests{query}", token),
            cancellationToken).ConfigureAwait(false);
        return new GitLabJsonPage(ParseArray(body), nextPage);
    }

    public async Task<IReadOnlyList<JsonElement>> ListIssueLinksAsync(
        string token,
        string project,
        long issueIid,
        CancellationToken cancellationToken = default)
    {
        var path = $"projects/{project}/issues/{issueIid.ToString(CultureInfo.InvariantCulture)}/links";
        var (body, _) = await SendAsync(
            () => CreateAuthorizedRequest(HttpMethod.Get, path, token),
            cancellationToken).ConfigureAwait(false);
        return ParseArray(body);
    }

    public async Task<IReadOnlyList<JsonElement>> ListMergeRequestCommitsAsync(
        string token,
        string project,
        long mergeRequestIid,
        CancellationToken cancellationToken = default)
    {
        var path = $"projects/{project}/merge_requests/{mergeRequestIid.ToString(CultureInfo.InvariantCulture)}/commits" +
                   $"?per_page={MaxPageSize.ToString(CultureInfo.InvariantCulture)}";
        var (body, _) = await SendAsync(
            () => CreateAuthorizedRequest(HttpMethod.Get, path, token),
            cancellationToken).ConfigureAwait(false);
        return ParseArray(body);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private static void EnsurePage(int page, int perPage)
    {
        if (page < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(page), page, "GitLab pages start at 1.");
        }

        if (perPage is < 1 or > MaxPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(perPage), perPage, "GitLab page size must be between 1 and 100.");
        }
    }

    private static HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("PRIVATE-TOKEN", token);
        return request;
    }

    private async Task<(string Body, int? NextPage)> SendAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = requestFactory();
            if (request.RequestUri is { IsAbsoluteUri: false } relative)
            {
                request.RequestUri = new Uri(_root, relative);
            }

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            var retryable = response.StatusCode == HttpStatusCode.TooManyRequests ||
                            (int)response.StatusCode >= 500;
            if (retryable && attempt < MaxRetries)
            {
                await Task.Delay(GetRetryDelay(response, attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new GitLabApiException(
                    (int)response.StatusCode,
                    $"GitLab request '{request.RequestUri?.AbsolutePath}' failed with HTTP {(int)response.StatusCode}.",
                    body);
            }

            return (body, ReadNextPage(response));
        }
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.TryGetValues("Retry-After", out var values))
        {
            var raw = values.FirstOrDefault();
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
            {
                return TimeSpan.FromSeconds(Math.Min(seconds, 30));
            }

            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                var delay = at - DateTimeOffset.UtcNow;
                return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
            }
        }

        return TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), 30));
    }

    private static int? ReadNextPage(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-Next-Page", out var values))
        {
            return null;
        }

        var raw = values.FirstOrDefault();
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var page) && page > 0
            ? page
            : null;
    }

    private static IReadOnlyList<JsonElement> ParseArray(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new GitLabApiException(-1, "GitLab returned a payload that is not a JSON array.", body);
        }

        return [.. document.RootElement.EnumerateArray().Select(item => item.Clone())];
    }
}
