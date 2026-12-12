using Folio.Viewing;

namespace Folio.CoreTests;

public sealed class ReadingModeTests
{
    [Fact]
    public void Book_rows_pair_pages_from_the_first_and_leave_an_odd_last_page_alone()
    {
        Assert.Equal([[0, 1], [2, 3], [4, 5]], PageStackLayout.RowsFor(6, ReadingMode.Book).Select(r => r.ToArray()));
        Assert.Equal([[0, 1], [2, 3], [4]], PageStackLayout.RowsFor(5, ReadingMode.Book).Select(r => r.ToArray()));
        Assert.Equal([[0]], PageStackLayout.RowsFor(1, ReadingMode.Book).Select(r => r.ToArray()));
        Assert.Equal(7, PageStackLayout.RowsFor(7, ReadingMode.Continuous).Count);
        Assert.Empty(PageStackLayout.RowsFor(0, ReadingMode.Book));
    }

    [Fact]
    public void Book_layout_shares_a_row_top_and_steps_by_spread()
    {
        var layout = new PageStackLayout([100, 100, 120, 100, 100], 24, 16, ReadingMode.Book);
        Assert.Equal(layout.TopOf(2), layout.TopOf(3));
        Assert.Equal(24 + 100 + 16, layout.TopOf(2));
        Assert.Equal(24 + 100 + 16 + 120 + 16, layout.TopOf(4));     // the taller page sets the row height
        Assert.Equal(2, layout.StepRow(0, 1));
        Assert.Equal(4, layout.StepRow(3, 1));
        Assert.Equal(2, layout.StepRow(4, -1));
        Assert.Equal(0, layout.StepRow(1, -1));
        Assert.Equal(2, layout.CurrentPage(layout.TopOf(3) - 12, 100)); // the spread reports its left page
        Assert.Equal((2, 4), layout.VisibleRange(layout.TopOf(2), 200));
    }

    [Fact]
    public void Page_mode_centres_a_short_page_and_reads_the_page_in_the_middle()
    {
        var layout = new PageStackLayout([300, 300, 300], 24, 800, ReadingMode.Page);
        var offset = layout.CenteredOffset(1, 800);
        Assert.Equal(layout.TopOf(1) - 250, offset);
        Assert.Equal(1, layout.CurrentPage(offset, 800));
        Assert.Equal((offset, offset), layout.RangeOf(1, 800));
    }

    [Fact]
    public void Page_turner_turns_a_page_that_fits_on_one_notch_and_then_waits()
    {
        var layout = new PageStackLayout([300, 300, 300], 24, 800, ReadingMode.Page);
        var turner = new PageTurner();
        var now = new DateTime(2026, 1, 1);
        var at = layout.CenteredOffset(0, 800);
        var step = turner.Scroll(layout, 0, at, 800, 1, now);
        Assert.Equal((layout.CenteredOffset(1, 800), true), step);
        Assert.Null(turner.Scroll(layout, 1, step!.Value.Offset, 800, 1, now.AddMilliseconds(100))); // momentum swallowed
        Assert.Equal((layout.CenteredOffset(2, 800), true), turner.Scroll(layout, 1, step.Value.Offset, 800, 1, now.AddSeconds(1)));
        Assert.Null(turner.Scroll(layout, 2, layout.CenteredOffset(2, 800), 800, 1, now.AddSeconds(2)));   // last page
        Assert.Equal((at, true), turner.Scroll(layout, 1, layout.CenteredOffset(1, 800), 800, -1, now.AddSeconds(3)));
    }

    [Fact]
    public void Page_turner_scrolls_through_a_tall_page_before_turning()
    {
        var layout = new PageStackLayout([1000, 1000], 24, 600, ReadingMode.Page);
        var turner = new PageTurner { PixelsPerNotch = 100 };
        var now = new DateTime(2026, 1, 1);
        var (min, max) = layout.RangeOf(0, 600);
        Assert.Equal(min + 100, turner.Scroll(layout, 0, min, 600, 1, now)!.Value.Offset);
        Assert.Equal((max, false), turner.Scroll(layout, 0, max - 30, 600, 1, now));       // stops at the edge
        Assert.Null(turner.Scroll(layout, 0, max, 600, 0.5, now));                         // not far enough yet
        var turned = turner.Scroll(layout, 0, max, 600, 0.5, now);
        Assert.Equal((layout.RangeOf(1, 600).Min, true), turned);
        // Going back up lands on the previous page's bottom.
        Assert.Equal((max, true), turner.Scroll(layout, 1, layout.RangeOf(1, 600).Min, 600, -1, now.AddSeconds(1)));
    }
}
