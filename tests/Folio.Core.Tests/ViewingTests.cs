using Folio.Documents;
using Folio.Threading;
using Folio.Viewing;

namespace Folio.CoreTests;

public sealed class ZoomMathTests
{
    [Fact]
    public void Steps_through_presets()
    {
        Assert.Equal(1.1, ZoomMath.StepIn(1.0));
        Assert.Equal(0.9, ZoomMath.StepOut(1.0));
        Assert.Equal(1.25, ZoomMath.StepIn(1.17));
        Assert.Equal(ZoomMath.Max, ZoomMath.StepIn(ZoomMath.Max));
        Assert.Equal(ZoomMath.Min, ZoomMath.StepOut(ZoomMath.Min));
    }

    [Fact]
    public void Fits_width_and_page()
    {
        // A letter page is 612pt = 816 DIP wide at 100%.
        Assert.Equal(1.0, ZoomMath.FitWidth(612, 816 + 40, 20), 6);
        Assert.Equal(0.5, ZoomMath.FitPage(612, 792, 2000, 528 + 40, 20), 6);
        Assert.Equal(1.0, ZoomMath.FitWidth(0, 500, 20));
        Assert.Equal(ZoomMath.Min, ZoomMath.FitWidth(612, 10, 20));
    }

    [Fact]
    public void Clamps_nonsense() => Assert.Equal(1.0, ZoomMath.Clamp(double.NaN));

    [Fact]
    public void Formats_as_percent() => Assert.Equal("125%", ZoomMath.Format(1.25));
}

public sealed class PageStackLayoutTests
{
    // Pages 100 tall, 10 apart, 20 padding: tops at 20, 130, 240; extent 360.
    private readonly PageStackLayout _layout = new([100, 100, 100], padding: 20, spacing: 10);

    [Fact]
    public void Computes_extent_and_tops()
    {
        Assert.Equal(360, _layout.ExtentHeight);
        Assert.Equal(130, _layout.TopOf(1));
        Assert.Equal(40, new PageStackLayout([], 20, 10).ExtentHeight);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(110, 1)]
    [InlineData(118, 1)]
    [InlineData(260, 2)] // scrolled to the bottom
    public void Current_page_follows_the_reading_line(double offset, int expected) =>
        Assert.Equal(expected, _layout.CurrentPage(offset, viewportHeight: 100));

    [Fact]
    public void Visible_range_includes_partially_shown_pages_and_extras()
    {
        Assert.Equal((0, 1), _layout.VisibleRange(100, 40));
        Assert.Equal((0, 2), _layout.VisibleRange(100, 40, extraPages: 1));
        Assert.Equal((2, 2), _layout.VisibleRange(250, 100));
    }

    [Fact]
    public void Anchor_round_trips_through_offset()
    {
        var (index, fraction) = _layout.AnchorAt(150);
        Assert.Equal(1, index);
        Assert.Equal(150, _layout.OffsetFor(index, fraction), 6);
    }
}

public sealed class PageRectTests
{
    private static readonly PageSize Letter = new(600, 800);
    private static readonly PageRect R = new(10, 20, 30, 40);

    [Fact]
    public void Turns_with_the_page()
    {
        Assert.Equal(R, R.Rotated(Letter, 0));
        Assert.Equal(new PageRect(740, 10, 40, 30), R.Rotated(Letter, 1));
        Assert.Equal(new PageRect(560, 740, 30, 40), R.Rotated(Letter, 2));
        Assert.Equal(new PageRect(20, 560, 40, 30), R.Rotated(Letter, 3));
    }

    [Fact]
    public void Four_quarter_turns_are_identity()
    {
        var r = R;
        var size = Letter;
        for (var i = 0; i < 4; i++)
        {
            r = r.Rotated(size, 1);
            size = size.Rotated(1);
        }
        Assert.Equal(R, r);
    }
}

public sealed class SerialWorkQueueTests
{
    [Fact]
    public async Task Runs_work_and_returns_results()
    {
        using var queue = new SerialWorkQueue();
        Assert.Equal(42, await queue.Enqueue(() => 42));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.Enqueue<int>(() => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Newest_waiting_item_runs_first_and_cancelled_items_are_skipped()
    {
        using var queue = new SerialWorkQueue();
        var gate = new ManualResetEventSlim();
        var order = new List<string>();
        var blocker = queue.Enqueue(() => { gate.Wait(); return 0; });
        await Task.Delay(50); // let the blocker start

        using var cts = new CancellationTokenSource();
        var older = queue.Enqueue(() => { lock (order) order.Add("older"); return 1; });
        var cancelled = queue.Enqueue(() => { lock (order) order.Add("cancelled"); return 2; }, cts.Token);
        var newer = queue.Enqueue(() => { lock (order) order.Add("newer"); return 3; });
        cts.Cancel();
        gate.Set();

        await Task.WhenAll(blocker, older, newer);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(["newer", "older"], order);
    }
}
