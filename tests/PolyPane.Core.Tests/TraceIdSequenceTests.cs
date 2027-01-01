using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceIdSequenceTests
{
    [Fact]
    public void An_item_keeps_the_prefix_its_module_uses_and_skips_used_numbers()
    {
        var id = TraceIdSequence.NextItemId(
            TraceNodeKind.SystemRequirement,
            ["SYSR-001", "SYSR-003"],
            ["SYSR-001", "SYSR-003", "SYSA-001"]);

        Assert.Equal("SYSR-004", id);
    }

    [Fact]
    public void An_empty_module_falls_back_to_the_kind_convention()
    {
        Assert.Equal("SWER-001", TraceIdSequence.NextItemId(TraceNodeKind.SoftwareRequirement, [], []));
        Assert.Equal(
            "STKH-001",
            TraceIdSequence.NextItemId(TraceNodeKind.StakeholderRequirement, [], ["SYS2-001"]));
    }

    [Fact]
    public void A_number_is_never_handed_out_twice_even_when_the_highest_item_is_gone()
    {
        Assert.Equal(
            "STKH-003",
            TraceIdSequence.NextItemId(
                TraceNodeKind.StakeholderRequirement,
                ["STKH-002"],
                ["STKH-002", "STKH-001"]));
    }

    [Fact]
    public void A_project_prefix_that_is_not_the_convention_still_wins()
    {
        Assert.Equal(
            "SYS2-002",
            TraceIdSequence.NextItemId(TraceNodeKind.StakeholderRequirement, ["SYS2-001"], ["SYS2-001"]));
    }

    [Fact]
    public void Documents_run_one_sequence_per_module()
    {
        Assert.Equal("DOC-SYS1-001", TraceIdSequence.NextDocumentId("SYS.1", []));
        Assert.Equal(
            "DOC-SYS1-002",
            TraceIdSequence.NextDocumentId("SYS.1", ["DOC-SYS1-001", "DOC-SYS2-001"]));
        Assert.Equal(
            "DOC-SYS2-002",
            TraceIdSequence.NextDocumentId("SYS.2", ["DOC-SYS1-001", "DOC-SYS2-001"]));
        Assert.Equal("DOC-001", TraceIdSequence.NextDocumentId(string.Empty, []));
    }

    [Fact]
    public void Identifiers_without_a_trailing_number_do_not_move_the_sequence()
    {
        Assert.Equal(
            "STKH-002",
            TraceIdSequence.NextItemId(
                TraceNodeKind.StakeholderRequirement,
                ["STKH-001"],
                ["STKH-001", "DOC-SRS", "review-notes", string.Empty]));
    }
}
