using System.Diagnostics;

namespace PolyPane.Core.Traceability;

/// <summary>
/// One built-in OpenAI-compatible provider. The endpoint and a sensible default model are
/// baked in so the settings dialog only has to ask for a key;
/// <see cref="RequiresEndpoint"/> marks the two cases where the address itself carries an
/// account detail (an Azure resource name or a Volcengine endpoint id).
/// </summary>
public sealed record AiProvider
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Group { get; init; }
    public required string BaseUrl { get; init; }
    public required IReadOnlyList<string> Models { get; init; }

    /// <summary>Hex colour used by the dialog badge; presentation only.</summary>
    public string Accent { get; init; } = "#6b6b6b";

    /// <summary>True when the base URL contains a placeholder the user has to replace.</summary>
    public bool RequiresEndpoint { get; init; }

    /// <summary>Note shown under the provider name, for providers that need extra care.</summary>
    public string Note { get; init; } = string.Empty;

    public string Initial
    {
        get
        {
            var trimmed = Name.Trim();
            return trimmed.Length == 0 ? "?" : trimmed[..1].ToUpperInvariant();
        }
    }
}

/// <summary>
/// Built-in catalogue of mainstream providers. Model names age quickly, so both the model
/// and the endpoint stay editable in the dialog and nothing here is authoritative.
/// </summary>
public static class AiProviderCatalog
{
    public const string InternationalGroup = "International";
    public const string ChinaGroup = "China";
    public const string LocalGroup = "Local & gateway";

    public static IReadOnlyList<AiProvider> All { get; } =
    [
        new AiProvider
        {
            Id = "openai",
            Name = "OpenAI",
            Group = InternationalGroup,
            BaseUrl = "https://api.openai.com/v1",
            Models = ["gpt-4o", "gpt-4o-mini", "gpt-4.1", "o3", "o4-mini"],
            Accent = "#10a37f"
        },
        new AiProvider
        {
            Id = "anthropic",
            Name = "Anthropic Claude",
            Group = InternationalGroup,
            BaseUrl = "https://api.anthropic.com/v1",
            Models = ["claude-sonnet-4-5", "claude-haiku-4-5", "claude-opus-4-1"],
            Accent = "#c96442",
            Note = "Uses Anthropic's OpenAI-compatible layer."
        },
        new AiProvider
        {
            Id = "gemini",
            Name = "Google Gemini",
            Group = InternationalGroup,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai/",
            Models = ["gemini-2.5-pro", "gemini-2.5-flash"],
            Accent = "#1a73e8",
            Note = "Uses Google's OpenAI-compatible endpoint."
        },
        new AiProvider
        {
            Id = "xai",
            Name = "xAI Grok",
            Group = InternationalGroup,
            BaseUrl = "https://api.x.ai/v1",
            Models = ["grok-4", "grok-3", "grok-3-mini"],
            Accent = "#111111"
        },
        new AiProvider
        {
            Id = "mistral",
            Name = "Mistral AI",
            Group = InternationalGroup,
            BaseUrl = "https://api.mistral.ai/v1",
            Models = ["mistral-large-latest", "mistral-medium-latest", "mistral-small-latest"],
            Accent = "#fa520f"
        },
        new AiProvider
        {
            Id = "cohere",
            Name = "Cohere",
            Group = InternationalGroup,
            BaseUrl = "https://api.cohere.ai/compatibility/v1",
            Models = ["command-a-03-2025", "command-r-plus"],
            Accent = "#39594d"
        },
        new AiProvider
        {
            Id = "azure",
            Name = "Azure OpenAI",
            Group = InternationalGroup,
            BaseUrl = "https://<resource>.openai.azure.com/openai/v1",
            Models = ["<deployment-name>"],
            Accent = "#0078d4",
            RequiresEndpoint = true,
            Note = "Replace <resource> and use your deployment name as the model."
        },

        new AiProvider
        {
            Id = "deepseek",
            Name = "DeepSeek 深度求索",
            Group = ChinaGroup,
            BaseUrl = "https://api.deepseek.com/v1",
            Models = ["deepseek-chat", "deepseek-reasoner"],
            Accent = "#4d6bfe"
        },
        new AiProvider
        {
            Id = "dashscope",
            Name = "阿里云百炼 · 通义千问",
            Group = ChinaGroup,
            BaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1",
            Models = ["qwen-max", "qwen-plus", "qwen-turbo", "qwen3-coder-plus"],
            Accent = "#ff6a00"
        },
        new AiProvider
        {
            Id = "zhipu",
            Name = "智谱 GLM",
            Group = ChinaGroup,
            BaseUrl = "https://open.bigmodel.cn/api/paas/v4",
            Models = ["glm-4.5", "glm-4.5-air", "glm-4-plus"],
            Accent = "#2f6fed"
        },
        new AiProvider
        {
            Id = "moonshot",
            Name = "月之暗面 Kimi",
            Group = ChinaGroup,
            BaseUrl = "https://api.moonshot.cn/v1",
            Models = ["kimi-k2-0711-preview", "moonshot-v1-32k", "moonshot-v1-8k"],
            Accent = "#1f1f1f"
        },
        new AiProvider
        {
            Id = "ark",
            Name = "字节火山方舟",
            Group = ChinaGroup,
            BaseUrl = "https://ark.cn-beijing.volces.com/api/v3",
            Models = ["ark-code-latest", "<ep-endpoint-id>"],
            Accent = "#325dff",
            RequiresEndpoint = true,
            Note = "Models usually need an endpoint id such as ep-2024…; ark-code-latest also works."
        },
        new AiProvider
        {
            Id = "hunyuan",
            Name = "腾讯混元",
            Group = ChinaGroup,
            BaseUrl = "https://api.hunyuan.cloud.tencent.com/v1",
            Models = ["hunyuan-turbos-latest", "hunyuan-pro"],
            Accent = "#0052d9"
        },
        new AiProvider
        {
            Id = "qianfan",
            Name = "百度千帆 · 文心",
            Group = ChinaGroup,
            BaseUrl = "https://qianfan.baidubce.com/v2",
            Models = ["ernie-4.5-turbo-128k", "ernie-4.0-8k"],
            Accent = "#2932e1"
        },
        new AiProvider
        {
            Id = "siliconflow",
            Name = "硅基流动 SiliconFlow",
            Group = ChinaGroup,
            BaseUrl = "https://api.siliconflow.cn/v1",
            Models = ["deepseek-ai/DeepSeek-V3", "Qwen/Qwen3-235B-A22B"],
            Accent = "#6f42c1"
        },
        new AiProvider
        {
            Id = "spark",
            Name = "讯飞星火",
            Group = ChinaGroup,
            BaseUrl = "https://spark-api-open.xf-yun.com/v1",
            Models = ["generalv3.5", "4.0Ultra", "lite"],
            Accent = "#00a0e9"
        },
        new AiProvider
        {
            Id = "minimax",
            Name = "MiniMax",
            Group = ChinaGroup,
            BaseUrl = "https://api.minimax.chat/v1",
            Models = ["MiniMax-Text-01", "abab6.5s-chat"],
            Accent = "#e8452c"
        },

        new AiProvider
        {
            Id = "ollama",
            Name = "Ollama (local)",
            Group = LocalGroup,
            BaseUrl = "http://localhost:11434/v1",
            Models = ["qwen2.5:7b", "llama3.1:8b", "deepseek-r1:7b"],
            Accent = "#333333"
        },
        new AiProvider
        {
            Id = "lmstudio",
            Name = "LM Studio (local)",
            Group = LocalGroup,
            BaseUrl = "http://localhost:1234/v1",
            Models = ["<loaded model>"],
            Accent = "#5a5a5a"
        },
        new AiProvider
        {
            Id = "openrouter",
            Name = "OpenRouter (aggregator)",
            Group = LocalGroup,
            BaseUrl = "https://openrouter.ai/api/v1",
            Models = ["openai/gpt-4o", "anthropic/claude-sonnet-4.5", "deepseek/deepseek-chat"],
            Accent = "#6b4fbb"
        },
        new AiProvider
        {
            Id = "custom",
            Name = "Custom OpenAI-compatible",
            Group = LocalGroup,
            BaseUrl = string.Empty,
            Models = [],
            Accent = "#8a8a8a",
            RequiresEndpoint = true,
            Note = "Type any OpenAI-compatible endpoint and model."
        }
    ];

