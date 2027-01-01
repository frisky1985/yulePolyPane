using System.Text.Json;
using System.Xml.Linq;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceReqifExportTests
{
    private static readonly DateTimeOffset FrozenAt = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExportedAt = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly XNamespace Ns = "http://www.omg.org/spec/ReqIF/20110401/reqif.xsd";

    [Fact]
    public async Task Reqif_export_writes_objects_relations_mapping_and_manifest()
    {
        using var temp = new TempDirectory();
        var baseline = SampleBaseline();

        var result = await new TraceReqifExporter(temp.Root).ExportAsync(baseline, ExportedAt);

        Assert.True(result.SelfVerified);
        Assert.Equal(3, result.ItemCount);
        Assert.Equal(2, result.RelationCount);
        Assert.Equal(1, result.SkippedRelationCount);
        Assert.Equal(
            ["confirmations.csv", "reqif-mapping.csv", "trace.reqif"],
            result.Files.Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.StartsWith("reqif-", Path.GetFileName(result.DirectoryPath), StringComparison.Ordinal);

        var document = XDocument.Load(Path.Combine(result.DirectoryPath, "trace.reqif"));
        var root = document.Root!;
        Assert.Equal("REQ-IF", root.Name.LocalName);
        Assert.Equal(Ns, root.Name.Namespace);
        Assert.Equal("1.2", root.Descendants(Ns + "REQ-IF-VERSION").Single().Value);
        Assert.Equal("PolyPane", root.Descendants(Ns + "REQ-IF-TOOL-ID").Single().Value);
        Assert.Equal("2026-12-24T12:00:00Z", root.Descendants(Ns + "CREATION-TIME").Single().Value);

        var objects = root.Descendants(Ns + "SPEC-OBJECT").ToList();
        Assert.Equal(3, objects.Count);
        var objectIds = objects.Select(item => item.Attribute("IDENTIFIER")!.Value).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(3, objectIds.Count);

        var requirement = Assert.Single(
            objects,
            item => item.Attribute("IDENTIFIER")!.Value == "SO-SYS-001");
        Assert.Equal("Braking requirement", requirement.Attribute("LONG-NAME")!.Value);
        Assert.Equal(
            "SOT-SystemRequirement",
            requirement.Element(Ns + "TYPE")!.Element(Ns + "SPEC-OBJECT-TYPE-REF")!.Value);

        var values = requirement.Element(Ns + "VALUES")!
            .Elements(Ns + "ATTRIBUTE-VALUE-STRING")
            .ToDictionary(
                value => value.Element(Ns + "DEFINITION")!
                    .Element(Ns + "ATTRIBUTE-DEFINITION-STRING-REF")!.Value,
                value => value.Attribute("THE-VALUE")!.Value,
                StringComparer.Ordinal);
        Assert.Equal("Braking requirement", values["AD-SystemRequirement-Title"]);
        Assert.Equal("SystemRequirement", values["AD-SystemRequirement-Kind"]);
        Assert.Equal("SYS.2", values["AD-SystemRequirement-Processes"]);
        Assert.Equal("sha256:req-1", values["AD-SystemRequirement-Revision"]);
        Assert.Equal("alice", values["AD-SystemRequirement-Owner"]);
        Assert.Equal("approved", values["AD-SystemRequirement-Status"]);
        Assert.Equal("ASIL-B", values["AD-SystemRequirement-safety"]);

        var relations = root.Descendants(Ns + "SPEC-RELATION").ToList();
        Assert.Equal(2, relations.Count);
        foreach (var relation in relations)
        {
            var source = relation.Element(Ns + "SOURCE")!.Element(Ns + "SPEC-OBJECT-REF")!.Value;
            var target = relation.Element(Ns + "TARGET")!.Element(Ns + "SPEC-OBJECT-REF")!.Value;
            Assert.Contains(source, objectIds);
            Assert.Contains(target, objectIds);
        }

        Assert.Equal(
            3,
            root.Descendants(Ns + "SPEC-HIERARCHY").Count());

        var mapping = await File.ReadAllLinesAsync(Path.Combine(result.DirectoryPath, "reqif-mapping.csv"));
        Assert.Equal("kind,item_id,spec_object_id,title", mapping[0]);
        Assert.Equal(4, mapping.Length);
        Assert.Contains("SystemRequirement,SYS-001,SO-SYS-001,Braking requirement", mapping);

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(result.ManifestPath));
        Assert.Equal(baseline.BaselineId, manifest.RootElement.GetProperty("baselineId").GetString());
        Assert.Equal(baseline.ContentHash, manifest.RootElement.GetProperty("baselineContentHash").GetString());
        Assert.Equal("1.2", manifest.RootElement.GetProperty("reqifVersion").GetString());
        Assert.Equal(3, manifest.RootElement.GetProperty("itemCount").GetInt32());
        Assert.Equal(2, manifest.RootElement.GetProperty("relationCount").GetInt32());
        Assert.Equal(1, manifest.RootElement.GetProperty("skippedRelationCount").GetInt32());
        Assert.True(manifest.RootElement.GetProperty("selfVerified").GetBoolean());
        foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var name = file.GetProperty("name").GetString()!;
            var expected = file.GetProperty("sha256").GetString()!;
            var actual = TraceBaselineHasher.ComputeSha256(
                await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, name)));
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task Reqif_export_is_deterministic_and_numbered_when_repeated()
    {
        using var temp = new TempDirectory();
        var exporter = new TraceReqifExporter(temp.Root);
        var baseline = SampleBaseline();

        var first = await exporter.ExportAsync(baseline, ExportedAt);
        var second = await exporter.ExportAsync(baseline, ExportedAt);

        Assert.NotEqual(first.DirectoryPath, second.DirectoryPath);
        Assert.EndsWith("-2", Path.GetFileName(second.DirectoryPath), StringComparison.Ordinal);
        var firstXml = await File.ReadAllBytesAsync(Path.Combine(first.DirectoryPath, "trace.reqif"));
        var secondXml = await File.ReadAllBytesAsync(Path.Combine(second.DirectoryPath, "trace.reqif"));
        Assert.Equal(firstXml, secondXml);
    }

    [Fact]
    public async Task Reqif_export_rejects_a_tampered_baseline()
    {
        using var temp = new TempDirectory();
        var baseline = SampleBaseline();
        var tampered = baseline with
        {
            Nodes = [.. baseline.Nodes.Select(node => node with { Title = $"{node.Title} (edited)" })]
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => new TraceReqifExporter(temp.Root).ExportAsync(tampered, ExportedAt));
        Assert.False(Directory.Exists(Path.Combine(temp.Root, "exports", "reqif")));
    }

    [Fact]
    public async Task Reqif_identifiers_are_sanitized_unique_and_mapped()
    {
        using var temp = new TempDirectory();
        var baseline = Build(
            [
                Node("A/B", TraceNodeKind.SystemRequirement),
                Node("A:B", TraceNodeKind.SystemRequirement),
                Node("123 breakdown", TraceNodeKind.SystemRequirement)
            ],
            []);

        var result = await new TraceReqifExporter(temp.Root).ExportAsync(baseline, ExportedAt);

        Assert.True(result.SelfVerified);
        var document = XDocument.Load(Path.Combine(result.DirectoryPath, "trace.reqif"));
        var identifiers = document.Descendants(Ns + "SPEC-OBJECT")
            .Select(item => item.Attribute("IDENTIFIER")!.Value)
            .ToList();
        Assert.Equal(3, identifiers.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("SO-A-B", identifiers);
        Assert.Contains("SO-A-B-2", identifiers);
        Assert.Contains("SO-_123-breakdown", identifiers);

        var mapping = await File.ReadAllLinesAsync(Path.Combine(result.DirectoryPath, "reqif-mapping.csv"));
        Assert.Contains(mapping, line => line.EndsWith(",SO-_123-breakdown,123 breakdown", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reqif_mapping_quotes_commas_in_titles()
    {
        using var temp = new TempDirectory();
        var baseline = Build(
            [Node("SYS-001", TraceNodeKind.SystemRequirement, "Brake, steer and \"stop\"")],
            []);

        var result = await new TraceReqifExporter(temp.Root).ExportAsync(baseline, ExportedAt);

        var mapping = await File.ReadAllLinesAsync(Path.Combine(result.DirectoryPath, "reqif-mapping.csv"));
        Assert.Equal(
            "SystemRequirement,SYS-001,SO-SYS-001,\"Brake, steer and \"\"stop\"\"\"",
            mapping[1]);
    }

    private static TraceBaseline SampleBaseline() => Build(
        [
            Node(
                "SYS-001",
                TraceNodeKind.SystemRequirement,
                "Braking requirement",
                ["SYS.2"],
                [("owner", "alice"), ("status", "approved"), ("safety", "ASIL-B")]),
            Node("SWE-001", TraceNodeKind.SoftwareRequirement, "Brake controller", ["SWE.1"]),
            Node("SQT-001", TraceNodeKind.SystemQualificationTest, "Brake qualification test", ["SYS.5"])
        ],
        [
            Relation("SYS-001", TraceRelationKind.AllocatedTo, "SWE-001"),
            Relation("SWE-001", TraceRelationKind.VerifiedBy, "SQT-001"),
            Relation("SWE-001", TraceRelationKind.VerifiedBy, "MISSING-001")
        ]);

    private static TraceBaseline Build(
        IReadOnlyList<TraceNode> nodes,
        IReadOnlyList<TraceRelation> relations)
    {
        const string revision = "rev-reqif";
        var baseline = new TraceBaseline
        {
            BaselineId = "BL-REQIF-1",
            FrozenAt = FrozenAt,
            SourceRevision = revision,
            PreviousBaselineId = string.Empty,
            PreviousHash = string.Empty,
            GraphDigest = TraceBaselineHasher.ComputeGraphDigest(nodes, relations, [], revision),
            ContentHash = string.Empty,
            Nodes = nodes,
            Relations = relations,
            Processes = []
        };
        return baseline with { ContentHash = TraceBaselineHasher.ComputeContentHash(baseline) };
    }

    private static TraceNode Node(
        string id,
        TraceNodeKind kind,
        string? title = null,
        IReadOnlyList<string>? processes = null,
        IReadOnlyList<(string Name, string Value)>? attributes = null) => new()
    {
        Id = id,
        Kind = kind,
        Title = title ?? id,
        Processes = processes ?? [],
        Attributes = [.. (attributes ?? []).Select(attribute => new TraceAttribute
        {
            Name = attribute.Name,
            Value = attribute.Value
        })],
        Source = new TraceSourceLocation($"{id.ToLowerInvariant()}.md", 1),
        Revision = "sha256:req-1"
    };

    private static TraceRelation Relation(string from, TraceRelationKind kind, string to) => new()
    {
        From = from,
        To = to,
        Kind = kind
    };
}
