using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace PolyPane.Core.Traceability;

public sealed record TraceReqifMappingEntry(
    string Kind,
    string ItemId,
    string SpecObjectId,
    string Title);

public sealed record TraceReqifFile(string Name, string Sha256, long Length);

public sealed record TraceReqifManifest
{
    public required string BaselineId { get; init; }
    public required string BaselineContentHash { get; init; }
    public required string SourceRevision { get; init; }
    public required DateTimeOffset FrozenAt { get; init; }
    public required DateTimeOffset ExportedAt { get; init; }
    public required string ToolId { get; init; }
    public required string ReqifVersion { get; init; }
    public required int ItemCount { get; init; }
    public required int RelationCount { get; init; }
    public required int SkippedRelationCount { get; init; }
    public required bool SelfVerified { get; init; }
    public required IReadOnlyList<TraceReqifFile> Files { get; init; }

    /// <summary>Confirmation summary read at export time; the XML itself is unchanged.</summary>
    public TraceExportConfirmations? Confirmations { get; init; }
}

public sealed record TraceReqifExportResult(
    string DirectoryPath,
    string BaselineId,
    string ManifestPath,
    int ItemCount,
    int RelationCount,
    int SkippedRelationCount,
    bool SelfVerified,
    IReadOnlyList<TraceReqifFile> Files);

