using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

public sealed class AiApiException : Exception
{
    public AiApiException(int statusCode, string message, string? responseBody = null)
        : base(message)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    public int StatusCode { get; }
    public string? ResponseBody { get; }
}

public sealed record AiChatMessage(string Role, string Content);
public sealed record AiChatCompletion(string Model, string Content);

/// <summary>
/// Minimal OpenAI-compatible chat-completions client. The HTTP handler is injectable so
/// request shape, authentication and parsing can be tested without a network service.
/// </summary>
public sealed class OpenAiChatClient : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly HttpClient _http;
    private readonly AiProjectConfig _config;
    private readonly string? _apiKey;
    private readonly Uri _endpoint;
    private readonly bool _ownsHttpClient;

    public OpenAiChatClient(HttpClient httpClient, AiProjectConfig config, string? apiKey = null)
        : this(httpClient, config, apiKey, ownsHttpClient: false)
    {
    }

    private OpenAiChatClient(
        HttpClient httpClient,
        AiProjectConfig config,
        string? apiKey,
        bool ownsHttpClient)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        var problems = config.Validate();
        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", problems), nameof(config));
        }

        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _endpoint = AiEndpoints.ResolveChatCompletions(config);
        _ownsHttpClient = ownsHttpClient;
    }

    public static OpenAiChatClient CreateDefault(AiProjectConfig config, string? apiKey = null)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        return new OpenAiChatClient(http, config, apiKey, ownsHttpClient: true);
    }

    public async Task<AiChatCompletion> CompleteAsync(
        IReadOnlyList<AiChatMessage> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
        {
            throw new ArgumentException("An AI request needs at least one message.", nameof(messages));
        }

        var payload = JsonSerializer.Serialize(new
        {
            model = _config.Model.Trim(),
            messages = messages.Select(message => new { role = message.Role, content = message.Content }),
            temperature = 0.2,
            stream = false
        }, SerializerOptions);

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        if (_apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new AiApiException(
                (int)response.StatusCode,
                $"AI request failed ({(int)response.StatusCode} {response.ReasonPhrase}): {ReadError(responseBody)}",
                responseBody);
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            var root = document.RootElement;
            var choices = root.GetProperty("choices");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                throw new InvalidOperationException("The AI response contains no choices.");
            }

            var content = choices[0].GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new InvalidOperationException("The AI response contains no message content.");
            }

            var model = root.TryGetProperty("model", out var modelElement)
                ? modelElement.GetString()
                : null;
            return new AiChatCompletion(
                string.IsNullOrWhiteSpace(model) ? _config.Model.Trim() : model,
                content);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("The AI service returned invalid JSON.", exception);
        }
        catch (KeyNotFoundException exception)
        {
            throw new InvalidOperationException("The AI response has no chat-completion message.", exception);
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private static string ReadError(string responseBody)
    {
        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("message", out var message) &&
                message.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (JsonException)
        {
        }

        var trimmed = responseBody.Trim();
        return trimmed.Length == 0
            ? "The service returned no error detail."
            : trimmed[..Math.Min(trimmed.Length, 500)];
    }
}
