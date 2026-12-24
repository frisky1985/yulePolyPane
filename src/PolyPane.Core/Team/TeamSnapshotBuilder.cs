using PolyPane.Core.Traceability;

namespace PolyPane.Core.Team;

/// <summary>
/// Turns the local graph into the snapshot the team server stores. It copies numbers the
/// desktop already shows; it never recomputes coverage, so a team view cannot disagree with
/// the project's own Coverage view.
/// </summary>
public static class TeamSnapshotBuilder
{
    public static TeamSnapshot Build(
        string projectId,
        string name,
        string revision,
        string baseline,
        TraceGraph graph,
        TraceAssuranceReport report,
        int documentCount,
        DateTimeOffset pushedAt)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(projectId))
        {
            throw new ArgumentException("A project id is required.", nameof(projectId));
        }

        return new TeamSnapshot
        {
            ProjectId = projectId,
            Name = string.IsNullOrWhiteSpace(name) ? projectId : name,
            Revision = revision ?? string.Empty,
            Baseline = baseline ?? string.Empty,
            Status = report.Status.ToString(),
            Summary = report.Summary,
            PushedAt = pushedAt,
            Counts = new TeamCounts
            {
                Nodes = graph.Nodes.Count,
                Relations = graph.Relations.Count,
                Gaps = report.GapCount,
                Suspects = report.SuspectCount,
                Documents = documentCount
            }
        };
    }

    /// <summary>Falls back to the folder name, lowercased and limited to URL-safe characters.</summary>
    public static string SuggestProjectId(string projectRoot)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(projectRoot));
        if (string.IsNullOrWhiteSpace(name))
        {
            return "project";
        }

        var buffer = new char[name.Length];
        var length = 0;
        foreach (var character in name.ToLowerInvariant())
        {
            var keep = char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.';
            buffer[length++] = keep ? character : '-';
        }

        var id = new string(buffer, 0, length).Trim('-', '.');
        return string.IsNullOrEmpty(id) ? "project" : id;
    }
}
