using System.Text.Json;
using PolyPane.Core.Traceability;

// Read-only gate for CI: the same checks a reviewer would ask for, without a display.
// Exit codes: 0 clean, 1 blocking findings, 2 the check could not run.

var json = args.Contains("--json", StringComparer.Ordinal);

if (args.Any(argument => argument is "--help" or "-h"))
{
    Console.WriteLine("Usage: PolyPane.Verify [project-root] [--json] [--requirement <ID>]...");
    Console.WriteLine("Checks the audit chain, its anchor, approval signatures, trace gaps and requirement confirmation records.");
    Console.WriteLine("With --requirement, checks only those requirements and exits 0 when every one of them verifies.");
    return 0;
}

// --requirement takes a value, so it must not be mistaken for the project root.
string? rootArgument = null;
var requirementIds = new List<string>();
for (var index = 0; index < args.Length; index++)
{
    var argument = args[index];
    if (argument is "--requirement" or "-r")
    {
        if (index + 1 < args.Length)
        {
            requirementIds.Add(args[++index]);
        }

        continue;
    }

    if (argument.StartsWith("--", StringComparison.Ordinal))
    {
        continue;
    }

    rootArgument ??= argument;
}

var root = string.IsNullOrWhiteSpace(rootArgument) ? Directory.GetCurrentDirectory() : rootArgument;
if (!Directory.Exists(root))
{
    Console.Error.WriteLine($"Project folder not found: {root}");
    return 2;
}

if (requirementIds.Count > 0)
{
    return await ReportRequirementsAsync(root, requirementIds, json);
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

/// <summary>
/// One requirement at a time, in the shape a reviewer can paste into an audit note. Exit code 0 means
/// every requested requirement verified; anything else means at least one did not.
/// </summary>
static async Task<int> ReportRequirementsAsync(string root, List<string> requirementIds, bool json)
{
    IReadOnlyList<ReqGenRecordCheckResult> results;
    try
    {
        results = await ReqGenRecordCheck.VerifyManyAsync(root, requirementIds);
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
                root = Path.GetFullPath(root),
                verified = results.All(result => result.Status == TraceSignatureStatus.Verified),
                requirements = results.Select(result => new
                {
                    id = result.RequirementId,
                    status = ReqGenSignatureVerifier.Label(result.Status),
                    detail = result.Detail,
                    problem = result.Problem,
                    actor = result.Actor,
                    at = result.At,
                    keyId = result.KeyId,
                    record = result.RecordPath,
                    hasRecord = result.HasRecord
                })
            },
            new JsonSerializerOptions { WriteIndented = true }));
    }
    else
    {
        Console.WriteLine($"PolyPane requirement check · {Path.GetFullPath(root)}");
        foreach (var result in results)
        {
            Console.WriteLine(
                $"  {result.RequirementId}  {ReqGenSignatureVerifier.Label(result.Status),-10}  {result.Detail}");
            if (result.RecordPath.Length > 0)
            {
                Console.WriteLine($"      record: {result.RecordPath}");
            }

            if (result.Problem.Length > 0)
            {
                Console.WriteLine($"      problem: {result.Problem}");
            }
        }

        Console.WriteLine(results.All(result => result.Status == TraceSignatureStatus.Verified)
            ? "  verified: every requested requirement is signed by a trusted key over its current text"
            : $"  {results.Count(result => result.Status != TraceSignatureStatus.Verified)} of " +
              $"{results.Count} requirement(s) did not verify");
    }

    return results.All(result => result.Status == TraceSignatureStatus.Verified) ? 0 : 1;
}
