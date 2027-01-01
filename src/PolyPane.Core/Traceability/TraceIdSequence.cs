using System.Globalization;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Proposes the business identifier for a work product that is about to be created.
///
/// The prefix is the one the project already uses in that module — a team that writes
/// <c>STKH-001</c> gets <c>STKH-002</c>, one that writes <c>SYS1-001</c> gets <c>SYS1-002</c> —
/// falling back to the convention for the kind or the process. The number is the highest one
/// used for that prefix anywhere in the project plus one. Numbers are never recycled: a retired
/// identifier that came back would quietly re-point every earlier review record, baseline diff
/// and audit entry that still refers to it.
/// </summary>
public static class TraceIdSequence
{
    private const int Digits = 3;
    private const string DocumentPrefix = "DOC";

    private static readonly Dictionary<TraceNodeKind, string> KindPrefixes = new()
    {
        [TraceNodeKind.StakeholderRequirement] = "STKH",
        [TraceNodeKind.SystemRequirement] = "SYSR",
        [TraceNodeKind.SystemArchitecture] = "SYSA",
        [TraceNodeKind.SystemIntegrationTest] = "SYSIT",
        [TraceNodeKind.SystemQualificationTest] = "SYSQ",
        [TraceNodeKind.SoftwareRequirement] = "SWER",
        [TraceNodeKind.SoftwareArchitecture] = "SWEA",
        [TraceNodeKind.SoftwareDetailedDesign] = "SWDD",
        [TraceNodeKind.CodeUnit] = "CODE",
        [TraceNodeKind.UnitTest] = "UT",
        [TraceNodeKind.SoftwareIntegrationTest] = "SWIT",
        [TraceNodeKind.SoftwareQualificationTest] = "SWEQ",
        [TraceNodeKind.HardwareRequirement] = "HWER",
        [TraceNodeKind.HardwareArchitecture] = "HWEA",
        [TraceNodeKind.HardwareDetailedDesign] = "HWDD",
        [TraceNodeKind.HardwareQualificationTest] = "HWEQ"
    };

    /// <summary>The prefix a project is expected to use when a module has no items yet.</summary>
    public static string DefaultPrefix(TraceNodeKind kind) =>
        KindPrefixes.TryGetValue(kind, out var prefix) ? prefix : "ITEM";

    /// <summary>
    /// Identifier for the next item of <paramref name="kind"/>: the prefix already used by the
    /// module's own items, the highest number for that prefix anywhere in the project, plus one.
    /// </summary>
    public static string NextItemId(
        TraceNodeKind kind,
        IEnumerable<string> idsInModule,
        IEnumerable<string> idsInProject)
    {
        var prefix = PrefixOfFirst(idsInModule) ?? DefaultPrefix(kind);
        return prefix + "-" + NextNumber(prefix, idsInProject);
    }

    /// <summary>
    /// Identifier for the next managed document of a module, e.g. <c>DOC-SYS1-002</c>. Documents
    /// live under one folder per process, so each module runs its own sequence.
    /// </summary>
    public static string NextDocumentId(string? process, IEnumerable<string> idsInProject)
    {
        var token = ProcessToken(process);
        var prefix = token.Length == 0 ? DocumentPrefix : DocumentPrefix + "-" + token;
        return prefix + "-" + NextNumber(prefix, idsInProject);
    }

    /// <summary><c>SYS.1</c> becomes <c>SYS1</c>; an empty or unknown process yields an empty token.</summary>
    public static string ProcessToken(string? process)
    {
        var value = TraceIdentity.Normalize(process);
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();
    }

    private static string? PrefixOfFirst(IEnumerable<string>? ids)
    {
        foreach (var id in ids ?? [])
        {
            var match = SequencePattern.Match(TraceIdentity.Normalize(id));
            if (match.Success)
            {
                return match.Groups["prefix"].Value;
            }
        }

        return null;
    }

    private static string NextNumber(string prefix, IEnumerable<string>? ids)
    {
        var highest = 0;
        foreach (var id in ids ?? [])
        {
            var match = SequencePattern.Match(TraceIdentity.Normalize(id));
            if (!match.Success ||
                !string.Equals(match.Groups["prefix"].Value, prefix, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(match.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                continue;
            }

            highest = Math.Max(highest, number);
        }

        return (highest + 1).ToString(new string('0', Digits), CultureInfo.InvariantCulture);
    }

    private static readonly Regex SequencePattern = new(
        "^(?<prefix>[A-Za-z][A-Za-z0-9]*(?:-[A-Za-z][A-Za-z0-9]*)*)-(?<number>[0-9]+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
}
