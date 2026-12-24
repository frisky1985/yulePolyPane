using System.Text.Json;
using System.Text.Json.Serialization;

namespace PolyPane.Core.Team;

/// <summary>Numbers the team server displays for a project; they mirror the desktop header.</summary>
public sealed record TeamCounts
{
    public int Nodes { get; init; }
    public int Relations { get; init; }
    public int Gaps { get; init; }
    public int Suspects { get; init; }
    public int Documents { get; init; }
}

/// <summary>One read-only push of a project's current state, produced by the desktop app.</summary>
public sealed record TeamSnapshot
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public required string ProjectId { get; init; }

    public required string Name { get; init; }

    public required string Revision { get; init; }

    /// <summary>Assessment status of the push, e.g. <c>Ready</c> or <c>Incomplete</c>.</summary>
    public required string Status { get; init; }

    public required DateTimeOffset PushedAt { get; init; }

    public string Baseline { get; init; } = string.Empty;

    public string Summary { get; init; } = string.Empty;

    public required TeamCounts Counts { get; init; }
}

/// <summary>What the project list returns; the full snapshot stays on the detail route.</summary>
public sealed record TeamProjectSummary
{
    public required string ProjectId { get; init; }

    public required string Name { get; init; }

    public required string Revision { get; init; }

    public required string Status { get; init; }

    public required DateTimeOffset PushedAt { get; init; }

    public required TeamCounts Counts { get; init; }

    public static TeamProjectSummary From(TeamSnapshot snapshot) => new()
    {
        ProjectId = snapshot.ProjectId,
        Name = snapshot.Name,
        Revision = snapshot.Revision,
        Status = snapshot.Status,
        PushedAt = snapshot.PushedAt,
        Counts = snapshot.Counts
    };
}

public sealed record TeamPushResult(bool Success, string Message)
{
    public static TeamPushResult Ok(string message) => new(true, message);

    public static TeamPushResult Fail(string message) => new(false, message);
}

/// <summary>Shared serializer settings so the desktop and the server agree on casing.</summary>
public static class TeamJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
}