    public static AiProvider? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmed = id.Trim();
        return All.FirstOrDefault(provider => string.Equals(provider.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Matches a stored config back to a catalogue entry so reopening the dialog lands on the
    /// provider the project already uses. The id wins; the URL is the fallback for old files.
    /// </summary>
    public static AiProvider? Match(string? providerId, string? baseUrl)
    {
        if (Find(providerId) is { } byId)
        {
            return byId;
        }

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        var normalized = Normalize(baseUrl);
        return All.FirstOrDefault(provider =>
            provider.BaseUrl.Length > 0 && string.Equals(Normalize(provider.BaseUrl), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static string Normalize(string url) => url.Trim().TrimEnd('/');
}

/// <summary>Outcome of a single one-shot probe against a configured endpoint.</summary>
public sealed record AiProbeResult(string Model, long ElapsedMilliseconds);

/// <summary>
/// Sends the smallest possible chat completion to prove an endpoint, a model and a key work
/// together before the dialog saves them.
/// </summary>
public static class AiConnectionProbe
{
    public static async Task<AiProbeResult> ProbeAsync(
        AiProjectConfig config,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var started = Stopwatch.StartNew();
        using var client = OpenAiChatClient.CreateDefault(config, apiKey);
        var completion = await client
            .CompleteAsync([new AiChatMessage("user", "Reply with OK.")], cancellationToken)
            .ConfigureAwait(false);
        started.Stop();
        return new AiProbeResult(completion.Model, started.ElapsedMilliseconds);
    }
}
