using System.Text.Json.Nodes;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

/// <summary>
/// The point of these tests is one question an auditor asks on a clone: can this record be trusted
/// once someone else has write access? Everything else about requirements is covered elsewhere.
/// </summary>
public sealed class ReqGenSignatureTests
{
    private static ReqGenSlots Slots(string id = "SYSR-001") => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = "Doors lock when the vehicle moves",
        Description = "The body controller shall lock all doors above 5 km/h.",
        Acceptance = ["All four doors report locked within 200 ms of the trigger."],
        Verification = "test",
        Process = "SYS.2",
        Owner = "zhang"
    };

    private static Task<ReqGenConfirmResult> ConfirmAsync(string root, string id = "SYSR-001") =>
        new ReqGenConfirmService(root, "zhang", () => DateTimeOffset.UnixEpoch).ConfirmAsync(
            new ReqGenConfirmRequest
            {
                Slots = Slots(id),
                Model = "manual",
                Turn = 1
            });

    private static void CreateKey(string root)
    {
        using var key = new TraceApprovalStore(root).CreateLocalKey("zhang");
    }

    private static string RecordPath(string root, string id = "SYSR-001") =>
        Directory
            .GetFiles(new ReqGenStore(root).DirectoryOf(id), "*.json")
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal)
            .Last();

    /// <summary>Rewrites the stored record, which is exactly what a forger would do.</summary>
    private static void MutateRecord(string root, Action<JsonObject> mutate, string id = "SYSR-001")
    {
        var path = RecordPath(root, id);
        var record = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        mutate(record);
        File.WriteAllText(path, record.ToJsonString());
    }

    [Fact]
    public async Task A_confirmation_is_signed_when_the_project_already_has_a_key()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);

        var result = await ConfirmAsync(temp.Root);

        Assert.NotNull(result.Record.Signature);
        Assert.Equal(TraceSignatureStatus.Verified, result.SignatureStatus);
        Assert.StartsWith("signed (", result.SignatureText, StringComparison.Ordinal);

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Verified, check.Status);
        Assert.Equal("zhang", check.Actor);
        Assert.True(check.HasRecord);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.DoesNotContain(gate.Findings, finding => finding.Code == ReqGenGate.UnsignedCode);
        Assert.DoesNotContain(gate.Findings, finding => finding.Code == ReqGenGate.UntrustedCode);
        Assert.DoesNotContain(gate.Findings, finding => finding.Code == ReqGenGate.MissingCode);

        // A clean run has to be provable: the tally says one requirement was actually verified.
        Assert.NotNull(gate.RequirementSignatures);
        Assert.Equal(1, gate.RequirementSignatures!.Verified);
        Assert.Contains("1 verified", gate.RequirementSignatures.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_without_a_key_records_the_confirmation_as_unsigned()
    {
        using var temp = new TempDirectory();

        var result = await ConfirmAsync(temp.Root);

        Assert.Null(result.Record.Signature);
        Assert.Equal(TraceSignatureStatus.Missing, result.SignatureStatus);
        Assert.Contains("unsigned", result.SignatureText, StringComparison.Ordinal);

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Missing, check.Status);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(gate.Findings, finding => finding.Code == ReqGenGate.UnsignedCode);
        Assert.Equal(1, gate.RequirementSignatures!.Unsigned);
    }

    [Fact]
    public async Task Deleting_the_signature_field_turns_a_signed_record_into_an_unsigned_one()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        await ConfirmAsync(temp.Root);

        MutateRecord(temp.Root, record => record.Remove("signature"));

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Missing, check.Status);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(gate.Findings, finding => finding.Code == ReqGenGate.UnsignedCode);
    }

    [Fact]
    public async Task Changing_one_byte_of_the_signature_is_detected()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        await ConfirmAsync(temp.Root);

        MutateRecord(temp.Root, record =>
        {
            var value = record["signature"]!["signature"]!.GetValue<string>();
            var tampered = value.StartsWith('M') ? "N" + value[1..] : "M" + value[1..];
            record["signature"]!["signature"] = tampered;
        });

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Invalid, check.Status);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(gate.Findings, finding => finding.Code == ReqGenGate.UntrustedCode);
    }

    [Fact]
    public async Task Rewriting_the_recorded_document_hash_is_detected_even_when_the_file_matches_it()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        var result = await ConfirmAsync(temp.Root);
        var path = result.AbsolutePath;

        // The forger edits the file and then points the record at the new hash, which is exactly what
        // the unsigned gate check alone would accept.
        File.AppendAllText(path, "\nThe doors may also lock at 3 km/h.\n");
        var forgedHash = ReqGenWriter.DocumentHashOfFile(path);
        MutateRecord(temp.Root, record => record["documentHash"] = forgedHash);

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Invalid, check.Status);
        Assert.Contains("document hash", check.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Editing_the_confirmed_body_makes_the_signature_stale()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        var result = await ConfirmAsync(temp.Root);

        File.AppendAllText(result.AbsolutePath, "\nThe doors may also lock at 3 km/h.\n");

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Stale, check.Status);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(gate.Findings, finding => finding.Code == ReqGenGate.StaleCode);
    }

    [Fact]
    public async Task A_signature_cannot_be_moved_to_another_requirement()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        var first = await ConfirmAsync(temp.Root, "SYSR-001");
        await ConfirmAsync(temp.Root, "SYSR-002");

        var borrowed = System.Text.Json.JsonSerializer.Serialize(first.Record.Signature);
        MutateRecord(temp.Root, record => record["signature"] = JsonNode.Parse(borrowed), "SYSR-002");

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-002");
        Assert.Equal(TraceSignatureStatus.Invalid, check.Status);
    }

    [Fact]
    public async Task A_key_missing_from_the_trust_store_leaves_the_record_unverified()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        await ConfirmAsync(temp.Root);

        var trustDirectory = new TraceApprovalStore(temp.Root).TrustDirectory;
        foreach (var file in Directory.EnumerateFiles(trustDirectory))
        {
            File.Delete(file);
        }

        var check = await ReqGenRecordCheck.VerifyAsync(temp.Root, "SYSR-001");
        Assert.Equal(TraceSignatureStatus.Unverified, check.Status);

        var gate = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(gate.Findings, finding => finding.Code == ReqGenGate.UntrustedCode);
    }

    [Fact]
    public async Task Checking_several_requirements_keeps_the_order_and_reports_each_verdict()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        await ConfirmAsync(temp.Root, "SYSR-001");
        var second = await ConfirmAsync(temp.Root, "SYSR-002");
        await File.AppendAllTextAsync(second.AbsolutePath, "\nThe doors may also lock at 3 km/h.\n");

        var results = await ReqGenRecordCheck.VerifyManyAsync(temp.Root, ["SYSR-002", "SYSR-001", "SYSR-404"]);

        Assert.Equal(["SYSR-002", "SYSR-001", "SYSR-404"], results.Select(result => result.RequirementId));
        Assert.Equal(TraceSignatureStatus.Stale, results[0].Status);
        Assert.Equal(TraceSignatureStatus.Verified, results[1].Status);
        Assert.EndsWith("reqgen/SYSR-001", results[1].RecordPath, StringComparison.Ordinal);
        Assert.Equal(TraceSignatureStatus.Missing, results[2].Status);
        Assert.False(results[2].HasRecord);
    }

    [Fact]
    public async Task The_export_states_the_signature_it_could_verify()
    {
        using var temp = new TempDirectory();
        CreateKey(temp.Root);
        await ConfirmAsync(temp.Root);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var baseline = TraceBaselineFactory.Create(
            TraceGraphBuilder.Build(scan),
            scan.Revision,
            previous: null,
            DateTimeOffset.UnixEpoch);
        var records = await new ReqGenStore(temp.Root).ReadAllAsync();

        var rows = ReqGenExport.Rows(baseline, records, temp.Root);
        var row = Assert.Single(rows);
        Assert.Equal("verified", row.Signature);
        Assert.Contains("Signature", ReqGenExport.Headers);

        var csv = ReqGenExport.RenderCsv(rows);
        Assert.Contains(",signature,", csv, StringComparison.Ordinal);
        Assert.Contains("verified", csv, StringComparison.Ordinal);

        var summary = ReqGenExport.Summarize(rows);
        Assert.Equal(1, summary.Signed);
        Assert.Contains("1 signed", summary.Text, StringComparison.Ordinal);
    }
}
