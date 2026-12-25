using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PolyPane.Core.Traceability;

public enum TraceImportPatchAction
{
    Append,
    Rewrite,
    Skip
}

/// <summary>One item of a patch: append a new declaration, rewrite an existing block, or skip.</summary>
public sealed record TraceImportPatchEntry(
    TraceImportItem Item,
    TraceImportPatchAction Action,
    string FilePath,
    string Detail,
    bool UpdatesLinks);

public sealed record TraceImportPatchPlan
{
    public IReadOnlyList<TraceImportPatchEntry> Entries { get; init; } = [];
    public string AppendPath { get; init; } = string.Empty;
    public string AppendMarkdown { get; init; } = string.Empty;

    public int Appended => Entries.Count(entry => entry.Action == TraceImportPatchAction.Append);
    public int Rewritten => Entries.Count(entry => entry.Action == TraceImportPatchAction.Rewrite);
    public int Skipped => Entries.Count(entry => entry.Action == TraceImportPatchAction.Skip);
    public bool IsEmpty => Appended == 0 && Rewritten == 0;

    public IReadOnlyList<string> Notes =>
    [
        .. Entries
            .Where(entry => entry.Action == TraceImportPatchAction.Skip)
            .Select(entry => $"{entry.Item.Id}: {entry.Detail}")
    ];
}

public sealed record TraceImportPatchResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Skipped,
    int Appended,
    int Rewritten)
{
    public bool Changed => Appended > 0 || Rewritten > 0;

    public string Summary => Changed
        ? $"{Appended} appended · {Rewritten} rewritten · {Skipped.Count} skipped"
        : $"nothing to write · {Skipped.Count} skipped";
}

/// <summary>
/// Turns an import diff into a reviewable patch: new items are appended to the import
/// target, existing declarations get their title, kind and links rewritten in place.
/// Every other property of the block (processes, attributes, comments) is preserved,
/// and the source workbook is only read.
/// </summary>
public static class TraceImportPatcher
{
    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly UTF8Encoding Utf8 = new(false);

    public static TraceImportPatchPlan Plan(
        TraceImportResult import,
        TraceGraph graph,
        string projectRoot,
        string appendRelativePath)
    {
        ArgumentNullException.ThrowIfNull(import);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(appendRelativePath);

        var diff = TraceImportDiffer.Compare(import, graph);
        if (diff.IsEmpty)
        {
            return new TraceImportPatchPlan();
        }

        var added = diff.Changes
            .Where(change => change.Code == TraceImportChangeCode.Added)
            .Select(change => TraceIdentity.CreateKey(change.Identifier))
            .ToHashSet(StringComparer.Ordinal);
        var changed = diff.Changes
            .Where(change => change.Code is TraceImportChangeCode.Changed
                or TraceImportChangeCode.LinkAdded
                or TraceImportChangeCode.LinkRemoved)
            .Select(change => TraceIdentity.CreateKey(change.Identifier))
            .ToHashSet(StringComparer.Ordinal);
        var linkKinds = import.Items
            .Where(item => item.Links.Count > 0)
            .Select(item => item.Kind)
            .ToHashSet();

        var root = Path.GetFullPath(projectRoot);
        var appendPath = Path.GetFullPath(Path.Combine(root, appendRelativePath));
        var entries = new List<TraceImportPatchEntry>();
        var blocks = new List<string>();

        foreach (var item in import.Items)
        {
            var key = TraceIdentity.CreateKey(item.Id);
            if (added.Contains(key))
            {
                entries.Add(new TraceImportPatchEntry(
                    item,
                    TraceImportPatchAction.Append,
                    appendPath,
                    $"new {item.Kind}",
                    linkKinds.Contains(item.Kind)));
                blocks.Add(TraceImportDeclaration.Render(
                    item,
                    links: [.. item.Links.Select(link => new TraceImportLink(link.Kind, link.Target))]));
                continue;
            }

            if (!changed.Contains(key))
            {
                continue;
            }

            if (!graph.TryGetNode(item.Id, out var node) ||
                string.IsNullOrWhiteSpace(node.Source.FilePath))
            {
                entries.Add(new TraceImportPatchEntry(
                    item,
                    TraceImportPatchAction.Skip,
                    string.Empty,
                    "the current declaration has no source file",
                    false));
                continue;
            }

            entries.Add(new TraceImportPatchEntry(
                item,
                TraceImportPatchAction.Rewrite,
                Path.GetFullPath(Path.Combine(root, node.Source.FilePath)),
                "existing declaration",
                linkKinds.Contains(item.Kind)));
        }

        return new TraceImportPatchPlan
        {
            Entries = entries,
            AppendPath = appendPath,
            AppendMarkdown = string.Join("\n\n", blocks)
        };
    }

