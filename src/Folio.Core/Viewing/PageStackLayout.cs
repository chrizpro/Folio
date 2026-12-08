namespace Folio.Viewing;

/// <summary>
/// The vertical layout of pages in the continuous viewer: <see cref="Padding"/> above the first page and below the
/// last, <see cref="Spacing"/> between pages. Answers which page is where without asking the UI.
/// </summary>
public sealed class PageStackLayout
{
    private readonly double[] _tops;
    private readonly double[] _heights;

    public PageStackLayout(IReadOnlyList<double> pageHeights, double padding, double spacing)
    {
        Padding = padding;
        Spacing = spacing;
        _heights = pageHeights.ToArray();
        _tops = new double[_heights.Length];
        var y = padding;
        for (var i = 0; i < _heights.Length; i++)
        {
            _tops[i] = y;
            y += _heights[i] + spacing;
        }
        ExtentHeight = _heights.Length == 0 ? 2 * padding : y - spacing + padding;
    }

    public double Padding { get; }
    public double Spacing { get; }
    public double ExtentHeight { get; }
    public int Count => _heights.Length;

    public double TopOf(int index) => _tops[Math.Clamp(index, 0, Math.Max(0, Count - 1))];

    public double HeightOf(int index) => _heights[index];

    /// <summary>
    /// The page a reader is on: the one under a line 25% down the viewport, or the nearest page above it when that
    /// line falls in a gap. At the very bottom of the document it is the last page.
    /// </summary>
    public int CurrentPage(double offset, double viewportHeight)
    {
        if (Count == 0) return -1;
        if (offset + viewportHeight >= ExtentHeight - 1) return Count - 1;
        var line = offset + viewportHeight * 0.25;
        var i = Array.BinarySearch(_tops, line);
        if (i < 0) i = ~i - 1;
        return Math.Clamp(i, 0, Count - 1);
    }

    /// <summary>The pages that intersect the viewport, widened by <paramref name="extraPages"/> on each side.</summary>
    public (int First, int Last) VisibleRange(double offset, double viewportHeight, int extraPages = 0)
    {
        if (Count == 0) return (0, -1);
        var first = Array.BinarySearch(_tops, offset);
        if (first < 0) first = Math.Max(0, ~first - 1);
        var last = first;
        while (last + 1 < Count && _tops[last + 1] < offset + viewportHeight) last++;
        return (Math.Max(0, first - extraPages), Math.Min(Count - 1, last + extraPages));
    }

    /// <summary>The scroll offset that keeps the same spot of page <paramref name="index"/> at the viewport top.</summary>
    public double OffsetFor(int index, double fractionDown = 0) =>
        Count == 0 ? 0 : Math.Max(0, TopOf(index) + HeightOf(Math.Clamp(index, 0, Count - 1)) * fractionDown - Padding / 2);

    /// <summary>The page at the viewport top and how far down it the top edge is (0 = page top).</summary>
    public (int Index, double Fraction) AnchorAt(double offset)
    {
        if (Count == 0) return (0, 0);
        var target = offset + Padding / 2;
        var i = Array.BinarySearch(_tops, target);
        if (i < 0) i = Math.Max(0, ~i - 1);
        i = Math.Min(i, Count - 1);
        var fraction = _heights[i] <= 0 ? 0 : Math.Clamp((target - _tops[i]) / _heights[i], 0, 1);
        return (i, fraction);
    }
}
