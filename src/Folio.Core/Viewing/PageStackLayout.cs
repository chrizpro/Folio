namespace Folio.Viewing;

/// <summary>How pages are laid out for reading.</summary>
public enum ReadingMode
{
    /// <summary>One column of pages, scrolled freely.</summary>
    Continuous,

    /// <summary>Two pages side by side like an open book; the first page (the cover) sits alone on the right.</summary>
    Book,

    /// <summary>One page at a time; scrolling past its edge turns to the next.</summary>
    Page,
}

/// <summary>
/// The vertical layout of pages in the viewer, in rows: one page per row, or two-page spreads in
/// <see cref="ReadingMode.Book"/>. <see cref="Padding"/> above the first row and below the last, <see cref="Spacing"/>
/// between rows. Answers which page is where without asking the UI. Page indices are positions in reading order.
/// </summary>
public sealed class PageStackLayout
{
    private readonly double[] _heights;
    private readonly int[] _rowOf;
    private readonly double[] _rowTops;
    private readonly double[] _rowHeights;
    private readonly IReadOnlyList<IReadOnlyList<int>> _rows;

    public PageStackLayout(IReadOnlyList<double> pageHeights, double padding, double spacing, ReadingMode mode = ReadingMode.Continuous)
    {
        Padding = padding;
        Spacing = spacing;
        Mode = mode;
        _heights = pageHeights.ToArray();
        _rows = RowsFor(_heights.Length, mode);
        _rowOf = new int[_heights.Length];
        _rowTops = new double[_rows.Count];
        _rowHeights = new double[_rows.Count];
        var y = padding;
        for (var r = 0; r < _rows.Count; r++)
        {
            _rowTops[r] = y;
            foreach (var p in _rows[r])
            {
                _rowOf[p] = r;
                _rowHeights[r] = Math.Max(_rowHeights[r], _heights[p]);
            }
            y += _rowHeights[r] + spacing;
        }
        ExtentHeight = _rows.Count == 0 ? 2 * padding : y - spacing + padding;
    }

    /// <summary>The pages of each row, in order: pairs in book mode (after a lone cover), else one page each.</summary>
    public static IReadOnlyList<IReadOnlyList<int>> RowsFor(int pageCount, ReadingMode mode)
    {
        var rows = new List<IReadOnlyList<int>>();
        if (mode != ReadingMode.Book)
        {
            for (var i = 0; i < pageCount; i++) rows.Add([i]);
            return rows;
        }
        if (pageCount > 0) rows.Add([0]);
        for (var i = 1; i < pageCount; i += 2) rows.Add(i + 1 < pageCount ? [i, i + 1] : [i]);
        return rows;
    }

    public double Padding { get; }
    public double Spacing { get; }
    public ReadingMode Mode { get; }
    public double ExtentHeight { get; }
    public int Count => _heights.Length;
    public IReadOnlyList<IReadOnlyList<int>> Rows => _rows;

    public int RowOf(int index) => Count == 0 ? 0 : _rowOf[Math.Clamp(index, 0, Count - 1)];

    public double TopOf(int index) => Count == 0 ? Padding : _rowTops[RowOf(index)];

    public double HeightOf(int index) => _heights[index];

    public double RowHeightOf(int index) => Count == 0 ? 0 : _rowHeights[RowOf(index)];

    /// <summary>The first page of the row before or after the one holding <paramref name="index"/>, clamped to the ends.</summary>
    public int StepRow(int index, int direction)
    {
        if (Count == 0) return 0;
        var row = Math.Clamp(RowOf(index) + Math.Sign(direction), 0, _rows.Count - 1);
        return _rows[row][0];
    }

    /// <summary>
    /// The page a reader is on: the first page of the row under a line 25% down the viewport (the middle in page
    /// mode), or of the nearest row above it when that line falls in a gap. At the very bottom it is the last row.
    /// </summary>
    public int CurrentPage(double offset, double viewportHeight)
    {
        if (Count == 0) return -1;
        if (offset + viewportHeight >= ExtentHeight - 1) return _rows[^1][0];
        var line = offset + viewportHeight * (Mode == ReadingMode.Page ? 0.5 : 0.25);
        var r = Array.BinarySearch(_rowTops, line);
        if (r < 0) r = ~r - 1;
        r = Math.Clamp(r, 0, _rows.Count - 1);
        // In page mode a line in the gap belongs to whichever page is closer.
        if (Mode == ReadingMode.Page && r + 1 < _rows.Count && line > _rowTops[r] + _rowHeights[r]
            && _rowTops[r + 1] - line < line - (_rowTops[r] + _rowHeights[r]))
            r++;
        return _rows[r][0];
    }

    /// <summary>The pages that intersect the viewport, widened by <paramref name="extraPages"/> rows on each side.</summary>
    public (int First, int Last) VisibleRange(double offset, double viewportHeight, int extraPages = 0)
    {
        if (Count == 0) return (0, -1);
        var first = Array.BinarySearch(_rowTops, offset);
        if (first < 0) first = Math.Max(0, ~first - 1);
        var last = first;
        while (last + 1 < _rows.Count && _rowTops[last + 1] < offset + viewportHeight) last++;
        first = Math.Max(0, first - extraPages);
        last = Math.Min(_rows.Count - 1, last + extraPages);
        return (_rows[first][0], _rows[last][^1]);
    }

    /// <summary>The scroll offset that keeps the same spot of page <paramref name="index"/> at the viewport top.</summary>
    public double OffsetFor(int index, double fractionDown = 0) =>
        Count == 0 ? 0 : Math.Max(0, TopOf(index) + HeightOf(Math.Clamp(index, 0, Count - 1)) * fractionDown - Padding / 2);

    /// <summary>The offset that shows page <paramref name="index"/>'s row centred, or its top when it is taller than the view.</summary>
    public double CenteredOffset(int index, double viewportHeight)
    {
        if (Count == 0) return 0;
        var height = RowHeightOf(index);
        var margin = Math.Max(Padding / 2, (viewportHeight - height) / 2);
        return Math.Max(0, TopOf(index) - margin);
    }

    /// <summary>The scroll range within which page <paramref name="index"/>'s row fills the view (page mode).</summary>
    public (double Min, double Max) RangeOf(int index, double viewportHeight)
    {
        var min = CenteredOffset(index, viewportHeight);
        var max = Math.Max(min, TopOf(index) + RowHeightOf(index) + Padding / 2 - viewportHeight);
        return (min, max);
    }

    /// <summary>The page at the viewport top and how far down it the top edge is (0 = page top).</summary>
    public (int Index, double Fraction) AnchorAt(double offset)
    {
        if (Count == 0) return (0, 0);
        var target = offset + Padding / 2;
        var r = Array.BinarySearch(_rowTops, target);
        if (r < 0) r = Math.Max(0, ~r - 1);
        r = Math.Min(r, _rows.Count - 1);
        var i = _rows[r][0];
        var fraction = _heights[i] <= 0 ? 0 : Math.Clamp((target - _rowTops[r]) / _heights[i], 0, 1);
        return (i, fraction);
    }
}
