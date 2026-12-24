using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class TraceMatrixWindowingTests
{
    [Fact]
    public void An_empty_matrix_has_no_window()
    {
        var window = TraceMatrixWindowing.Compute(0, 0, 430);

        Assert.Equal(0, window.First);
        Assert.Equal(0, window.Count);
    }

    [Fact]
    public void The_window_covers_the_viewport_plus_an_overscan_band()
    {
        var window = TraceMatrixWindowing.Compute(10_000, 0, 430, overscan: 6);

        Assert.Equal(0, window.First);
        // ceil(430 / 26) = 17 visible rows, plus 12 overscan and one guard row.
        Assert.Equal(30, window.Count);
        Assert.True(window.Count < 10_000);
    }

    [Fact]
    public void Scrolling_moves_the_window_and_keeps_it_bounded()
    {
        var nearTop = TraceMatrixWindowing.Compute(10_000, 0, 430, overscan: 6);
        var scrolled = TraceMatrixWindowing.Compute(10_000, 2_600, 430, overscan: 6);
        var nearBottom = TraceMatrixWindowing.Compute(10_000, 259_900, 430, overscan: 6);

        Assert.Equal(100 - 6, scrolled.First);
        Assert.True(scrolled.First > nearTop.First);
        Assert.Equal(30, scrolled.Count);

        // The last window clamps to the final row instead of running past it.
        Assert.Equal(9_990, nearBottom.First);
        Assert.Equal(10, nearBottom.Count);
    }

    [Fact]
    public void A_short_matrix_realises_every_row()
    {
        var window = TraceMatrixWindowing.Compute(4, 0, 430, overscan: 6);

        Assert.Equal(0, window.First);
        Assert.Equal(4, window.Count);
    }

    [Fact]
    public void A_negative_offset_is_treated_as_the_top()
    {
        var window = TraceMatrixWindowing.Compute(500, -120, 430, overscan: 6);

        Assert.Equal(0, window.First);
        Assert.Equal(30, window.Count);
    }
}
