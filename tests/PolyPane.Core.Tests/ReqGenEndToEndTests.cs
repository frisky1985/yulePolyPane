using System.Text.Json;
using System.Text.Json.Serialization;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// The whole chain on a throwaway project: session, confirmation, file, gate, export. If any link
/// stops talking to the next one, this test fails before a reviewer finds out.
/// </summary>
public sealed class ReqGenEndToEndTests
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static ReqGenCompletionSource Reply(string json)
    {
        var queue = new Queue<string>([json]);
        return (_, _) => Task.FromResult(new AiChatCompletion("fake-model", queue.Dequeue()));
    }

    private static readonly string Proposal = """
        {"action":"propose","slots":{"title":"Doors lock when the vehicle moves","description":"The body controller shall lock all doors above 5 km/h.","acceptance":["All four doors report locked within 200 ms of the trigger."],"verification":"test","owner":"zhang"}}
        """;

    private static void WriteStakeholder(TempDirectory temp, string id) =>
        temp.WriteFile(
            $"requirements/sys.1/{id}.md",
            $$"""
            # Passengers must not open doors while moving

            ```polypane
            {"id":"{{id}}","kind":"StakeholderRequirement","processes":["SYS.1"],"attributes":{"status":"draft","owner":"li","verification":"inspection"},"links":[]}
            ```
            """);

    private static async Task<TraceBaseline> FreezeAsync(string root)
    {
        var scan = await new MarkdownTraceScanner().ScanAsync(root);
        var graph = TraceGraphBuilder.Build(scan);

        // A freshly confirmed requirement is a Draft document, and SUP.7 keeps draft documents out of
        // a frozen baseline. The fixture freezes the items only; the point of this test is the chain
        // from confirmation to export, not the approval gate.
        var baseline = TraceBaselineFactory.Create(graph, scan.Revision, previous: null, DateTimeOffset.UnixEpoch);
        Assert.True(TraceBaselineHasher.Verify(baseline));
        return baseline;
    }

    [Fact]
    public async Task A_confirmed_requirement_reaches_the_export_with_its_record()
    {
        using var temp = new TempDirectory();
        WriteStakeholder(temp, "STKH-001");
        var engine = new ReqGenSessionEngine(temp.Root, Reply(Proposal), () => DateTimeOffset.UnixEpoch);

        var session = await engine.StartAsync(new ReqGenSessionStart
        {
            Process = "SYS.2",
            ItemKind = TraceNodeKind.SystemRequirement,
            Parents = ["STKH-001"],
            CreatedBy = "zhang"
        });
        var turn = await engine.AdvanceAsync(session);
        Assert.True(turn.Ready);

        var confirmation = await new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch)
            .ConfirmAsync(new ReqGenConfirmRequest
            {
                Slots = turn.Candidate!.Slots,
                SessionId = session.SessionId,
                Model = turn.Model,
                TemplateVersion = session.TemplateVersion,
                Turn = turn.Candidate.Turn
            });
        Assert.True(confirmation.FileWritten);
        Assert.True(File.Exists(Path.Combine(temp.Root, "requirements", "sys.2", "SYSR-001.md")));

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.DoesNotContain(gate.Findings, finding =>
            finding.Code == ReqGenGate.MissingCode && finding.Message.Contains("SYSR-001", StringComparison.Ordinal));
        Assert.DoesNotContain(gate.Findings, finding => finding.Code == ReqGenGate.StaleCode);

        var baseline = await FreezeAsync(temp.Root);
        var export = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html, TraceExportFormat.Xlsx, TraceExportFormat.Docx, TraceExportFormat.Pdf],
            DateTimeOffset.UnixEpoch);
        var html = await File.ReadAllTextAsync(Path.Combine(export.DirectoryPath, "trace-review.html"));
        Assert.Contains("Requirement confirmation records", html, StringComparison.Ordinal);
        Assert.Contains("SYSR-001", html, StringComparison.Ordinal);
        Assert.Contains("zhang", html, StringComparison.Ordinal);
        Assert.Contains("fake-model", html, StringComparison.Ordinal);
        Assert.Contains("no record", html, StringComparison.Ordinal);

        var manifest = JsonSerializer.Deserialize<TraceReviewExportManifest>(
            await File.ReadAllTextAsync(export.ManifestPath),
            ManifestOptions)!;
        Assert.NotNull(manifest.Confirmations);
        Assert.Equal(2, manifest.Confirmations!.Requirements);
        Assert.Equal(1, manifest.Confirmations.Confirmed);
        Assert.Equal(1, manifest.Confirmations.Missing);
        Assert.NotEmpty(manifest.Confirmations.Sha256);
        Assert.Equal(4, export.Files.Count);
    }

    [Fact]
    public async Task An_edited_requirement_is_reconfirmed_and_a_rejection_is_not_hidden()
    {
        using var temp = new TempDirectory();
        var engine = new ReqGenSessionEngine(temp.Root, Reply(Proposal), () => DateTimeOffset.UnixEpoch);
        var service = new ReqGenConfirmService(temp.Root, "zhang", () => DateTimeOffset.UnixEpoch);
        var session = await engine.StartAsync(new ReqGenSessionStart
        {
            Process = "SYS.2",
            ItemKind = TraceNodeKind.SystemRequirement,
            CreatedBy = "zhang"
        });
        var turn = await engine.AdvanceAsync(session);
        var accepted = await service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = turn.Candidate!.Slots,
            SessionId = session.SessionId,
            Model = turn.Model,
            TemplateVersion = session.TemplateVersion,
            Turn = 1
        });

        var edited = await service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = turn.Candidate.Slots with
            {
                Title = "Doors lock while the vehicle moves",
                Acceptance = ["All four doors report locked within 100 ms of the trigger."]
            },
            Decision = ReqGenDecisionKind.Edit,
            ExpectedDocumentHash = accepted.Record.DocumentHash,
            SessionId = session.SessionId,
            Model = turn.Model,
            TemplateVersion = session.TemplateVersion,
            Turn = 2
        });

        Assert.NotEqual(accepted.Record.ContentHash, edited.Record.ContentHash);
        Assert.Equal(
            [ReqGenDecisionNames.Accepted, ReqGenDecisionNames.Edited],
            edited.Record.Decisions.Select(decision => decision.Decision));
        Assert.Contains(
            "Doors lock while the vehicle moves",
            await File.ReadAllTextAsync(edited.AbsolutePath),
            StringComparison.Ordinal);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.DoesNotContain(gate.Findings, finding => finding.Code == ReqGenGate.StaleCode);

        var rejected = await service.ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = turn.Candidate.Slots with { Title = "Doors lock while the vehicle moves" },
            Decision = ReqGenDecisionKind.Reject,
            Reason = "验收准则不可判定",
            SessionId = session.SessionId,
            Model = turn.Model,
            TemplateVersion = session.TemplateVersion,
            Turn = 3
        });
        Assert.False(rejected.FileWritten);
        Assert.True(rejected.Record.IsRejected);
        Assert.Equal(string.Empty, rejected.Record.ConfirmedBy);

        var rejectedGate = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(rejectedGate.Findings, finding => finding.Code == ReqGenGate.RejectedCode);

        var baseline = await FreezeAsync(temp.Root);
        var export = await new TraceReviewExporter(temp.Root).ExportAsync(
            baseline,
            [TraceExportFormat.Html],
            DateTimeOffset.UnixEpoch);
        var html = await File.ReadAllTextAsync(Path.Combine(export.DirectoryPath, "trace-review.html"));
        Assert.Contains("rejected", html, StringComparison.Ordinal);
        Assert.Contains("3 record(s)", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reqif_package_carries_the_confirmation_summary_as_a_sidecar()
    {
        using var temp = new TempDirectory();

        var engine = new ReqGenSessionEngine(temp.Root, complete: null, () => DateTimeOffset.UnixEpoch);
        var session = await engine.StartAsync(new ReqGenSessionStart
        {
            Process = "SYS.2",
            ItemKind = TraceNodeKind.SystemRequirement,
            CreatedBy = "li"
        });
        var manual = await engine.ApplyManualAsync(session, new ReqGenSlots
        {
            Id = "SYSR-001",
            Kind = TraceNodeKind.SystemRequirement,
            Title = "Doors lock when the vehicle moves",
            Description = "The body controller shall lock all doors above 5 km/h.",
            Acceptance = ["All four doors report locked within 200 ms."],
            Verification = "test",
            Process = "SYS.2",
            Owner = "li"
        });
        Assert.True(manual.Ready);

        await new ReqGenConfirmService(temp.Root, "li", () => DateTimeOffset.UnixEpoch).ConfirmAsync(
            new ReqGenConfirmRequest
            {
                Slots = manual.Candidate!.Slots,
                SessionId = session.SessionId,
                Model = manual.Model,
                TemplateVersion = session.TemplateVersion,
                Turn = manual.Candidate.Turn
            });

        var baseline = await FreezeAsync(temp.Root);
        var export = await new TraceReqifExporter(temp.Root).ExportAsync(baseline, DateTimeOffset.UnixEpoch);

        var csvPath = Path.Combine(export.DirectoryPath, "confirmations.csv");
        Assert.True(File.Exists(csvPath));
        var csv = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("requirement_id,decision,confirmed_by", csv, StringComparison.Ordinal);
        Assert.Contains("SYSR-001,accepted,li", csv, StringComparison.Ordinal);
        Assert.Contains("manual", csv, StringComparison.Ordinal);
        Assert.Contains(export.Files, file => file.Name == "confirmations.csv");

        var manifest = JsonSerializer.Deserialize<TraceReqifManifest>(
            await File.ReadAllTextAsync(export.ManifestPath),
            ManifestOptions)!;
        Assert.NotNull(manifest.Confirmations);
        Assert.Equal(1, manifest.Confirmations!.Confirmed);
        Assert.Equal(1, manifest.ItemCount);
        Assert.True(export.SelfVerified);
    }
}
