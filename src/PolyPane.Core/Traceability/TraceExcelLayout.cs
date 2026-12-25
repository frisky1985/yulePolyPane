using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>A column role recognized in an Excel traceability template.</summary>
internal enum TraceExcelColumnRole
{
    Identifier,
    Title,
    Kind,
    Owner,
    Status,
    Downstream,
    TestCase,
    Verification,
    Result
}

/// <summary>
/// Recognizes the worksheet layout of professional ASPICE templates so that the
/// importer and the template exporter agree on one reading: bilingual headers
/// ("系统需求标识 System Requirement ID"), downstream and test-case columns, and
/// Chinese worksheet names.
/// </summary>
internal static class TraceExcelLayout
{
    private static readonly Dictionary<string, TraceNodeKind> ProcessKinds = new(StringComparer.Ordinal)
    {
        ["sys1"] = TraceNodeKind.StakeholderRequirement,
        ["sys2"] = TraceNodeKind.SystemRequirement,
        ["sys3"] = TraceNodeKind.SystemArchitecture,
        ["sys4"] = TraceNodeKind.SystemIntegrationTest,
        ["sys5"] = TraceNodeKind.SystemQualificationTest,
        ["swe1"] = TraceNodeKind.SoftwareRequirement,
        ["swe2"] = TraceNodeKind.SoftwareArchitecture,
        ["swe3"] = TraceNodeKind.SoftwareDetailedDesign,
        ["swe4"] = TraceNodeKind.UnitTest,
        ["swe5"] = TraceNodeKind.SoftwareIntegrationTest,
        ["swe6"] = TraceNodeKind.SoftwareQualificationTest,
        ["hwe1"] = TraceNodeKind.HardwareRequirement,
        ["hwe2"] = TraceNodeKind.HardwareArchitecture,
        ["hwe3"] = TraceNodeKind.HardwareDetailedDesign,
        ["hwe4"] = TraceNodeKind.HardwareQualificationTest
    };

    /// <summary>
    /// Chinese worksheet names found in professional templates. Integration hints
    /// come before verification hints so "系统集成验证清单" is not read as a
    /// qualification test sheet.
    /// </summary>
    private static readonly (string Fragment, TraceNodeKind Kind)[] SheetHints =
    [
        ("涉众需求", TraceNodeKind.StakeholderRequirement),
        ("系统需求", TraceNodeKind.SystemRequirement),
        ("系统架构", TraceNodeKind.SystemArchitecture),
        ("系统集成", TraceNodeKind.SystemIntegrationTest),
        ("系统验证", TraceNodeKind.SystemQualificationTest),
        ("系统合格性", TraceNodeKind.SystemQualificationTest),
        ("软件集成", TraceNodeKind.SoftwareIntegrationTest),
        ("软件验证", TraceNodeKind.SoftwareQualificationTest),
        ("软件合格性", TraceNodeKind.SoftwareQualificationTest),
        ("软件需求", TraceNodeKind.SoftwareRequirement),
        ("软件架构", TraceNodeKind.SoftwareArchitecture),
        ("软件详设", TraceNodeKind.SoftwareDetailedDesign),
        ("硬件需求", TraceNodeKind.HardwareRequirement),
        ("硬件架构", TraceNodeKind.HardwareArchitecture),
        ("硬件详设", TraceNodeKind.HardwareDetailedDesign),
        ("硬件详细设计", TraceNodeKind.HardwareDetailedDesign),
        ("硬件验证", TraceNodeKind.HardwareQualificationTest),
        ("硬件合格性", TraceNodeKind.HardwareQualificationTest),
        ("详细设计", TraceNodeKind.SoftwareDetailedDesign),
        ("代码单元", TraceNodeKind.CodeUnit),
        ("软件单元", TraceNodeKind.UnitTest),
        ("单元验证", TraceNodeKind.UnitTest)
    ];

