using Folio.Organize;

namespace Folio.CoreTests;

public sealed class PageRangeParserTests
{
    [Theory]
    [InlineData("1-4, 5-12, 13-", 20, "1-4|5-12|13-20")]
    [InlineData("3", 5, "3")]
    [InlineData("-2", 5, "1-2")]
    [InlineData(" 2 - 3 ; 5 ", 5, "2-3|5")]
    [InlineData("1–3", 5, "1-3")]
    [InlineData("every 2", 5, "1-2|3-4|5")]
    [InlineData("Every 3 pages", 6, "1-3|4-6")]
    public void Parses(string text, int count, string expected) =>
        Assert.Equal(expected, string.Join('|', PageRangeParser.Parse(text, count)));

    [Theory]
    [InlineData("", 5)]
    [InlineData("0", 5)]
    [InlineData("6", 5)]
    [InlineData("4-2", 5)]
    [InlineData("a-b", 5)]
    [InlineData("every 0", 5)]
    [InlineData(",", 5)]
    public void Rejects(string text, int count)
    {
        Assert.Throws<FormatException>(() => PageRangeParser.Parse(text, count));
        Assert.False(PageRangeParser.TryParse(text, count, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Ranges_are_zero_based_inside() =>
        Assert.Equal(new PageRange(4, 11), PageRangeParser.Parse("5-12", 20)[0]);
}

public sealed class PagePlanTests
{
    private static string Order(PagePlan plan) =>
        string.Join(' ', plan.Pages.Select(p => p.QuarterTurns == 0 ? $"{p.SourceIndex}" : $"{p.SourceIndex}r{p.QuarterTurns}"));

    [Fact]
    public void Identity_is_detected()
    {
        Assert.True(PagePlan.Identity(3).IsIdentity(3));
        Assert.False(PagePlan.Identity(3).Rotate([0], 1).IsIdentity(3));
        Assert.True(PagePlan.Identity(3).Rotate([0], 1).Rotate([0], -1).IsIdentity(3));
        Assert.False(PagePlan.Identity(3).Delete([2]).IsIdentity(3));
    }

    [Fact]
    public void Rotation_wraps_both_ways()
    {
        Assert.Equal("0r3 1 2", Order(PagePlan.Identity(3).Rotate([0], -1)));
        Assert.Equal("0 1r2 2", Order(PagePlan.Identity(3).Rotate([1], 6)));
    }

    [Fact]
    public void Delete_and_keep_ignore_out_of_range_positions()
    {
        Assert.Equal("0 2", Order(PagePlan.Identity(3).Delete([1, 9, -1])));
        Assert.Equal("1", Order(PagePlan.Identity(3).Keep([1, 7])));
    }

    [Theory]
    [InlineData(new[] { 2 }, -1, "0 2 1 3 4")]
    [InlineData(new[] { 2, 3 }, -1, "0 2 3 1 4")]
    [InlineData(new[] { 0, 2 }, -1, "0 2 1 3 4")]
    [InlineData(new[] { 0, 1 }, -1, "0 1 2 3 4")]
    [InlineData(new[] { 1, 3 }, 1, "0 2 1 4 3")]
    [InlineData(new[] { 3, 4 }, 1, "0 1 2 3 4")]
    public void Move_shifts_selection_together(int[] positions, int direction, string expected)
    {
        var plan = PagePlan.Identity(5).Move(positions, direction);
        Assert.Equal(expected, Order(plan));
        // The positions the selection lands on are exactly where its pages ended up.
        var moved = PagePlan.MovedPositions(5, positions, direction);
        Assert.Equal(positions.OrderBy(p => p), moved.Select(i => plan.Pages[i].SourceIndex));
    }
}
