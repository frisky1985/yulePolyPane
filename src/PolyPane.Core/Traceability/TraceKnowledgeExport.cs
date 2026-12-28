using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Renders the visible knowledge graph as CSV. Counts sit in a comment header so a
/// reviewer can read the totals without scanning every row; gaps reuse the same
/// flag names the view shows.
/// </summary>
public static class TraceKnowledgeExport
{
    public const string FileNamePrefix = "graph-";

    public static string RenderCsv(TraceKnowledgeMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var builder = new StringBuilder();
        builder.Append("# items=").Append(map.ItemCount)
            .Append(",documents=").Append(map.DocumentCount)
            .Append(",gaps=").Append(map.GapCount)
            .Append(",links=").Append(map.Edges.Count)
            .Append('\n');
        if (map.HiddenCount > 0)
        {
            builder.Append("# hidden=").Append(map.HiddenCount).Append('\n');
        }

        builder.Append("Lane,Type,Id,Title,Status,Gaps\n");
        foreach (var node in map.Nodes.OrderBy(node => node.Lane).ThenBy(node => node.Y).ThenBy(node => node.X))
        {
            builder.Append(Escape(node.Process)).Append(',')
                .Append(node.Type == TraceKnowledgeNodeType.Document ? "document" : "item").Append(',')
                .Append(Escape(node.Id)).Append(',')
                .Append(Escape(node.Label)).Append(',')
                .Append(Escape(node.StatusText)).Append(',')
                .Append(Escape(node.GapText)).Append('\n');
        }

        return builder.ToString();
    }

    private static string Escape(string value) =>
        value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
}
