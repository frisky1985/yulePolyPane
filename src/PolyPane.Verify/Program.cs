using System.Text.Json;
using PolyPane.Core.Traceability;

// Read-only gate for CI: the same checks a reviewer would ask for, without a display.
// Exit codes: 0 clean, 1 blocking findings, 2 the check could not run.

var json = args.Contains("--json", StringComparer.Ordinal);
var root = args.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal));

if (args.Any(argument => argument is "--help" or "-h"))
{
    Console.WriteLine("Usage: PolyPane.Verify [project-root] [--json]");
    Console.WriteLine("Checks the audit chain, its anchor, approval signatures, trace gaps and requirement confirmation records.");
    return 0;
}

root = string.IsNullOrWhiteSpace(root) ? Directory.GetCurrentDirectory() : root;
if (!Directory.Exists(root))
{
    Console.Error.WriteLine($"Project folder not found: {root}");
    return 2;
}

TraceGateReport report;
try
{
    report = await TraceGate.RunAsync(root);
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine($"The check could not run: {exception.Message}");
    return 2;
}

if (json)
{
    Console.WriteLine(JsonSerializer.Serialize(
        new
        {
            root = report.Root,
            pass = report.Pass,
            errors = report.ErrorCount,
            warnings = report.WarningCount,
            findings = report.Findings.Select(finding => new
            {
                code = finding.Code,
                message = finding.Message,
                error = finding.IsError
            }),
            requirementSignatures = report.RequirementSignatures is { } signatures
                ? new
                {
                    total = signatures.Total,
                    verified = signatures.Verified,
                    unsigned = signatures.Unsigned,
                    untrusted = signatures.Untrusted,
                    stale = signatures.Stale,
                    rejected = signatures.Rejected,
                    noRecord = signatures.NoRecord
                }
                : null
        },
        new JsonSerializerOptions { WriteIndented = true }));
}
else
{
    Console.WriteLine($"PolyPane gate · {report.Root}");
    foreach (var finding in report.Findings)
    {
        Console.WriteLine($"  {(finding.IsError ? "FAIL" : "warn")}  {finding.Code}: {finding.Message}");
    }

    if (report.RequirementSignatures is { Total: > 0 } summary)
    {
        Console.WriteLine($"  requirement confirmations: {summary.Text}");
    }

    Console.WriteLine(report.Findings.Count == 0
        ? "  clean: chain intact, approvals signed, no trace gaps"
        : $"  {report.ErrorCount} blocking, {report.WarningCount} warning(s)");
}

return report.Pass ? 0 : 1;
