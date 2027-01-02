using System.Text.Json;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

public sealed record ReqGenSlotsReadResult
{
    public ReqGenSlots? Slots { get; init; }

    /// <summary>Why the file could not be read as a requirement; empty on success.</summary>
    public string Problem { get; init; } = string.Empty;

    public bool IsSuccess => Slots is not null;

    public static ReqGenSlotsReadResult Ok(ReqGenSlots slots) => new() { Slots = slots };

    public static ReqGenSlotsReadResult Fail(string problem) => new() { Problem = problem };
}

/// <summary>
/// Reads a requirement file back into the slots the confirmation records. It exists for one flow: a
/// requirement that was edited after confirmation is stale, and re-confirming it means reading the
/// text that is on disk now, not asking a model to propose it again.
///
/// The <c>polypane</c> item block wins for kind, process, owner, verification and links; the prose wins
/// for title, description, acceptance criteria and rationale. Anything outside those sections is left
/// where it is: the file is not rewritten by this path.
/// </summary>
public static class ReqGenSlotsReader
{
    private static readonly Regex TitlePattern = new(@"^#\s+(?<title>.+)$", RegexOptions.Compiled);
    private static readonly Regex MetaPattern = new(
        @"^-\s*(?<name>Identifier|Process|Verification|Owner)\s*:\s*(?<value>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SectionPattern = new(@"^##\s+(?<name>.+)$", RegexOptions.Compiled);

    public static ReqGenSlotsReadResult ReadFile(string path, string expectedId = "")
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return ReqGenSlotsReadResult.Fail("The requirement file is no longer on disk.");
        }

        return Read(File.ReadAllText(path), expectedId);
    }

    public static ReqGenSlotsReadResult Read(string markdown, string expectedId = "")
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return ReqGenSlotsReadResult.Fail("The requirement file is empty.");
        }

        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var item = ReadItemBlock(lines);
        if (item is null)
        {
            return ReqGenSlotsReadResult.Fail(
                "No polypane item block was found, so this file does not declare a requirement.");
        }

        var title = string.Empty;
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? current = null;
        var inFence = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                current = null;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            if (title.Length == 0 && TitlePattern.Match(line) is { Success: true } titleMatch)
            {
                title = titleMatch.Groups["title"].Value.Trim();
                continue;
            }

            if (SectionPattern.Match(line) is { Success: true } sectionMatch)
            {
                var name = sectionMatch.Groups["name"].Value.Trim();
                if (!sections.TryGetValue(name, out var body))
                {
                    body = [];
                    sections[name] = body;
                }

                current = body;
                continue;
            }

            if (current is not null)
            {
                current.Add(line);
                continue;
            }

            if (MetaPattern.Match(line) is { Success: true } metaMatch)
            {
                meta[metaMatch.Groups["name"].Value.Trim()] = Clean(metaMatch.Groups["value"].Value);
            }
        }

        var id = TraceIdentity.Normalize(item.Id);
        if (!ReqGenValidator.IsValidId(id))
        {
            return ReqGenSlotsReadResult.Fail($"'{item.Id}' is not a usable requirement identifier.");
        }

        if (expectedId.Length > 0 && !TraceIdentity.IsSameId(id, expectedId))
        {
            return ReqGenSlotsReadResult.Fail(
                $"The file documents {id}, not {TraceIdentity.Normalize(expectedId)}.");
        }

        var acceptance = Section(sections, "Acceptance criteria")
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            .Select(line => line[2..].Trim())
            .Where(line => line.Length > 0)
            .ToList();

        var slots = new ReqGenSlots
        {
            Id = id,
            Kind = item.Kind,
            Title = title.Length > 0 ? title : item.Title,
            Description = Join(Section(sections, "Description")),
            Acceptance = acceptance,
            Verification = item.Verification.Length > 0 ? item.Verification : Lookup(meta, "Verification"),
            Process = item.Process.Length > 0 ? item.Process : Lookup(meta, "Process"),
            Owner = item.Owner.Length > 0 ? item.Owner : Lookup(meta, "Owner"),
            Links = item.Links,
            Rationale = Join(Section(sections, "Rationale"))
        };

        return ReqGenSlotsReadResult.Ok(slots);
    }

    private static IReadOnlyList<string> Section(Dictionary<string, List<string>> sections, string name) =>
        sections.TryGetValue(name, out var lines) ? lines : [];

    private static string Join(IReadOnlyList<string> lines) =>
        string.Join('\n', lines).Trim();

    private static string Lookup(IReadOnlyDictionary<string, string> meta, string name) =>
        meta.TryGetValue(name, out var value) ? value : string.Empty;

    /// <summary>Strips the Markdown decoration people leave around a value: backticks and emphasis.</summary>
    private static string Clean(string value) => value.Trim().Trim('`', '*', '_').Trim();

    private sealed record ItemBlock(
        string Id,
        TraceNodeKind Kind,
        string Title,
        string Process,
        string Verification,
        string Owner,
        IReadOnlyList<string> Links);

    private static ItemBlock? ReadItemBlock(string[] lines)
    {
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            if (!trimmed.StartsWith("```polypane", StringComparison.Ordinal) &&
                !trimmed.StartsWith("~~~polypane", StringComparison.Ordinal))
            {
                continue;
            }

            var fence = trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~" : "```";
            var body = new List<string>();
            index++;
            while (index < lines.Length && !lines[index].Trim().StartsWith(fence, StringComparison.Ordinal))
            {
                body.Add(lines[index]);
                index++;
            }

            try
            {
                using var document = JsonDocument.Parse(string.Join('\n', body));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var id = root.TryGetProperty("id", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
                if (id.Length == 0)
                {
                    return null;
                }

                var kind = TraceNodeKind.SystemRequirement;
                if (root.TryGetProperty("kind", out var kindElement) && kindElement.GetString() is { } kindText)
                {
                    Enum.TryParse(kindText, ignoreCase: true, out kind);
                }

                var title = root.TryGetProperty("title", out var titleElement)
                    ? titleElement.GetString() ?? string.Empty
                    : string.Empty;

                var process = string.Empty;
                if (root.TryGetProperty("processes", out var processes) && processes.ValueKind == JsonValueKind.Array)
                {
                    process = processes.EnumerateArray()
                        .Select(entry => entry.GetString() ?? string.Empty)
                        .FirstOrDefault(value => value.Length > 0) ?? string.Empty;
                }

                var verification = string.Empty;
                var owner = string.Empty;
                if (root.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object)
                {
                    verification = ReadString(attributes, "verification");
                    owner = ReadString(attributes, "owner");
                }

                var links = new List<string>();
                if (root.TryGetProperty("links", out var linkArray) && linkArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in linkArray.EnumerateArray())
                    {
                        var target = entry.ValueKind == JsonValueKind.Object
                            ? ReadString(entry, "target")
                            : entry.GetString() ?? string.Empty;
                        if (target.Length > 0)
                        {
                            links.Add(TraceIdentity.Normalize(target));
                        }
                    }
                }

                return new ItemBlock(id, kind, title, process.Trim(), verification.Trim(), owner.Trim(), links);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