/// <summary>
/// Writes a frozen baseline as a ReqIF 1.2 exchange file. Items become spec objects
/// carrying their kind, processes, revision and declared attributes; relations become
/// spec relations. A readable ID mapping and a SHA-256 manifest sit next to the XML,
/// and the exporter re-parses its own output before anything is published.
/// </summary>
public sealed class TraceReqifExporter
{
    public const string ReqifVersion = "1.2";
    public const string ToolId = "PolyPane";

    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _projectRoot;    public TraceReqifExporter(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public string ExportsRoot => Path.Combine(_projectRoot, "exports", "reqif");

    public async Task<TraceReqifExportResult> ExportAsync(
        TraceBaseline baseline,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (!TraceBaselineHasher.Verify(baseline))
        {
            throw new InvalidDataException(
                $"Baseline '{baseline.BaselineId}' failed its integrity check and cannot be exported.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var projectName = new DirectoryInfo(_projectRoot).Name;
        var projection = TraceReqifContent.Build(projectName, baseline, exportedAt);

        Directory.CreateDirectory(ExportsRoot);
        var packageName = CreatePackageName(baseline.BaselineId, exportedAt);
        var destination = Path.Combine(ExportsRoot, packageName);
        for (var suffix = 2; Directory.Exists(destination); suffix++)
        {
            destination = Path.Combine(ExportsRoot, $"{packageName}-{suffix}");
        }

        var temporary = Path.Combine(ExportsRoot, $".{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            var reqifPath = Path.Combine(temporary, "trace.reqif");
            var settings = new XmlWriterSettings
            {
                Indent = true,
                Encoding = Utf8,
                NewLineChars = "\n"
            };
            using (var writer = XmlWriter.Create(reqifPath, settings))
            {
                projection.Document.Save(writer);
            }

            var verification = TraceReqifSelfCheck.Verify(
                XDocument.Load(reqifPath),
                baseline,
                projection.Mapping,
                projection.Relations);
            if (!verification.IsValid)
            {
                throw new InvalidDataException($"The ReqIF self-check failed: {verification.Problem}");
            }

            var mappingPath = Path.Combine(temporary, "reqif-mapping.csv");
            await File.WriteAllTextAsync(
                    mappingPath,
                    TraceReqifContent.RenderMapping(projection.Mapping),
                    Utf8,
                    cancellationToken)
                .ConfigureAwait(false);

            var confirmations = ReqGenExport.Rows(
                baseline,
                await new ReqGenStore(_projectRoot).ReadAllAsync(cancellationToken).ConfigureAwait(false),
                _projectRoot);
            var confirmationPath = Path.Combine(temporary, "confirmations.csv");
            await File.WriteAllTextAsync(
                    confirmationPath,
                    ReqGenExport.RenderCsv(confirmations),
                    Utf8,
                    cancellationToken)
                .ConfigureAwait(false);

            var files = new List<TraceReqifFile>(3);
            foreach (var name in new[] { "trace.reqif", "reqif-mapping.csv", "confirmations.csv" })
            {
                var bytes = await File.ReadAllBytesAsync(Path.Combine(temporary, name), cancellationToken)
                    .ConfigureAwait(false);
                files.Add(new TraceReqifFile(
                    name,
                    TraceBaselineHasher.ComputeSha256(bytes),
                    bytes.LongLength));
            }

            var manifest = new TraceReqifManifest
            {
                BaselineId = baseline.BaselineId,
                BaselineContentHash = baseline.ContentHash,
                SourceRevision = baseline.SourceRevision,
                FrozenAt = baseline.FrozenAt,
                ExportedAt = exportedAt,
                ToolId = ToolId,
                ReqifVersion = ReqifVersion,
                ItemCount = projection.Mapping.Count,
                RelationCount = projection.Relations.Count,
                SkippedRelationCount = projection.SkippedRelationCount,
                SelfVerified = verification.IsValid,
                Files = files,
                Confirmations = ReqGenExport.Summarize(confirmations)
            };
            var manifestPath = Path.Combine(temporary, "manifest.json");
            await File.WriteAllTextAsync(
                    manifestPath,
                    JsonSerializer.Serialize(manifest, ManifestOptions),
                    Utf8,
                    cancellationToken)
                .ConfigureAwait(false);

            Directory.Move(temporary, destination);
            return new TraceReqifExportResult(
                destination,
                baseline.BaselineId,
                Path.Combine(destination, "manifest.json"),
                projection.Mapping.Count,
                projection.Relations.Count,
                projection.SkippedRelationCount,
                verification.IsValid,
                files);
        }
        catch
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }

            throw;
        }
    }

    private static string CreatePackageName(string baselineId, DateTimeOffset exportedAt)
    {
        var safeId = string.Concat(baselineId.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-'));
        return $"reqif-{safeId}-{exportedAt.ToUniversalTime():yyyyMMdd-HHmmss}";
    }
}

internal sealed record TraceReqifProjection(
    XDocument Document,
    IReadOnlyList<TraceReqifMappingEntry> Mapping,
    IReadOnlyList<(string From, string To, TraceRelationKind Kind)> Relations,
    int SkippedRelationCount);

internal static class TraceReqifContent
{
    internal static readonly XNamespace Ns = "http://www.omg.org/spec/ReqIF/20110401/reqif.xsd";

    private const string DataTypeIdentifier = "DT-STRING";
    private const string SpecificationTypeIdentifier = "SPT-trace-items";

    private static readonly IReadOnlyList<string> FixedAttributes =
    [
        "Title", "Kind", "Processes", "Revision", "Owner", "Status", "Verification"
    ];

    public static TraceReqifProjection Build(
        string projectName,
        TraceBaseline baseline,
        DateTimeOffset exportedAt)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var timestamp = baseline.FrozenAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        var created = exportedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

        var nodes = baseline.Nodes
            .OrderBy(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal)
            .ToList();
        var relations = baseline.Relations
            .OrderBy(relation => TraceIdentity.CreateKey(relation.From), StringComparer.Ordinal)
            .ThenBy(relation => TraceIdentity.CreateKey(relation.To), StringComparer.Ordinal)
            .ThenBy(relation => relation.Kind)
            .ToList();

        var allocator = new SpecObjectIdAllocator();
        var mapping = new List<TraceReqifMappingEntry>(nodes.Count);
        var specObjects = new List<(TraceNode Node, string SpecObjectId)>(nodes.Count);
        foreach (var node in nodes)
        {
            var specObjectId = allocator.Allocate(node.Id);
            specObjects.Add((node, specObjectId));
            mapping.Add(new TraceReqifMappingEntry(
                node.Kind.ToString(),
                node.Id,
                specObjectId,
                node.DisplayTitle));
        }

        var specObjectIdsByKey = specObjects.ToDictionary(
            item => TraceIdentity.CreateKey(item.Node.Id),
            item => item.SpecObjectId,
            StringComparer.Ordinal);

        var exportedRelations = new List<(string From, string To, TraceRelationKind Kind)>(relations.Count);
        var skippedRelations = 0;
        foreach (var relation in relations)
        {
            if (!specObjectIdsByKey.TryGetValue(TraceIdentity.CreateKey(relation.From), out var from) ||
                !specObjectIdsByKey.TryGetValue(TraceIdentity.CreateKey(relation.To), out var to))
            {
                skippedRelations++;
                continue;
            }

            exportedRelations.Add((from, to, relation.Kind));
        }

        var kinds = specObjects
            .Select(item => item.Node.Kind)
            .Distinct()
            .OrderBy(kind => kind)
            .ToList();
        var customAttributes = specObjects
            .SelectMany(item => item.Node.Attributes.Select(attribute => attribute.Name.Trim()))
            .Where(name => name.Length > 0)
            .Where(name => !FixedAttributes.Contains(name, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null));
        document.Add(new XElement(Ns + "REQ-IF",
            new XElement(Ns + "THE-HEADER",
                new XElement(Ns + "REQ-IF-HEADER",
                    new XAttribute("IDENTIFIER", $"REQIF-{SpecObjectIdAllocator.Sanitize(baseline.BaselineId)}"),
                    new XElement(Ns + "CREATION-TIME", created),
                    new XElement(Ns + "REQ-IF-TOOL-ID", TraceReqifExporter.ToolId),
                    new XElement(Ns + "REQ-IF-VERSION", TraceReqifExporter.ReqifVersion),
                    new XElement(Ns + "SOURCE-TOOL-ID", TraceReqifExporter.ToolId),
                    new XElement(Ns + "TITLE", $"{projectName} trace items · {baseline.BaselineId}"))),
            new XElement(Ns + "CORE-CONTENT",
                new XElement(Ns + "REQ-IF-CONTENT",
                    new XElement(Ns + "DATATYPES",
                        new XElement(Ns + "DATATYPE-DEFINITION-STRING",
                            new XAttribute("IDENTIFIER", DataTypeIdentifier),
                            new XAttribute("LAST-CHANGE", timestamp),
                            new XAttribute("LONG-NAME", "String"),
                            new XAttribute("MAX-LENGTH", "32000"))),
                    BuildSpecTypes(kinds, customAttributes, timestamp),
                    new XElement(Ns + "SPEC-OBJECTS",
                        specObjects.Select(item => BuildSpecObject(item.Node, item.SpecObjectId, timestamp))),
                    new XElement(Ns + "SPEC-RELATIONS",
                        exportedRelations.Select((relation, index) => BuildSpecRelation(relation, index, timestamp))),
                    new XElement(Ns + "SPECIFICATIONS",
                        BuildSpecification(specObjects, timestamp))))));

        return new TraceReqifProjection(document, mapping, exportedRelations, skippedRelations);
    }

    public static string RenderMapping(IReadOnlyList<TraceReqifMappingEntry> mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var builder = new StringBuilder();
        builder.AppendLine("kind,item_id,spec_object_id,title");
        foreach (var entry in mapping)
        {
            builder.Append(Escape(entry.Kind)).Append(',')
                .Append(Escape(entry.ItemId)).Append(',')
                .Append(Escape(entry.SpecObjectId)).Append(',')
                .Append(Escape(entry.Title)).AppendLine();
        }

        return builder.ToString();
    }

    private static XElement BuildSpecTypes(
        IReadOnlyList<TraceNodeKind> kinds,
        IReadOnlyList<string> customAttributes,
        string timestamp)
    {
        var attributes = FixedAttributes.Concat(customAttributes).ToList();
        return new XElement(Ns + "SPEC-TYPES",
            kinds.Select(kind => new XElement(Ns + "SPEC-OBJECT-TYPE",
                new XAttribute("IDENTIFIER", TypeIdentifier(kind)),
                new XAttribute("LAST-CHANGE", timestamp),
                new XAttribute("LONG-NAME", FormatKind(kind)),
                new XElement(Ns + "SPEC-ATTRIBUTES",
                    attributes.Select(name => new XElement(Ns + "ATTRIBUTE-DEFINITION-STRING",
                        new XAttribute("IDENTIFIER", AttributeIdentifier(kind, name)),
                        new XAttribute("LAST-CHANGE", timestamp),
                        new XAttribute("LONG-NAME", name),
                        new XElement(Ns + "TYPE",
                            new XElement(Ns + "DATATYPE-DEFINITION-STRING-REF", DataTypeIdentifier))))))),
            Enum.GetValues<TraceRelationKind>().Select(kind => new XElement(Ns + "SPEC-RELATION-TYPE",
                new XAttribute("IDENTIFIER", RelationTypeIdentifier(kind)),
                new XAttribute("LAST-CHANGE", timestamp),
                new XAttribute("LONG-NAME", kind.ToDisplayName()))),
            new XElement(Ns + "SPECIFICATION-TYPE",
                new XAttribute("IDENTIFIER", SpecificationTypeIdentifier),
                new XAttribute("LAST-CHANGE", timestamp),
                new XAttribute("LONG-NAME", "Trace items")));
    }

    private static XElement BuildSpecObject(TraceNode node, string specObjectId, string timestamp)
    {
        var values = new List<(string Name, string Value)>
        {
            ("Title", node.DisplayTitle),
            ("Kind", node.Kind.ToString()),
            ("Processes", string.Join(", ", node.Processes)),
            ("Revision", node.Revision),
            ("Owner", node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty),
            ("Status", node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty),
            ("Verification", node.GetAttribute(TraceAttributeNames.Verification) ?? string.Empty)
        };
        foreach (var attribute in node.Attributes)
        {
            var name = attribute.Name.Trim();
            if (name.Length == 0 ||
                FixedAttributes.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                values.Any(value => string.Equals(value.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            values.Add((name, attribute.Value));
        }

        return new XElement(Ns + "SPEC-OBJECT",
            new XAttribute("IDENTIFIER", specObjectId),
            new XAttribute("LAST-CHANGE", timestamp),
            new XAttribute("LONG-NAME", node.DisplayTitle),
            new XElement(Ns + "VALUES",
                values
                    .Where(value => value.Value.Length > 0)
                    .Select(value => new XElement(Ns + "ATTRIBUTE-VALUE-STRING",
                        new XAttribute("THE-VALUE", value.Value),
                        new XElement(Ns + "DEFINITION",
                            new XElement(Ns + "ATTRIBUTE-DEFINITION-STRING-REF",
                                AttributeIdentifier(node.Kind, value.Name)))))),
            new XElement(Ns + "TYPE",
                new XElement(Ns + "SPEC-OBJECT-TYPE-REF", TypeIdentifier(node.Kind))));
    }

    private static XElement BuildSpecRelation(
        (string From, string To, TraceRelationKind Kind) relation,
        int index,
        string timestamp) =>
        new(Ns + "SPEC-RELATION",
            new XAttribute("IDENTIFIER", $"SR-{index + 1:D4}"),
            new XAttribute("LAST-CHANGE", timestamp),
            new XElement(Ns + "SOURCE",
                new XElement(Ns + "SPEC-OBJECT-REF", relation.From)),
            new XElement(Ns + "TARGET",
                new XElement(Ns + "SPEC-OBJECT-REF", relation.To)),
            new XElement(Ns + "TYPE",
                new XElement(Ns + "SPEC-RELATION-TYPE-REF", RelationTypeIdentifier(relation.Kind))));

    private static XElement BuildSpecification(
        IReadOnlyList<(TraceNode Node, string SpecObjectId)> specObjects,
        string timestamp) =>
        new(Ns + "SPECIFICATION",
            new XAttribute("IDENTIFIER", "SPEC-trace-items"),
            new XAttribute("LAST-CHANGE", timestamp),
            new XAttribute("LONG-NAME", "Trace items"),
            new XElement(Ns + "TYPE",
                new XElement(Ns + "SPECIFICATION-TYPE-REF", SpecificationTypeIdentifier)),
            new XElement(Ns + "CHILDREN",
                specObjects.Select(item => new XElement(Ns + "SPEC-HIERARCHY",
                    new XAttribute("IDENTIFIER", $"SH-{item.SpecObjectId}"),
                    new XAttribute("LAST-CHANGE", timestamp),
                    new XElement(Ns + "OBJECT",
                        new XElement(Ns + "SPEC-OBJECT-REF", item.SpecObjectId))))));

    internal static string TypeIdentifier(TraceNodeKind kind) =>
        $"SOT-{SpecObjectIdAllocator.Sanitize(kind.ToString())}";

    internal static string RelationTypeIdentifier(TraceRelationKind kind) =>
        $"SRT-{SpecObjectIdAllocator.Sanitize(kind.ToDeclarationName())}";

    internal static string AttributeIdentifier(TraceNodeKind kind, string name) =>
        $"AD-{SpecObjectIdAllocator.Sanitize(kind.ToString())}-{SpecObjectIdAllocator.Sanitize(name)}";

    private static string FormatKind(TraceNodeKind kind)
    {
        var name = kind.ToString();
        var builder = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsUpper(name[index]) && !char.IsUpper(name[index - 1]))
            {
                builder.Append(' ');
            }

            builder.Append(name[index]);
        }

        return builder.ToString();
    }

    private static string Escape(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }
}

/// <summary>Allocates unique xsd:ID values while keeping the item id readable.</summary>
internal sealed class SpecObjectIdAllocator
{
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    public string Allocate(string itemId)
    {
        var safe = Sanitize(itemId);
        var candidate = $"SO-{safe}";
        for (var suffix = 2; !_used.Add(candidate); suffix++)
        {
            candidate = $"SO-{safe}-{suffix}";
        }

        return candidate;
    }

    /// <summary>An xsd:ID may not contain spaces or punctuation and cannot start with a digit.</summary>
    public static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "item";
        }

        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'
                ? character
                : '-');
        }

        var sanitized = builder.ToString();
        return char.IsAsciiLetter(sanitized[0]) || sanitized[0] == '_'
            ? sanitized
            : $"_{sanitized}";
    }
}

