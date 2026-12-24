using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Renders the coverage list as derived CSV. Counts are repeated in a header block so
/// a reviewer can read the totals without opening the data rows.
/// </summary>
public static class TraceCoverageExport
{
    public const string FileNamePrefix = "coverage-";

    public static string RenderCsv(TraceTestCoverage coverage)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        var builder = new StringBuilder();
        builder.Append("# covered=").Append(coverage.Covered)
            .Append(",failed=").Append(coverage.Failed)
            .Append(",blocked=").Append(coverage.Blocked)
            .Append(",not_run=").Append(coverage.NotRun)
            .Append(",uncovered=").Append(coverage.Uncovered)
            .Append('\n');
        builder.Append("Requirement,State,VerificationTests\n");
        foreach (var entry in coverage.Entries)
        {
            builder.Append(Escape(entry.RequirementId)).Append(',')
                .Append(Escape(StateLabel(entry.State))).Append(',')
                .Append(Escape(string.Join("; ", entry.TestIds))).Append('\n');
        }

        return builder.ToString();
    }

    public static string StateLabel(TraceCoverageState state) => state switch
    {
        TraceCoverageState.Covered => "covered",
        TraceCoverageState.Failed => "failed",
        TraceCoverageState.Blocked => "blocked",
        TraceCoverageState.NotRun => "not_run",
        _ => "uncovered"
    };

    private static string Escape(string value) =>
        value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
}
