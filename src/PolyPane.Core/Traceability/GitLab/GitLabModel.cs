using System.Globalization;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>Read-only helpers over the GitLab JSON payloads we consume.</summary>
public static class GitLabJson
{
    public static string? ReadString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long ReadLong(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number)
            ? number
            : 0;

    public static DateTimeOffset? ReadTimestamp(JsonElement element, string propertyName)
    {
        var raw = ReadString(element, propertyName);
        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    /// <summary>Labels are strings, or objects with a <c>name</c> when details were requested.</summary>
    public static IReadOnlyList<string> ReadLabels(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("labels", out var labels) ||
            labels.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var values = new List<string>();
        foreach (var item in labels.EnumerateArray())
        {
            var text = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object => ReadString(item, "name"),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(text))
            {
                values.Add(text.Trim());
            }
        }

        return values;
    }

    /// <summary>First assignee username, when the payload carries assignees.</summary>
    public static string? ReadFirstAssignee(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("assignees", out var assignees) ||
            assignees.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var assignee in assignees.EnumerateArray())
        {
            var name = ReadString(assignee, "username");
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>Pipeline state from <c>head_pipeline</c> or the legacy <c>pipeline</c> object.</summary>
    public static string? ReadPipeline(JsonElement element)
    {
        foreach (var property in new[] { "head_pipeline", "pipeline" })
        {
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var pipeline) &&
                pipeline.ValueKind == JsonValueKind.Object &&
                ReadString(pipeline, "status") is { Length: > 0 } status)
            {
                return status;
            }
        }

        return null;
    }
}

public sealed record GitLabIssueInput(JsonElement Issue, IReadOnlyList<JsonElement> Links);

public sealed record GitLabCommitRecord
{
    public string Sha { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Author { get; init; }
    public DateTimeOffset? CommittedAt { get; init; }
    public string? WebUrl { get; init; }

    public static GitLabCommitRecord From(JsonElement element) => new()
    {
        Sha = GitLabJson.ReadString(element, "id") ?? GitLabJson.ReadString(element, "sha") ?? string.Empty,
        Title = GitLabJson.ReadString(element, "title") ?? string.Empty,
        Author = GitLabJson.ReadString(element, "author_name"),
        CommittedAt = GitLabJson.ReadTimestamp(element, "committed_date") ??
                      GitLabJson.ReadTimestamp(element, "created_at"),
        WebUrl = GitLabJson.ReadString(element, "web_url")
    };
}

public sealed record GitLabMergeRequestRecord
{
    public long Iid { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string Sha { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public DateTimeOffset? MergedAt { get; init; }
    public string? Branch { get; init; }
    public string? WebUrl { get; init; }
    public string? Author { get; init; }
    public string? Pipeline { get; init; }
    public IReadOnlyList<GitLabCommitRecord> Commits { get; init; } = [];

    public bool IsMerged => string.Equals(State, "merged", StringComparison.OrdinalIgnoreCase);

    public static GitLabMergeRequestRecord From(JsonElement element) => new()
    {
        Iid = GitLabJson.ReadLong(element, "iid"),
        Title = GitLabJson.ReadString(element, "title") ?? string.Empty,
        Description = GitLabJson.ReadString(element, "description"),
        Sha = GitLabJson.ReadString(element, "sha") ?? string.Empty,
        State = GitLabJson.ReadString(element, "state") ?? string.Empty,
        MergedAt = GitLabJson.ReadTimestamp(element, "merged_at"),
        Branch = GitLabJson.ReadString(element, "source_branch"),
        WebUrl = GitLabJson.ReadString(element, "web_url"),
        Author = element.ValueKind == JsonValueKind.Object &&
                 element.TryGetProperty("author", out var author)
            ? GitLabJson.ReadString(author, "username")
            : null,
        Pipeline = GitLabJson.ReadPipeline(element)
    };
}
