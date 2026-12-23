using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Rewrites <c>[[ID]]</c> body references into Markdown links that a renderer can
/// turn into clickable anchors, while leaving fenced code untouched.
/// </summary>
public static partial class TraceMarkdownRewriter
{
    public const string ReferenceUrlPrefix = "#polypane-";

    public static string Rewrite(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return markdown;
        }

        var lines = markdown.Split('\n');
        var fence = string.Empty;
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            if (fence.Length == 0)
            {
                if (TryReadFence(trimmed, out var marker))
                {
                    fence = marker;
                    continue;
                }

                lines[index] = InlineReference().Replace(lines[index], match =>
                {
                    var target = match.Groups["target"].Value.Trim();
                    var label = match.Groups["label"].Success
                        ? match.Groups["label"].Value.Trim()
                        : target;
                    return $"[{label.Replace("]", "\\]")}]({CreateUrl(target)})";
                });
                continue;
            }

            if (TryReadFence(trimmed, out var closing) && closing == fence)
            {
                fence = string.Empty;
            }
        }

        return string.Join('\n', lines);
    }

    public static bool TryGetReferenceTarget(string? url, out string target)
    {
        target = string.Empty;
        if (string.IsNullOrEmpty(url) || !url.StartsWith(ReferenceUrlPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        target = Uri.UnescapeDataString(url[ReferenceUrlPrefix.Length..]);
        return target.Length > 0;
    }

    public static string CreateUrl(string target) =>
        ReferenceUrlPrefix + Uri.EscapeDataString(target.Trim());

    private static bool TryReadFence(string trimmed, out string marker)
    {
        marker = string.Empty;
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            marker = "```";
            return true;
        }

        if (trimmed.StartsWith("~~~", StringComparison.Ordinal))
        {
            marker = "~~~";
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"\[\[(?<target>[^\[\]\|]+)(?:\|(?<label>[^\[\]]+))?\]\]")]
    private static partial Regex InlineReference();
}