    private static readonly string[] DownstreamHeaders = ["下游", "downstream"];
    private static readonly string[] TestCaseHeaders = ["测试用例", "验证用例", "testcase", "verificationcase"];

    private static readonly Dictionary<(TraceNodeKind Source, TraceNodeKind Target), TraceRelationKind> RelationsByKinds =
        new()
        {
            [(TraceNodeKind.StakeholderRequirement, TraceNodeKind.SystemRequirement)] = TraceRelationKind.Refines,
            [(TraceNodeKind.SystemRequirement, TraceNodeKind.SystemArchitecture)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SystemRequirement, TraceNodeKind.SoftwareArchitecture)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SystemRequirement, TraceNodeKind.HardwareArchitecture)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SystemArchitecture, TraceNodeKind.SystemArchitecture)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SystemArchitecture, TraceNodeKind.SoftwareArchitecture)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SystemRequirement)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SystemArchitecture)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SoftwareArchitecture)] = TraceRelationKind.Implements,
            [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.SoftwareDetailedDesign)] = TraceRelationKind.Implements,
            [(TraceNodeKind.SoftwareRequirement, TraceNodeKind.CodeUnit)] = TraceRelationKind.Implements,
            [(TraceNodeKind.SoftwareArchitecture, TraceNodeKind.SoftwareDetailedDesign)] = TraceRelationKind.Implements,
            [(TraceNodeKind.SoftwareArchitecture, TraceNodeKind.CodeUnit)] = TraceRelationKind.Implements,
            [(TraceNodeKind.SoftwareDetailedDesign, TraceNodeKind.CodeUnit)] = TraceRelationKind.Implements,
            [(TraceNodeKind.HardwareRequirement, TraceNodeKind.SystemRequirement)] = TraceRelationKind.AllocatedTo,
            [(TraceNodeKind.HardwareRequirement, TraceNodeKind.HardwareArchitecture)] = TraceRelationKind.Implements,
            [(TraceNodeKind.HardwareRequirement, TraceNodeKind.HardwareDetailedDesign)] = TraceRelationKind.Implements,
            [(TraceNodeKind.HardwareArchitecture, TraceNodeKind.HardwareDetailedDesign)] = TraceRelationKind.Implements
        };

    private static readonly char[] ReferenceSeparators = [';', ',', '，', '、', '/', '\n', '\r'];

    private static readonly Regex ReferenceIdPattern = new(
        @"^[A-Za-z][A-Za-z0-9._-]*$",
        RegexOptions.CultureInvariant);

    /// <summary>Normalizes a header or value to lowercase letters and digits.</summary>
    public static string Normalize(string value) =>
        new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>Resolves what a header cell means, or <c>null</c> when it is not a known column.</summary>
    public static TraceExcelColumnRole? ResolveRole(string header)
    {
        var normalized = Normalize(header);
        if (normalized.Length == 0)
        {
            return null;
        }

        if (DownstreamHeaders.Any(fragment => normalized.Contains(fragment, StringComparison.Ordinal)))
        {
            return TraceExcelColumnRole.Downstream;
        }

        if (TestCaseHeaders.Any(fragment => normalized.Contains(fragment, StringComparison.Ordinal)))
        {
            return TraceExcelColumnRole.TestCase;
        }

        if (IsIdentifier(normalized))
        {
            return TraceExcelColumnRole.Identifier;
        }

        if (EndsWithAny(normalized, "title", "name", "subject", "标题", "名称"))
        {
            return TraceExcelColumnRole.Title;
        }

        if (EndsWithAny(normalized, "kind", "type", "类型", "种类"))
        {
            return TraceExcelColumnRole.Kind;
        }

        if (EndsWithAny(normalized, "owner", "responsible", "负责人", "责任人", "所有者"))
        {
            return TraceExcelColumnRole.Owner;
        }

        if (EndsWithAny(normalized, "status", "状态"))
        {
            return TraceExcelColumnRole.Status;
        }

        if (normalized.Contains("result", StringComparison.Ordinal) ||
            normalized.Contains("结果", StringComparison.Ordinal))
        {
            return TraceExcelColumnRole.Result;
        }

        return normalized.Contains("verification", StringComparison.Ordinal) ||
               normalized.Contains("验证方法", StringComparison.Ordinal) ||
               normalized.Contains("验证方式", StringComparison.Ordinal)
            ? TraceExcelColumnRole.Verification
            : null;
    }

    private static bool EndsWithAny(string normalized, params string[] suffixes) =>
        suffixes.Any(suffix => normalized.EndsWith(suffix, StringComparison.Ordinal));

    private static bool IsIdentifier(string normalized) =>
        normalized is "id" or "identifier"
        || (normalized.Length > 2 && normalized.EndsWith("id", StringComparison.Ordinal))
        || normalized.EndsWith("identifier", StringComparison.Ordinal)
        || normalized.EndsWith("标识", StringComparison.Ordinal)
        || normalized.EndsWith("编号", StringComparison.Ordinal);

    /// <summary>Infers the node kind a worksheet carries, from its name.</summary>
    public static TraceNodeKind? HintKind(string sheetName)
    {
        var normalized = Normalize(sheetName);
        if (ProcessKinds.TryGetValue(normalized, out var processKind))
        {
            return processKind;
        }

        foreach (var (fragment, hinted) in SheetHints)
        {
            if (sheetName.Contains(fragment, StringComparison.Ordinal))
            {
                return hinted;
            }
        }

        return null;
    }

    public static bool IsTestKind(TraceNodeKind kind) => kind is
        TraceNodeKind.SystemIntegrationTest or
        TraceNodeKind.SystemQualificationTest or
        TraceNodeKind.UnitTest or
        TraceNodeKind.SoftwareIntegrationTest or
        TraceNodeKind.SoftwareQualificationTest or
        TraceNodeKind.HardwareQualificationTest;

    /// <summary>The relation PolyPane expects between two kinds, or <c>null</c> when there is no rule.</summary>
    public static TraceRelationKind? RelationFor(TraceNodeKind source, TraceNodeKind target)
    {
        if (IsTestKind(target))
        {
            return TraceRelationKind.VerifiedBy;
        }

        return RelationsByKinds.TryGetValue((source, target), out var relation) ? relation : null;
    }

    public static IEnumerable<string> SplitReferences(string value) =>
        value.Split(ReferenceSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Accepts <c>[[ID]]</c>, plain identifiers, and cells that append a title or note.</summary>
    public static string ParseReferenceId(string value)
    {
        var text = TraceIdentity.Normalize(value);
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (text.StartsWith("[[", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal))
        {
            text = text[2..^2].Trim();
        }

        var cut = text.IndexOfAny([' ', '\t', '(', '（', ':', '：', '[']);
        if (cut > 0)
        {
            text = text[..cut];
        }

        return ReferenceIdPattern.IsMatch(text) ? text : string.Empty;
    }

    /// <summary>Column letter for a zero-based index, e.g. 26 becomes <c>AA</c>.</summary>
    public static string ColumnName(int index)
    {
        var name = string.Empty;
        index++;
        while (index > 0)
        {
            var remainder = (index - 1) % 26;
            name = (char)('A' + remainder) + name;
            index = (index - 1) / 26;
        }

        return name;
    }

    /// <summary>Zero-based column index of a cell reference such as <c>AB12</c>, or -1.</summary>
    public static int ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return -1;
        }

        var index = 0;
        var letters = 0;
        foreach (var character in reference)
        {
            if (!char.IsAsciiLetter(character))
            {
                break;
            }

            index = index * 26 + char.ToUpperInvariant(character) - 'A' + 1;
            letters++;
        }

        return letters == 0 ? -1 : index - 1;
    }
}
