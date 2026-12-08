using System.Collections.Immutable;

namespace Folio.Organize;

/// <summary>One page of an edited document: which source page it shows and how far it is turned.</summary>
/// <param name="SourceIndex">Zero-based page index in the source file.</param>
/// <param name="QuarterTurns">Extra clockwise rotation in 90° steps, 0–3.</param>
public readonly record struct PlannedPage(int SourceIndex, int QuarterTurns = 0);

/// <summary>
/// The page order of a document being organized: an immutable list of source pages, each possibly turned.
/// Every edit (rotate, delete, move) returns a new plan; positions are zero-based indexes into the plan.
/// </summary>
public sealed class PagePlan
{
    private PagePlan(ImmutableArray<PlannedPage> pages) => Pages = pages;

    public ImmutableArray<PlannedPage> Pages { get; }

    public int Count => Pages.Length;

    public static PagePlan Identity(int pageCount) =>
        new(Enumerable.Range(0, pageCount).Select(i => new PlannedPage(i)).ToImmutableArray());

    public static PagePlan From(IEnumerable<PlannedPage> pages) =>
        new(pages.Select(p => p with { QuarterTurns = Normalize(p.QuarterTurns) }).ToImmutableArray());

    /// <summary>True when the plan is the source document unchanged.</summary>
    public bool IsIdentity(int sourcePageCount) =>
        Count == sourcePageCount && Pages.Select((p, i) => p.SourceIndex == i && p.QuarterTurns == 0).All(x => x);

    public PagePlan Rotate(IEnumerable<int> positions, int quarterTurns)
    {
        var set = Valid(positions);
        return new PagePlan(Pages.Select((p, i) => set.Contains(i)
            ? p with { QuarterTurns = Normalize(p.QuarterTurns + quarterTurns) }
            : p).ToImmutableArray());
    }

    public PagePlan Delete(IEnumerable<int> positions)
    {
        var set = Valid(positions);
        return new PagePlan(Pages.Where((_, i) => !set.Contains(i)).ToImmutableArray());
    }

    /// <summary>Keeps only the given positions, in plan order (for extracting pages).</summary>
    public PagePlan Keep(IEnumerable<int> positions)
    {
        var set = Valid(positions);
        return new PagePlan(Pages.Where((_, i) => set.Contains(i)).ToImmutableArray());
    }

    /// <summary>
    /// Moves the selected pages one step up (<paramref name="direction"/> &lt; 0) or down (&gt; 0), keeping their
    /// relative order. A selected page already at the edge stays, and so do those packed against it.
    /// </summary>
    public PagePlan Move(IEnumerable<int> positions, int direction)
    {
        var set = Valid(positions);
        if (set.Count == 0 || direction == 0) return this;
        var list = Pages.ToList();
        var selected = list.Select((_, i) => set.Contains(i)).ToList();
        if (direction < 0)
        {
            for (var i = 1; i < list.Count; i++)
                if (selected[i] && !selected[i - 1]) Swap(i, i - 1);
        }
        else
        {
            for (var i = list.Count - 2; i >= 0; i--)
                if (selected[i] && !selected[i + 1]) Swap(i, i + 1);
        }
        return new PagePlan(list.ToImmutableArray());

        void Swap(int a, int b)
        {
            (list[a], list[b]) = (list[b], list[a]);
            (selected[a], selected[b]) = (selected[b], selected[a]);
        }
    }

    /// <summary>Where the selected positions end up after <see cref="Move"/> with the same arguments.</summary>
    public static IReadOnlyList<int> MovedPositions(int count, IEnumerable<int> positions, int direction)
    {
        var selected = new bool[count];
        foreach (var p in positions) if (p >= 0 && p < count) selected[p] = true;
        if (direction < 0)
        {
            for (var i = 1; i < count; i++)
                if (selected[i] && !selected[i - 1]) (selected[i], selected[i - 1]) = (false, true);
        }
        else if (direction > 0)
        {
            for (var i = count - 2; i >= 0; i--)
                if (selected[i] && !selected[i + 1]) (selected[i], selected[i + 1]) = (false, true);
        }
        return Enumerable.Range(0, count).Where(i => selected[i]).ToList();
    }

    private HashSet<int> Valid(IEnumerable<int> positions) => positions.Where(i => i >= 0 && i < Count).ToHashSet();

    private static int Normalize(int quarterTurns) => ((quarterTurns % 4) + 4) % 4;
}
