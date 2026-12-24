using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability.Relay;

public sealed record RelayRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Headers,
    string Body);

public sealed record RelayResponse(int Status, string Body, string ContentType = "application/json")
{
    public static RelayResponse Json(int status, string json) => new(status, json);

    public static RelayResponse Text(int status, string text) => new(status, text, "text/plain; charset=utf-8");
}

public sealed record RelayOptions
{
    public required string ProjectRoot { get; init; }

    /// <summary>Feishu encrypt key; when set, every Feishu delivery must be signed.</summary>
    public string? FeishuEncryptKey { get; init; }

    /// <summary>GitLab secret token; when set, every GitLab delivery must present it.</summary>
    public string? GitLabToken { get; init; }
}

/// <summary>
/// Transport-free webhook handler: verifies the sender, turns the delivery into a
/// <see cref="RelayEvent"/> and stores it in <see cref="RelayInbox"/>. Keeping it free of
/// sockets is what lets the rules be unit tested without a network.
/// </summary>
public sealed class RelayEndpoint
{
    private readonly RelayOptions _options;

    public RelayEndpoint(RelayOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<RelayResponse> HandleAsync(RelayRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.Path.TrimEnd('/');
        if (path.Length == 0)
        {
            path = "/";
        }

        if (string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
        {
            var count = await RelayInbox.CountAsync(_options.ProjectRoot, cancellationToken).ConfigureAwait(false);
            return RelayResponse.Json(200, $$"""{"status":"ok","pending":{{count}}}""");
        }

        if (!string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            return RelayResponse.Text(405, "Only GET /health and POST event routes are supported.");
        }

        try
        {
            return path switch
            {
                "/feishu/events" => await HandleFeishuAsync(request, cancellationToken).ConfigureAwait(false),
                "/gitlab/events" => await HandleGitLabAsync(request, cancellationToken).ConfigureAwait(false),
                _ => RelayResponse.Text(404, "Unknown route.")
            };
        }
        catch (JsonException)
        {
            return RelayResponse.Text(400, "The request body is not valid JSON.");
        }
    }

    /// <summary>
    /// Feishu signs <c>timestamp + nonce + encryptKey + body</c> with SHA256. Verification is
    /// skipped only when no encrypt key is configured, which is meant for local trials.
    /// </summary>
    public static bool IsFeishuSignatureValid(
        string timestamp,
        string nonce,
        string encryptKey,
        string body,
        string signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        var computed = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(timestamp + nonce + encryptKey + body))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computed),
            Encoding.UTF8.GetBytes(signature.ToLowerInvariant()));
    }

    private async Task<RelayResponse> HandleFeishuAsync(RelayRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_options.FeishuEncryptKey))
        {
            var signature = Header(request, "x-lark-signature");
            var timestamp = Header(request, "x-lark-request-timestamp");
            var nonce = Header(request, "x-lark-request-nonce");
            if (!IsFeishuSignatureValid(timestamp, nonce, _options.FeishuEncryptKey, request.Body, signature))
            {
                return RelayResponse.Text(401, "The Feishu signature is missing or invalid.");
            }
        }

        using var document = JsonDocument.Parse(request.Body);
        JsonDocument? decrypted = null;
        try
        {
            var root = document.RootElement;

            if (root.TryGetProperty("encrypt", out var encrypted) && encrypted.ValueKind == JsonValueKind.String)
            {
                if (string.IsNullOrEmpty(_options.FeishuEncryptKey))
                {
                    return RelayResponse.Json(
                        202,
                        """{"status":"encrypted","note":"Set POLYPANE_FEISHU_ENCRYPT_KEY to read encrypted payloads."}""");
                }

                if (!FeishuPayloadCipher.TryDecrypt(
                        _options.FeishuEncryptKey,
                        encrypted.GetString() ?? string.Empty,
                        out var plaintext))
                {
                    return RelayResponse.Text(400, "The encrypted Feishu payload could not be decrypted.");
                }

                decrypted = JsonDocument.Parse(plaintext);
                root = decrypted.RootElement;
            }

            if (TryGetString(root, "type", out var type) && type == "url_verification")
            {
                var challenge = TryGetString(root, "challenge", out var value) ? value : string.Empty;
                return RelayResponse.Json(200, JsonSerializer.Serialize(new { challenge }));
            }

            if (!root.TryGetProperty("header", out var header) ||
                !TryGetString(header, "event_id", out var eventId) ||
                !TryGetString(header, "event_type", out var eventType))
            {
                return RelayResponse.Text(400, "The Feishu body has no header.event_id or header.event_type.");
            }

            var added = await RelayInbox.AppendAsync(
                RelayInbox.GetPath(_options.ProjectRoot),
                new RelayEvent
                {
                    Id = eventId,
                    Source = RelaySource.Feishu,
                    Kind = eventType,
                    ReceivedAt = DateTimeOffset.UtcNow,
                    Summary = DescribeFeishuEvent(root)
                },
                cancellationToken).ConfigureAwait(false);

            return RelayResponse.Json(202, $$"""{"status":"{{(added ? "stored" : "duplicate")}}","pending":true}""");
        }
        finally
        {
            decrypted?.Dispose();
        }
    }

    private async Task<RelayResponse> HandleGitLabAsync(RelayRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_options.GitLabToken))
        {
            var token = Header(request, "x-gitlab-token");
            if (!string.Equals(token, _options.GitLabToken, StringComparison.Ordinal))
            {
                return RelayResponse.Text(401, "The GitLab token is missing or invalid.");
            }
        }

        using var document = JsonDocument.Parse(request.Body);
        var root = document.RootElement;
        var objectKind = TryGetString(root, "object_kind", out var kind) ? kind : "unknown";
        var eventType = Header(request, "x-gitlab-event");
        var identity = TryGetString(root, "checkout_sha", out var sha) && sha.Length > 0
            ? sha
            : DescribeGitLabIdentity(root);

        var added = await RelayInbox.AppendAsync(
            RelayInbox.GetPath(_options.ProjectRoot),
            new RelayEvent
            {
                Id = $"{eventType}:{objectKind}:{identity}",
                Source = RelaySource.GitLab,
                Kind = string.IsNullOrEmpty(eventType) ? objectKind : eventType,
                ReceivedAt = DateTimeOffset.UtcNow,
                Summary = DescribeGitLabEvent(root, objectKind)
            },
            cancellationToken).ConfigureAwait(false);

        return RelayResponse.Json(202, $$"""{"status":"{{(added ? "stored" : "duplicate")}}"}""");
    }

    private static string Header(RelayRequest request, string name)
    {
        if (request.Headers.TryGetValue(name, out var value))
        {
            return value;
        }

        foreach (var pair in request.Headers)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return string.Empty;
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString() ?? string.Empty;
            return value.Length > 0;
        }

        return false;
    }

    private static string DescribeFeishuEvent(JsonElement root)
    {
        if (root.TryGetProperty("event", out var payload))
        {
            foreach (var field in new[] { "title", "name", "text" })
            {
                if (TryGetString(payload, field, out var text))
                {
                    return text;
                }
            }
        }

        return string.Empty;
    }

    private static string DescribeGitLabIdentity(JsonElement root)
    {
        if (root.TryGetProperty("object_attributes", out var attributes))
        {
            foreach (var field in new[] { "id", "iid", "created_at" })
            {
                if (attributes.TryGetProperty(field, out var property) &&
                    property.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    var text = property.ToString();
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }
            }
        }

        return Guid.NewGuid().ToString("N");
    }

    private static string DescribeGitLabEvent(JsonElement root, string objectKind)
    {
        if (root.TryGetProperty("object_attributes", out var attributes))
        {
            foreach (var field in new[] { "title", "name", "ref" })
            {
                if (TryGetString(attributes, field, out var text))
                {
                    return $"{objectKind}: {text}";
                }
            }
        }

        return objectKind;
    }
}
