using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class ReqGenTests
{
    private static ReqGenSlots Slots(string id = "SYSR-001") => new()
    {
        Id = id,
        Kind = TraceNodeKind.SystemRequirement,
        Title = "Doors lock when the vehicle moves",
        Description = "The body controller shall lock all doors once vehicle speed exceeds 5 km/h.",
        Acceptance = ["All four doors report locked within 200 ms of the trigger."],
        Verification = "test",
        Process = "SYS.2",
        Owner = "zhang"
    };

    private static ReqGenConfirmService Service(TempDirectory temp, string actor = "zhang") =>
        new(temp.Root, actor, () => DateTimeOffset.UnixEpoch);

    private static ReqGenConfirmRequest Request(
        ReqGenSlots slots,
        ReqGenDecisionKind decision = ReqGenDecisionKind.Accept,
        string reason = "",
        int turn = 1) => new()
        {
            Slots = slots,
            Decision = decision,
            Reason = reason,
            Turn = turn,
            SessionId = "2027-01-01T10-22-31Z-7f3a",
            Model = "manual",
            TemplateVersion = "requirement-elicitation/1"
        };

    [Fact]
    public void Every_required_slot_is_named_when_it_is_missing()
    {
        var missing = ReqGenValidator.MissingRequired(new ReqGenSlots { Id = string.Empty });
        Assert.Equal(
            ["id", "title", "description", "acceptance", "verification", "process", "owner"],
            missing);

        var problems = ReqGenValidator.Validate(new ReqGenSlots { Id = string.Empty });
        Assert.All(problems, problem => Assert.True(problem.IsBlocking));
    }

    [Fact]
    public void An_acceptance_criterion_without_a_measurable_outcome_is_a_warning_not_a_block()
    {
        var slots = Slots() with { Acceptance = ["系统应妥善处理相关情况"] };

        var problems = ReqGenValidator.Validate(slots);

        var problem = Assert.Single(problems);
        Assert.Equal("acceptance", problem.Field);
        Assert.False(problem.IsBlocking);
        Assert.False(ReqGenValidator.IsJudgeable("系统应妥善处理相关情况"));
        Assert.True(ReqGenValidator.IsJudgeable("All four doors report locked within 200 ms of the trigger."));
    }

    [Fact]
    public void A_duplicate_identifier_blocks_the_confirmation_except_for_the_record_itself()
    {
        var slots = Slots();
        var existing = new[] { "SYSR-001", "STKH-001" };

        var duplicate = Assert.Single(
            ReqGenValidator.Validate(slots, existing),
            problem => problem.IsBlocking);
        Assert.Equal("id", duplicate.Field);

        Assert.DoesNotContain(
            ReqGenValidator.Validate(slots, existing, allowExistingId: "SYSR-001"),
            problem => problem.Field == "id");
    }

    [Fact]
    public void A_link_to_an_item_that_does_not_exist_is_blocking()
    {
        var slots = Slots() with { Links = ["STKH-404"] };

        var problem = Assert.Single(
            ReqGenValidator.Validate(slots, ["SYSR-000"]),
            item => item.Field == "links");
        Assert.True(problem.IsBlocking);
        Assert.Contains("STKH-404", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_process_that_does_not_assess_the_kind_is_blocking()
    {
        var slots = Slots() with { Process = "SWE.3" };

        Assert.Contains(
            ReqGenValidator.Validate(slots),
            problem => problem.Field == "process" && problem.IsBlocking);
    }

    [Fact]
    public async Task A_record_survives_a_round_trip_and_unknown_members_are_rejected()
    {
        using var temp = new TempDirectory();
        var store = new ReqGenStore(temp.Root);
        var record = new ReqGenRecord
        {
            RequirementId = "SYSR-001",
            Process = "SYS.2",
            Decisions =
            [
                new ReqGenDecision
                {
                    Turn = 1,
                    Decision = ReqGenDecisionNames.Accepted,
                    ContentHash = "sha256:abc",
                    By = "zhang",
                    At = "2027-01-01T10:34:12Z"
                }
            ],
            ConfirmedBy = "zhang",
            ConfirmedAt = "2027-01-01T10:34:12Z",
            ContentHash = "sha256:abc",
            DocumentHash = "sha256:def",
            Links = ["STKH-001"]
        };

        await store.AppendAsync(record);
        var loaded = Assert.Single(await store.ReadAsync("SYSR-001"));

        Assert.Equal(ReqGenSchema.Current, loaded.Schema);
        Assert.Equal(record.RequirementId, loaded.RequirementId);
        Assert.Equal(record.Decisions, loaded.Decisions);
        Assert.Equal(record.Links, loaded.Links);
        Assert.True(loaded.IsConfirmed);

        var path = Directory
            .GetFiles(store.DirectoryOf("SYSR-001"), "*.json")
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal)
            .Last();
        var json = await File.ReadAllTextAsync(path);
        await File.WriteAllTextAsync(
            path,
            json.Replace("\"requirementId\"", "\"requirementIdExtra\": \"x\",\n    \"requirementId\""));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync("SYSR-001"));
    }

    [Fact]
    public async Task Appending_keeps_every_decision_in_order()
    {
        using var temp = new TempDirectory();
        var store = new ReqGenStore(temp.Root);
        await store.AppendAsync(new ReqGenRecord { RequirementId = "SYSR-001", ContentHash = "a" });
        await store.AppendAsync(new ReqGenRecord { RequirementId = "SYSR-001", ContentHash = "b" });

        var records = await store.ReadAsync("SYSR-001");

        Assert.Equal(2, records.Count);
        Assert.Equal("a", records[0].ContentHash);
        Assert.Equal("b", records[^1].ContentHash);
        Assert.Equal("b", (await store.ReadLatestAsync("SYSR-001"))!.ContentHash);
    }

    [Fact]
    public async Task Concurrent_appends_do_not_truncate_each_other()
    {
        using var temp = new TempDirectory();
        var store = new ReqGenStore(temp.Root);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() =>
            store.AppendAsync(new ReqGenRecord
            {
                RequirementId = "SYSR-001",
                ContentHash = $"hash-{index}"
            }))));

        var records = await store.ReadAsync("SYSR-001");
        Assert.Equal(8, records.Count);
        Assert.Equal(8, records.Select(record => record.ContentHash).Distinct().Count());
    }

    [Fact]
    public async Task Confirming_writes_the_requirement_the_record_and_the_audit_entry()
    {
        using var temp = new TempDirectory();

        var result = await Service(temp).ConfirmAsync(Request(Slots()));

        Assert.True(result.FileWritten);
        Assert.False(result.AlreadyRecorded);
        Assert.Equal("requirements/sys.2/SYSR-001.md", result.RelativePath);
        Assert.True(File.Exists(result.AbsolutePath));

        var items = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var declaration = Assert.Single(items.Declarations);
        Assert.Equal("SYSR-001", declaration.Id);
        Assert.Equal(TraceNodeKind.SystemRequirement, declaration.Kind);
        Assert.Equal(["SYS.2"], declaration.Processes);
        Assert.Equal("test", declaration.GetAttribute(TraceAttributeNames.Verification));

        var documents = await new SupDocumentScanner().ScanAsync(temp.Root);
        var document = Assert.Single(documents.Documents);
        Assert.Equal("DOC-SYSR-001", document.Id);
        Assert.Equal(SupDocumentStatus.Draft, document.Status);

        var record = Assert.Single(await new ReqGenStore(temp.Root).ReadAsync("SYSR-001"));
        Assert.Equal("zhang", record.ConfirmedBy);
        Assert.Equal(ReqGenDecisionNames.Accepted, record.LatestDecision);
        Assert.Equal(result.Record.DocumentHash, ReqGenWriter.DocumentHashOfFile(result.AbsolutePath));
        Assert.Equal(result.Record.DocumentFileHash, TraceWriteGuard.HashFile(result.AbsolutePath));

        var audit = await new TraceAuditLog(temp.Root).ReadAsync();
        Assert.Equal(TraceAuditActions.RequirementConfirm, audit[0].Action);
        Assert.Equal("SYSR-001", audit[0].Target);
        Assert.Contains(record.ContentHash, audit[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejection_must_state_a_reason_and_never_writes_the_requirement()
    {
        using var temp = new TempDirectory();

        var exception = await Assert.ThrowsAsync<ReqGenValidationException>(() =>
            Service(temp).ConfirmAsync(Request(Slots(), ReqGenDecisionKind.Reject)));
        Assert.Equal("reason", Assert.Single(exception.Problems).Field);

        var result = await Service(temp).ConfirmAsync(
            Request(Slots() with { Acceptance = [] }, ReqGenDecisionKind.Reject, "验收准则不可判定"));

        Assert.False(result.FileWritten);
        Assert.False(File.Exists(Path.Combine(temp.Root, "requirements", "sys.2", "SYSR-001.md")));
        Assert.True(result.Record.IsRejected);
        Assert.Equal(string.Empty, result.Record.ConfirmedBy);

        var audit = await new TraceAuditLog(temp.Root).ReadAsync();
        Assert.Equal(TraceAuditActions.RequirementReject, audit[0].Action);
    }

    [Fact]
    public async Task Confirming_the_same_content_twice_records_it_once()
    {
        using var temp = new TempDirectory();
        var service = Service(temp);

        var first = await service.ConfirmAsync(Request(Slots()));
        var second = await service.ConfirmAsync(Request(Slots(), turn: 2));

        Assert.False(first.AlreadyRecorded);
        Assert.True(second.AlreadyRecorded);
        Assert.False(second.FileWritten);
        Assert.Single(await new ReqGenStore(temp.Root).ReadAsync("SYSR-001"));
        Assert.Single(await new TraceAuditLog(temp.Root).ReadAsync());
    }

    [Fact]
    public async Task A_file_edited_after_confirmation_is_not_overwritten_without_the_reviewed_hash()
    {
        using var temp = new TempDirectory();
        var writer = new ReqGenWriter(temp.Root);
        var slots = Slots();
        var first = await writer.WriteAsync(slots);

        await File.AppendAllTextAsync(first.AbsolutePath, "\nSomeone edited this.\n");
        var editedHash = ReqGenWriter.DocumentHashOfFile(first.AbsolutePath);
        var before = await File.ReadAllTextAsync(first.AbsolutePath);

        await Assert.ThrowsAsync<ReqGenWriteConflictException>(() => writer.WriteAsync(slots));
        await Assert.ThrowsAsync<ReqGenWriteConflictException>(() => writer.WriteAsync(slots, first.DocumentHash));

        Assert.Equal(before, await File.ReadAllTextAsync(first.AbsolutePath));

        var rewritten = await writer.WriteAsync(slots with { Title = "Doors lock while moving" }, editedHash);
        Assert.False(rewritten.Created);
        Assert.Contains("Doors lock while moving", await File.ReadAllTextAsync(first.AbsolutePath));
    }

    [Fact]
    public async Task Approving_the_document_block_does_not_make_the_confirmation_stale()
    {
        using var temp = new TempDirectory();
        var result = await Service(temp).ConfirmAsync(Request(Slots()));

        var text = await File.ReadAllTextAsync(result.AbsolutePath);
        var blockStart = text.IndexOf("```polypane-doc", StringComparison.Ordinal);
        Assert.True(blockStart > 0);
        var approved = text[..blockStart] +
                       text[blockStart..].Replace("\"status\": \"draft\"", "\"status\": \"approved\"");
        await File.WriteAllTextAsync(result.AbsolutePath, approved);

        Assert.NotEqual(result.Record.DocumentFileHash, TraceWriteGuard.HashFile(result.AbsolutePath));
        Assert.Equal(result.Record.DocumentHash, ReqGenWriter.DocumentHashOfFile(result.AbsolutePath));

        var report = await TraceGate.RunAsync(temp.Root);
        Assert.DoesNotContain(report.Findings, finding => finding.Code == ReqGenGate.StaleCode);

        await File.AppendAllTextAsync(result.AbsolutePath, "\nThe prose also changed.\n");
        var edited = await TraceGate.RunAsync(temp.Root);
        Assert.Contains(edited.Findings, finding => finding.Code == ReqGenGate.StaleCode);
    }

    [Fact]
    public async Task The_gate_reports_a_requirement_without_a_confirmation_record()
    {
        using var temp = new TempDirectory();
        WriteRequirement(temp, "SYSR-009");

        var report = await TraceGate.RunAsync(temp.Root);

        var finding = Assert.Single(report.Findings, item => item.Code == ReqGenGate.MissingCode);
        Assert.Contains("SYSR-009", finding.Message, StringComparison.Ordinal);
        Assert.False(finding.IsError);
    }

    [Fact]
    public async Task The_gate_reports_an_edit_after_confirmation_as_stale()
    {
        using var temp = new TempDirectory();
        var result = await Service(temp).ConfirmAsync(Request(Slots()));
        await File.AppendAllTextAsync(result.AbsolutePath, "\nLater hand edit.\n");

        var report = await TraceGate.RunAsync(temp.Root);

        Assert.DoesNotContain(report.Findings, item => item.Code == ReqGenGate.MissingCode);
        var finding = Assert.Single(report.Findings, item => item.Code == ReqGenGate.StaleCode);
        Assert.Contains("SYSR-001", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_gate_reports_a_rejected_requirement_and_can_be_raised_to_an_error()
    {
        using var temp = new TempDirectory();
        await Service(temp).ConfirmAsync(
            Request(Slots(), ReqGenDecisionKind.Reject, "验收准则不可判定"));
        WriteRequirement(temp, "SYSR-001");

        var report = await TraceGate.RunAsync(temp.Root);
        var finding = Assert.Single(report.Findings, item => item.Code == ReqGenGate.RejectedCode);
        Assert.False(finding.IsError);

        temp.WriteFile(
            ReqGenGate.SettingsRelativePath,
            """{ "severity": { "reqgen.rejected": "error" } }""");

        var raised = await TraceGate.RunAsync(temp.Root);
        var error = Assert.Single(raised.Findings, item => item.Code == ReqGenGate.RejectedCode);
        Assert.True(error.IsError);
        Assert.False(raised.Pass);
    }

    private static void WriteRequirement(TempDirectory temp, string id) =>
        temp.WriteFile(
            $"requirements/sys.2/{id}.md",
            $$"""
            # Placeholder requirement

            ## Description

            Written by hand for the gate test.

            ```polypane
            {"id":"{{id}}","kind":"SystemRequirement","processes":["SYS.2"],"attributes":{"status":"draft","owner":"zhang","verification":"test"},"links":[]}
            ```
            """);
}
