using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed class FeishuApiException : Exception
{
    public FeishuApiException(int code, string message, string? responseBody = null)
        : base(message)
    {
        Code = code;
        ResponseBody = responseBody;
    }

    public int Code { get; }
    public string? ResponseBody { get; }
}

public sealed record FeishuRecord(string RecordId, JsonElement Fields);

public sealed record FeishuRecordPage(
    IReadOnlyList<FeishuRecord> Records,
    string? PageToken,
    bool HasMore);

/// <summary>
/// Minimal read-only Feishu client: tenant token cache, paged record listing and
/// rate-limit backoff. No Feishu SDK is published for .NET, so REST is used directly.
/// </summary>
public sealed class FeishuApiClient : IDisposable
{
    public const int MaxPageSize = 500;
    public const int MaxBatchGet = 100;

    private const int MaxRetries = 3;
    private static readonly Uri DefaultBaseAddress = new("https://open.feishu.cn");

    private readonly HttpClient _http;
    private readonly Uri _baseAddress;
    private readonly bool _ownsHttpClient;
    private readonly Dictionary<string, CachedToken> _tokens = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    public FeishuApiClient(HttpClient httpClient, Uri? baseAddress = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _baseAddress = baseAddress ?? DefaultBaseAddress;
        _ownsHttpClient = false;
    }

    private FeishuApiClient(HttpClient httpClient, bool ownsHttpClient)
    {
        _http = httpClient;
        _baseAddress = DefaultBaseAddress;
        _ownsHttpClient = ownsHttpClient;
    }

    public static FeishuApiClient CreateDefault()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        return new FeishuApiClient(http, ownsHttpClient: true);
    }

    public async Task<string> GetTenantAccessTokenAsync(
        string appId,
        string appSecret,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        ArgumentException.ThrowIfNullOrWhiteSpace(appSecret);

        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_tokens.TryGetValue(appId, out var cached) &&
                cached.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(60))
            {
                return cached.Token;
            }

            var body = JsonSerializer.Serialize(new { app_id = appId, app_secret = appSecret });
            var root = await SendAsync(
                () => new HttpRequestMessage(
                    HttpMethod.Post,
                    new Uri(_baseAddress, "/open-apis/auth/v3/tenant_access_token/internal"))
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                },
                cancellationToken).ConfigureAwait(false);

            var token = root.TryGetProperty("tenant_access_token", out var tokenElement)
                ? tokenElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new FeishuApiException(-1, "Feishu did not return a tenant_access_token.");
            }

            var expiresIn = ReadTokenLifetime(root);
            _tokens[appId] = new CachedToken(token, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
            return token;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    public async Task<FeishuRecordPage> ListRecordsAsync(
        string accessToken,
        string appToken,
        string tableId,
        string? pageToken = null,
        int pageSize = MaxPageSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(appToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        if (pageSize is < 1 or > MaxPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, "Feishu page size must be between 1 and 500.");
        }

        var query = new StringBuilder($"?page_size={pageSize.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(pageToken))
        {
            query.Append("&page_token=").Append(Uri.EscapeDataString(pageToken));
        }

        var path = $"/open-apis/bitable/v1/apps/{Uri.EscapeDataString(appToken)}" +
                   $"/tables/{Uri.EscapeDataString(tableId)}/records{query}";
        var root = await SendAsync(
            () => CreateAuthorizedRequest(HttpMethod.Get, path, accessToken),
            cancellationToken).ConfigureAwait(false);

        var data = root.TryGetProperty("data", out var dataElement) ? dataElement : default;
        var records = new List<FeishuRecord>();
        if (data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("items", out var items) &&
            items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var recordId = item.TryGetProperty("record_id", out var recordIdElement)
                    ? recordIdElement.GetString() ?? string.Empty
                    : string.Empty;
                var fields = item.TryGetProperty("fields", out var fieldsElement)
                    ? fieldsElement.Clone()
                    : default;
                records.Add(new FeishuRecord(recordId, fields));
            }
        }

        var nextPageToken = data.ValueKind == JsonValueKind.Object &&
                            data.TryGetProperty("page_token", out var pageTokenElement)
            ? pageTokenElement.GetString()
            : null;
        var hasMore = data.ValueKind == JsonValueKind.Object &&
                      data.TryGetProperty("has_more", out var hasMoreElement) &&
                      hasMoreElement.ValueKind == JsonValueKind.True;

        return new FeishuRecordPage(records, nextPageToken, hasMore);
    }

    public async Task<IReadOnlyList<FeishuRecord>> BatchGetRecordsAsync(
        string accessToken,
        string appToken,
        string tableId,
        IReadOnlyList<string> recordIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recordIds);
        if (recordIds.Count is < 1 or > MaxBatchGet)
        {
            throw new ArgumentOutOfRangeException(nameof(recordIds), recordIds.Count, "Feishu batch_get accepts 1 to 100 record ids.");
        }

        var path = $"/open-apis/bitable/v1/apps/{Uri.EscapeDataString(appToken)}" +
                   $"/tables/{Uri.EscapeDataString(tableId)}/records/batch_get";
        var body = JsonSerializer.Serialize(new { record_ids = recordIds });
        var root = await SendAsync(
            () => CreateAuthorizedRequest(HttpMethod.Post, path, accessToken, body),
            cancellationToken).ConfigureAwait(false);

        var records = new List<FeishuRecord>();
        if (root.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("records", out var items) &&
            items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var recordId = item.TryGetProperty("record_id", out var recordIdElement)
                    ? recordIdElement.GetString() ?? string.Empty
                    : string.Empty;
                var fields = item.TryGetProperty("fields", out var fieldsElement)
                    ? fieldsElement.Clone()
                    : default;
                records.Add(new FeishuRecord(recordId, fields));
            }
        }

        return records;
    }

    public void Dispose()
    {
        _tokenGate.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private static HttpRequestMessage CreateAuthorizedRequest(
        HttpMethod method,
        string path,
        string accessToken,
        string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private async Task<JsonElement> SendAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = requestFactory();
            if (request.RequestUri is { IsAbsoluteUri: false } relative)
            {
                request.RequestUri = new Uri(_baseAddress, relative);
            }

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxRetries)
            {
                await Task.Delay(GetRetryDelay(response, attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new FeishuApiException(
                    (int)response.StatusCode,
                    $"Feishu request failed with HTTP {(int)response.StatusCode}.",
                    body);
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement.Clone();
            var code = root.TryGetProperty("code", out var codeElement) &&
                       codeElement.ValueKind == JsonValueKind.Number
                ? codeElement.GetInt32()
                : 0;
            if (code != 0)
            {
                var message = root.TryGetProperty("msg", out var msgElement)
                    ? msgElement.GetString()
                    : null;
                throw new FeishuApiException(code, message ?? $"Feishu returned error code {code}.", body);
            }

            return root;
        }
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.TryGetValues("x-ogw-ratelimit-reset", out var values))
        {
            var raw = values.FirstOrDefault();
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds >= 0)
            {
                return TimeSpan.FromSeconds(Math.Min(seconds, 30));
            }
        }

        return TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), 30));
    }

    private static int ReadTokenLifetime(JsonElement root)
    {
        foreach (var name in new[] { "expire", "expires_in" })
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number)
            {
                return Math.Max(60, value.GetInt32());
            }
        }

        return 7200;
    }

    private readonly record struct CachedToken(string Token, DateTimeOffset ExpiresAt);
}