/// <summary>
/// Reads the exported document back and compares it with the baseline. Exports that
/// do not round-trip (counts, ids, relation endpoints) are rejected, never published.
/// </summary>
internal static class TraceReqifSelfCheck
{
    public static TraceReqifVerification Verify(
        XDocument document,
        TraceBaseline baseline,
        IReadOnlyList<TraceReqifMappingEntry> mapping,
        IReadOnlyList<(string From, string To, TraceRelationKind Kind)> relations)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(relations);

        var root = document.Root;
        if (root is null || root.Name.LocalName != "REQ-IF")
        {
            return new TraceReqifVerification(false, "The document root is not REQ-IF.");
        }

        var version = root
            .Descendants(TraceReqifContent.Ns + "REQ-IF-VERSION")
            .FirstOrDefault()?.Value;
        if (!string.Equals(version, TraceReqifExporter.ReqifVersion, StringComparison.Ordinal))
        {
            return new TraceReqifVerification(
                false,
                $"The ReqIF version is '{version}' instead of '{TraceReqifExporter.ReqifVersion}'.");
        }

        var objects = root.Descendants(TraceReqifContent.Ns + "SPEC-OBJECT").ToList();
        if (objects.Count != mapping.Count)
        {
            return new TraceReqifVerification(
                false,
                $"Expected {mapping.Count} spec object(s) but the document contains {objects.Count}.");
        }

