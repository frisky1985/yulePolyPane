using PolyPane.Core.Team;
using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class SupDocumentLifecycleTests
{
    [Fact]
    public async Task Scanner_reads_approval_reference_and_supersedes()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("docs/doc.md", """
            ```polypane-doc
            {"id":"DOC-2","version":"2.0","status":"Released","owner":"qa","approvedBy":"lead","approvedAt":"2026-12-27T09:00:00Z","approvalId":"APR-7","supersedes":"DOC-1"}
            ```
            """);

        var document = Assert.Single((await new SupDocumentScanner().ScanAsync(temp.Root)).Documents);

        Assert.Equal("2026-12-27T09:00:00Z", document.ApprovedAt);
        Assert.Equal("APR-7", document.ApprovalId);
        Assert.Equal("DOC-1", document.Supersedes);
    }

    [Fact]
    public void Lifecycle_allows_the_declared_chain_and_rejects_skips()
    {
        var draft = Document(SupDocumentStatus.Draft);
        var submitted = Allowed(Apply(draft, SupDocumentTransition.SubmitForReview, "author"));
        Assert.Equal(SupDocumentStatus.InReview, submitted.Status);
        Assert.Equal(string.Empty, submitted.ApprovedBy);

        var approved = Allowed(Apply(submitted, SupDocumentTransition.Approve, "lead"));
        Assert.Equal(SupDocumentStatus.Approved, approved.Status);
        Assert.Equal("lead", approved.ApprovedBy);
        Assert.Equal("APR-1", approved.ApprovalId);
        Assert.Equal("2026-12-27T10:00:00Z", approved.ApprovedAt);

        var released = Allowed(Apply(approved, SupDocumentTransition.Release, "lead"));
        Assert.Equal(SupDocumentStatus.Released, released.Status);

        var obsolete = Allowed(Apply(released, SupDocumentTransition.Obsolete, "lead"));
        Assert.Equal(SupDocumentStatus.Obsolete, obsolete.Status);

        Assert.False(SupDocumentLifecycle.Apply(
            draft,
            SupDocumentTransition.Approve,
            "lead",
            "APR-1",
            "2026-12-27T10:00:00Z").Allowed);
        Assert.False(SupDocumentLifecycle.Apply(
            submitted,
            SupDocumentTransition.Release,
            "lead",
            string.Empty,
            string.Empty).Allowed);
        Assert.False(SupDocumentLifecycle.Apply(
            obsolete,
            SupDocumentTransition.ReturnToDraft,
            "lead",
            string.Empty,
            string.Empty).Allowed);
        Assert.True(SupDocumentLifecycle.Apply(
            approved,
            SupDocumentTransition.Obsolete,
            "lead",
            string.Empty,
            string.Empty).Allowed);
    }

    [Fact]
    public void Approval_requires_actor_reference_and_iso_time()
    {
        var submitted = Document(SupDocumentStatus.InReview);

        var missingActor = SupDocumentLifecycle.Apply(
            submitted,
            SupDocumentTransition.Approve,
            " ",
            "APR-1",
            "2026-12-27T10:00:00Z");
        Assert.False(missingActor.Allowed);
        Assert.Contains(missingActor.Problems, problem => problem.Contains("actor", StringComparison.OrdinalIgnoreCase));

        var missingReference = SupDocumentLifecycle.Apply(
            submitted,
            SupDocumentTransition.Approve,
            "lead",
            string.Empty,
            "2026-12-27T10:00:00Z");
        Assert.False(missingReference.Allowed);
        Assert.Contains(missingReference.Problems, problem => problem.Contains("approval reference", StringComparison.OrdinalIgnoreCase));

        var badTime = SupDocumentLifecycle.Apply(
            submitted,
            SupDocumentTransition.Approve,
            "lead",
            "APR-1",
            "yesterday");
        Assert.False(badTime.Allowed);
        Assert.Contains(badTime.Problems, problem => problem.Contains("ISO-8601", StringComparison.Ordinal));
        Assert.Contains("not an authenticated identity", SupDocumentLifecycle.LocalApprovalNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void Returning_to_draft_clears_the_approval()
    {
        var approved = Document(
            SupDocumentStatus.InReview,
            approvedBy: "",
            approvalId: "APR-2",
            approvedAt: "2026-12-27T10:00:00Z");

        var result = SupDocumentLifecycle.Apply(
            approved,
            SupDocumentTransition.ReturnToDraft,
            "lead",
            string.Empty,
            string.Empty);

        Assert.True(result.Allowed);
        Assert.Equal(SupDocumentStatus.Draft, result.Document!.Status);
        Assert.Equal(string.Empty, result.Document.ApprovedBy);
        Assert.Equal(string.Empty, result.Document.ApprovalId);
        Assert.Equal(string.Empty, result.Document.ApprovedAt);
    }

    [Fact]
    public void Editor_rewrites_only_the_target_block_and_keeps_newlines()
    {
        var markdown = "# Docs\r\n\r\n```polypane-doc\r\n{\"id\":\"DOC-1\",\"version\":\"1.0\",\"status\":\"Draft\"}\r\n```\r\n\r\nProse stays.\r\n\r\n```polypane-doc\r\n{\"id\":\"DOC-2\",\"version\":\"1.0\",\"status\":\"Draft\"}\r\n```\r\n";

        var updated = SupDocumentEditor.SetFields(
            markdown,
            "DOC-2",
            new Dictionary<string, string?>
            {
                ["status"] = "InReview",
                ["approvedBy"] = "lead",
                ["approvalId"] = string.Empty
            });

        Assert.Contains("Prose stays.\r\n", updated, StringComparison.Ordinal);
        Assert.Contains("DOC-1", updated, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"InReview\"", updated, StringComparison.Ordinal);
        Assert.Contains("\"approvedBy\": \"lead\"", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("approvalId", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", updated.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Appending_a_document_block_is_scannable()
    {
        using var temp = new TempDirectory();
        var markdown = SupDocumentEditor.AppendDocument(
            "# Project plan\n",
            """
            {
              "id": "MAN3-PLAN",
              "version": "0.1",
              "status": "Draft",
              "owner": "",
              "processes": ["MAN.3"],
              "evidenceType": "project-plan"
            }
            """);
        temp.WriteFile("docs/plan.md", markdown);

        var document = Assert.Single((await new SupDocumentScanner().ScanAsync(temp.Root)).Documents);
        Assert.Equal("MAN3-PLAN", document.Id);
        Assert.Equal(["MAN.3"], document.Processes);
        Assert.Equal("project-plan", document.EvidenceType);
    }

    [Fact]
    public void Diff_reports_added_and_removed_lines_with_numbers()
    {
        var result = TraceDocumentDiff.Compare(
            "docs/doc.md",
            "alpha\nbeta\ngamma",
            "alpha\nchanged\ngamma\ndelta");

        Assert.True(result.HasChanges);
        Assert.Equal(2, result.Added);
        Assert.Equal(1, result.Removed);
        Assert.Contains(result.Lines, line =>
            line.Kind == TraceDocumentDiffKind.Removed && line.BaselineLine == 2 && line.Text == "beta");
        Assert.Contains(result.Lines, line =>
            line.Kind == TraceDocumentDiffKind.Added && line.CurrentLine == 2 && line.Text == "changed");
        Assert.Contains(result.Lines, line =>
            line.Kind == TraceDocumentDiffKind.Added && line.CurrentLine == 4 && line.Text == "delta");

        var unchanged = TraceDocumentDiff.Compare("docs/doc.md", "a\nb", "a\nb");
        Assert.False(unchanged.HasChanges);
        Assert.Equal("No line changes against the frozen baseline.", unchanged.Summary);
    }

    [Fact]
    public void Diff_can_compare_against_a_frozen_baseline()
    {
        var baseline = new TraceBaseline
        {
            BaselineId = "BL-1",
            FrozenAt = DateTimeOffset.UnixEpoch,
            SourceRevision = "rev",
            PreviousBaselineId = string.Empty,
            PreviousHash = string.Empty,
            GraphDigest = "digest",
            ContentHash = "content",
            Nodes = [],
            Relations = [],
            Processes = [],
            SourceDocuments =
            [
                new TraceBaselineSourceDocument
                {
                    RelativePath = "docs/doc.md",
                    Title = "Doc",
                    Markdown = "one\ntwo",
                    Sha256 = "sha"
                }
            ]
        };

        var result = TraceDocumentDiff.CompareToBaseline(baseline, "docs/doc.md", "one\nthree");
        Assert.NotNull(result);
        Assert.Equal(1, result!.Added);
        Assert.Equal(1, result.Removed);
        Assert.Null(TraceDocumentDiff.CompareToBaseline(baseline, "docs/other.md", "x"));
    }

    [Fact]
    public async Task Evidence_templates_create_an_unapproved_draft_skeleton()
    {
        Assert.Equal(6, OrganizationEvidenceTemplateCatalog.All.Count);
        var template = OrganizationEvidenceTemplateCatalog.Find("risk-register");
        Assert.NotNull(template);
        Assert.Equal("MAN.5", template!.Process);

        var markdown = OrganizationEvidenceTemplateCatalog.CreateSkeletonMarkdown(template, "RISK-1", "0.1");
        Assert.Contains("```polypane-doc", markdown, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"Draft\"", markdown, StringComparison.Ordinal);
        Assert.Contains("\"owner\": \"\"", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("approvedBy", markdown, StringComparison.Ordinal);
        Assert.Contains("does not create approvals", markdown, StringComparison.OrdinalIgnoreCase);

        using var temp = new TempDirectory();
        temp.WriteFile("docs/risk.md", markdown);
        var document = Assert.Single((await new SupDocumentScanner().ScanAsync(temp.Root)).Documents);
        Assert.Equal("MAN.5", Assert.Single(document.Processes));
        Assert.Equal("risk-register", document.EvidenceType);
        Assert.Contains("owner", OrganizationEvidenceTemplateCatalog.MissingFields(template, document));
    }

    [Fact]
    public void Draft_builder_bumps_version_and_clears_approval()
    {
        Assert.Equal("1.3", SupDocumentDrafts.NextVersion("1.2"));
        Assert.Equal("0.1", SupDocumentDrafts.NextVersion(""));
        Assert.Equal("A-2", SupDocumentDrafts.UniqueId("A", ["A", "B"]));
        Assert.Equal("C", SupDocumentDrafts.UniqueId("C", ["A", "B"]));

        var source = Document(
            SupDocumentStatus.Approved,
            approvedBy: "lead",
            approvalId: "APR-9",
            approvedAt: "2026-12-27T10:00:00Z");
        source = source with
        {
            Id = "DOC-1",
            Version = "1.2",
            Processes = ["SUP.9"],
            EvidenceType = "problem-record"
        };

        var markdown = SupDocumentDrafts.CreateMarkdown(source, "DOC-1-2", "1.3");
        Assert.Contains("\"supersedes\": \"DOC-1\"", markdown, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"Draft\"", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("approvedBy", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("approvalId", markdown, StringComparison.Ordinal);
    }

    private static SupDocument Allowed(SupDocumentTransitionResult result)
    {
        Assert.True(result.Allowed, string.Join(" ", result.Problems));
        Assert.NotNull(result.Document);
        return result.Document!;
    }

    private static SupDocumentTransitionResult Apply(
        SupDocument document,
        SupDocumentTransition transition,
        string actor) =>
        SupDocumentLifecycle.Apply(document, transition, actor, "APR-1", "2026-12-27T10:00:00Z");

    private static SupDocument Document(
        SupDocumentStatus status,
        string approvedBy = "",
        string approvalId = "",
        string approvedAt = "") => new()
    {
        Id = "DOC-1",
        Version = "1.0",
        Status = status,
        Owner = "owner",
        ApprovedBy = approvedBy,
        ApprovalId = approvalId,
        ApprovedAt = approvedAt,
        Source = new TraceSourceLocation("/project/docs/doc.md", 1),
        Revision = "rev"
    };
}