    public static async Task<TraceImportPatchResult> ApplyAsync(
        TraceImportPatchPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var files = new List<string>();
        var skipped = new List<string>();
        var appended = 0;
        var rewritten = 0;

        if (plan.AppendMarkdown.Length > 0)
        {
            var directory = Path.GetDirectoryName(plan.AppendPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var content = File.Exists(plan.AppendPath)
                ? (await File.ReadAllTextAsync(plan.AppendPath, cancellationToken).ConfigureAwait(false)).TrimEnd() +
                  "\n\n" + plan.AppendMarkdown + "\n"
                : plan.AppendMarkdown + "\n";
            await WriteAsync(plan.AppendPath, content, cancellationToken).ConfigureAwait(false);
            files.Add(plan.AppendPath);
            appended = plan.Entries.Count(entry => entry.Action == TraceImportPatchAction.Append);
        }

        foreach (var entry in plan.Entries.Where(entry => entry.Action == TraceImportPatchAction.Rewrite))
        {
            if (!File.Exists(entry.FilePath))
            {
                skipped.Add($"{entry.Item.Id}: '{Path.GetFileName(entry.FilePath)}' no longer exists");
                continue;
            }

            var text = await File.ReadAllTextAsync(entry.FilePath, cancellationToken).ConfigureAwait(false);
            var usesWindowsNewLines = text.Contains("\r\n", StringComparison.Ordinal);
            var newLine = usesWindowsNewLines ? "\r\n" : "\n";
            var lines = text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n')
                .ToList();

            var block = FindBlock(lines, entry.Item.Id);
            if (block is not { } found)
            {
                skipped.Add($"{entry.Item.Id}: no polypane block in '{Path.GetFileName(entry.FilePath)}'");
                continue;
            }

            var json = string.Join('\n', lines[(found.Open + 1)..found.Close]);
            if (JsonNode.Parse(json) is not JsonObject declaration)
            {
                skipped.Add($"{entry.Item.Id}: the block is not a JSON object");
                continue;
            }

            if (entry.Item.Title.Length > 0)
            {
                declaration["title"] = entry.Item.Title;
            }

            declaration["kind"] = entry.Item.Kind.ToString();
            UpdateAttribute(declaration, TraceAttributeNames.Owner, entry.Item.Owner);
            UpdateAttribute(declaration, TraceAttributeNames.Status, entry.Item.Status);
            UpdateAttribute(declaration, TraceAttributeNames.Verification, entry.Item.Verification);
            UpdateAttribute(declaration, TraceAttributeNames.Result, entry.Item.Result);
            if (entry.UpdatesLinks)
            {
                var links = new JsonArray();
                foreach (var link in entry.Item.Links)
                {
                    links.Add(new JsonObject
                    {
                        ["type"] = link.Kind.ToDeclarationName(),
                        ["target"] = link.Target
                    });
                }

                declaration["links"] = links;
            }

            var indentation = lines[found.Open + 1].Length - lines[found.Open + 1].TrimStart().Length;
            var prefix = new string(' ', indentation);
            lines.RemoveRange(found.Open + 1, found.Close - found.Open - 1);
            lines.Insert(found.Open + 1, prefix + declaration.ToJsonString(CompactOptions));

            await WriteAsync(entry.FilePath, string.Join(newLine, lines), cancellationToken).ConfigureAwait(false);
            if (!files.Contains(entry.FilePath, StringComparer.Ordinal))
            {
                files.Add(entry.FilePath);
            }

            rewritten++;
        }

        return new TraceImportPatchResult(files, skipped, appended, rewritten);
    }

    private static void UpdateAttribute(JsonObject declaration, string name, string value)
    {
        if (value.Length == 0)
        {
            return;
        }

        if (declaration["attributes"] is not JsonObject attributes)
        {
            attributes = [];
            declaration["attributes"] = attributes;
        }

        attributes[name] = value;
    }

    private static (int Open, int Close)? FindBlock(List<string> lines, string nodeId)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            var opening = lines[index].TrimStart();
            if (!opening.StartsWith("```", StringComparison.Ordinal) ||
                !string.Equals(opening[3..].Trim(), "polypane", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var close = -1;
            for (var probe = index + 1; probe < lines.Count; probe++)
            {
                if (lines[probe].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    close = probe;
                    break;
                }
            }

            if (close < 0)
            {
                return null;
            }

            var content = string.Join('\n', lines[(index + 1)..close]);
            if (JsonNode.Parse(content) is JsonObject block &&
                block["id"] is JsonValue idValue &&
                idValue.TryGetValue<string>(out var id) &&
                TraceIdentity.IsSameId(id, nodeId))
            {
                return (index, close);
            }

            index = close;
        }

        return null;
    }

    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, Utf8, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