        var objectIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var specObject in objects)
        {
            var identifier = specObject.Attribute("IDENTIFIER")?.Value ?? string.Empty;
            if (identifier.Length == 0 || !objectIds.Add(identifier))
            {
                return new TraceReqifVerification(false, $"A spec object identifier is missing or duplicated: '{identifier}'.");
            }
        }

        foreach (var entry in mapping)
        {
            if (!objectIds.Contains(entry.SpecObjectId))
            {
                return new TraceReqifVerification(
                    false,
                    $"The mapping entry '{entry.ItemId}' points at '{entry.SpecObjectId}', which is absent.");
            }
        }

        var titlesByObjectId = objects.ToDictionary(
            specObject => specObject.Attribute("IDENTIFIER")!.Value,
            specObject => specObject.Attribute("LONG-NAME")?.Value ?? string.Empty,
            StringComparer.Ordinal);
        foreach (var node in baseline.Nodes)
        {
            var entry = mapping.FirstOrDefault(item =>
                string.Equals(TraceIdentity.CreateKey(item.ItemId), TraceIdentity.CreateKey(node.Id), StringComparison.Ordinal));
            if (entry is null)
            {
                return new TraceReqifVerification(false, $"Item '{node.Id}' is missing from the mapping.");
            }

            if (!string.Equals(titlesByObjectId[entry.SpecObjectId], node.DisplayTitle, StringComparison.Ordinal))
            {
                return new TraceReqifVerification(
                    false,
                    $"Item '{node.Id}' was written with a different title.");
            }
        }

        var specRelations = root.Descendants(TraceReqifContent.Ns + "SPEC-RELATION").ToList();
        if (specRelations.Count != relations.Count)
        {
            return new TraceReqifVerification(
                false,
                $"Expected {relations.Count} spec relation(s) but the document contains {specRelations.Count}.");
        }

        foreach (var specRelation in specRelations)
        {
            var source = specRelation.Element(TraceReqifContent.Ns + "SOURCE")
                ?.Element(TraceReqifContent.Ns + "SPEC-OBJECT-REF")?.Value;
            var target = specRelation.Element(TraceReqifContent.Ns + "TARGET")
                ?.Element(TraceReqifContent.Ns + "SPEC-OBJECT-REF")?.Value;
            if (source is null || target is null ||
                !objectIds.Contains(source) || !objectIds.Contains(target))
            {
                return new TraceReqifVerification(
                    false,
                    "A spec relation points at a spec object that is not in the document.");
            }

            if (!relations.Any(relation =>
                    string.Equals(relation.From, source, StringComparison.Ordinal) &&
                    string.Equals(relation.To, target, StringComparison.Ordinal)))
            {
                return new TraceReqifVerification(
                    false,
                    $"The spec relation '{source}' → '{target}' was not part of the export.");
            }
        }

        var hierarchies = root.Descendants(TraceReqifContent.Ns + "SPEC-HIERARCHY").ToList();
        if (hierarchies.Count != mapping.Count)
        {
            return new TraceReqifVerification(
                false,
                $"Expected {mapping.Count} hierarchy node(s) but the document contains {hierarchies.Count}.");
        }

        return new TraceReqifVerification(true, string.Empty);
    }
}

internal sealed record TraceReqifVerification(bool IsValid, string Problem);
