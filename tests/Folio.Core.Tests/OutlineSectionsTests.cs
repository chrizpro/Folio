using Folio.Documents;

namespace Folio.CoreTests;

public sealed class OutlineSectionsTests
{
    private static OutlineItem Item(string title, int page, params OutlineItem[] children) => new(title, page, children);

    [Fact]
    public void A_section_runs_to_the_next_entry_outside_it()
    {
        var sub = Item("1.1", 3);
        var one = Item("1", 2, sub, Item("1.2", 5));
        var two = Item("2", 8);
        var roots = new[] { Item("Front", 0), one, two };

        Assert.Equal((2, 8), OutlineSections.Range(roots, one, 10));   // includes its sub-sections
        Assert.Equal((3, 5), OutlineSections.Range(roots, sub, 10));
        Assert.Equal((8, 10), OutlineSections.Range(roots, two, 10));  // last one runs to the end
    }

    [Fact]
    public void Entries_on_the_same_page_or_earlier_dont_end_a_section()
    {
        var a = Item("A", 4);
        var roots = new[] { a, Item("Same page", 4), Item("Backwards", 1), Item("B", 6) };
        Assert.Equal((4, 6), OutlineSections.Range(roots, a, 9));
    }

    [Fact]
    public void Entries_without_a_page_or_not_in_the_outline_have_no_range()
    {
        var roots = new[] { Item("A", 0) };
        Assert.Null(OutlineSections.Range(roots, Item("No page", -1), 3));
        Assert.Null(OutlineSections.Range(roots, Item("Elsewhere", 1), 3));
        Assert.Null(OutlineSections.Range(roots, Item("Past the end", 7), 3));
    }

    [Fact]
    public void Equal_looking_entries_are_told_apart()
    {
        var first = Item("Same", 1);
        var second = Item("Same", 1);
        var roots = new[] { first, Item("Mid", 3), second, Item("End", 5) };
        Assert.Equal((1, 3), OutlineSections.Range(roots, first, 6));
        Assert.Equal((1, 5), OutlineSections.Range(roots, second, 6)); // "End" is the first later page after it
    }
}
