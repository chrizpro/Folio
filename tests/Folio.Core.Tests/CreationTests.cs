using Folio.Creation;
using Folio.Documents;

namespace Folio.CoreTests;

public sealed class TextMarkupTests
{
    private static IReadOnlyList<MarkupBlock> Md(string text) => TextMarkup.Parse(text, TextFormat.Markdown);

    [Fact]
    public void Headings_lists_quotes_rules_and_code()
    {
        var blocks = Md("# Title\n## Sub\n#### Deep\n- one\n* two\n3. three\n> said\n---\n```\n  code here\n```\ntext");
        Assert.Equal(
        [
            new MarkupBlock(MarkupKind.Heading1, "Title"),
            new MarkupBlock(MarkupKind.Heading2, "Sub"),
            new MarkupBlock(MarkupKind.Heading3, "Deep"),
            new MarkupBlock(MarkupKind.Bullet, "one", "•"),
            new MarkupBlock(MarkupKind.Bullet, "two", "•"),
            new MarkupBlock(MarkupKind.Numbered, "three", "3."),
            new MarkupBlock(MarkupKind.Quote, "said"),
            new MarkupBlock(MarkupKind.Rule, ""),
            new MarkupBlock(MarkupKind.Code, "  code here"),
            new MarkupBlock(MarkupKind.Paragraph, "text"),
        ], blocks);
    }

    [Fact]
    public void Paragraph_lines_join_and_blank_lines_collapse()
    {
        var blocks = Md("first line\nsecond line\n\n\n\nnext para\n\n");
        Assert.Equal(
        [
            new MarkupBlock(MarkupKind.Paragraph, "first line second line"),
            new MarkupBlock(MarkupKind.Spacer, ""),
            new MarkupBlock(MarkupKind.Paragraph, "next para"),
        ], blocks);
    }

    [Theory]
    [InlineData("**bold** and *it* and `code`", "bold and it and code")]
    [InlineData("see [the docs](https://example.com)", "see the docs")]
    [InlineData("file_name_here stays", "file_name_here stays")]
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]
    public void Inline_markup_is_removed(string input, string expected) => Assert.Equal(expected, TextMarkup.Inline(input));

    [Fact]
    public void Plain_text_keeps_every_line_and_markdown_characters()
    {
        var blocks = TextMarkup.Parse("# not heading\r\n- not bullet\n\nend", TextFormat.Plain);
        Assert.Equal(
        [
            new MarkupBlock(MarkupKind.Paragraph, "# not heading"),
            new MarkupBlock(MarkupKind.Paragraph, "- not bullet"),
            new MarkupBlock(MarkupKind.Spacer, ""),
            new MarkupBlock(MarkupKind.Paragraph, "end"),
        ], blocks);
    }
}

public sealed class PageSetupTests
{
    [Fact]
    public void Orientation_picks_the_page_size()
    {
        Assert.Equal(new PageSize(612, 792), new PageSetup(PaperFormat.Letter).Size);
        Assert.Equal(new PageSize(842, 595), new PageSetup(PaperFormat.A4, PageOrientation.Landscape).Size);
        var auto = new PageSetup(PaperFormat.Letter, PageOrientation.Auto);
        Assert.Equal(new PageSize(612, 792), auto.Size);
        Assert.Equal(new PageSize(792, 612), auto.SizeFor(400, 300));
        Assert.Equal(new PageSize(612, 792), auto.SizeFor(300, 400));
        Assert.Equal(new PageSize(612, 792), new PageSetup(PaperFormat.Letter).SizeFor(400, 300));
    }

    [Fact]
    public void Page_number_format()
    {
        Assert.Equal("Page 2 of 9", new PageNumberStamp().TextFor(2, 9));
        Assert.Equal("2 / 9", new PageNumberStamp("{n} / {N}").TextFor(2, 9));
    }

    [Fact]
    public void Unrotated_undoes_rotated()
    {
        var size = new PageSize(600, 800);
        var r = new PageRect(10, 20, 30, 40);
        for (var q = 0; q < 4; q++)
            Assert.Equal(r, r.Rotated(size, q).Unrotated(size.Rotated(q), q));
    }
}

public sealed class PageTiltTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(360, false)]
    [InlineData(-360, false)]
    [InlineData(90, true)]
    [InlineData(45, true)]
    [InlineData(-15, true)]
    public void Tilt_is_anything_short_of_whole_turns(double degrees, bool tilted) =>
        Assert.Equal(tilted, PageTilt.IsTilt(degrees));

    [Theory]
    [InlineData(90, 1)]
    [InlineData(-90, 3)]
    [InlineData(180, 2)]
    [InlineData(270, 3)]
    [InlineData(360, 0)]
    public void Quarter_turns_are_recognised(double degrees, int turns)
    {
        Assert.True(PageTilt.IsQuarterTurns(degrees, out var q));
        Assert.Equal(turns, q);
    }

    [Fact]
    public void Odd_angles_are_not_quarter_turns() => Assert.False(PageTilt.IsQuarterTurns(30, out _));

    [Fact]
    public void Fit_scale_never_grows_and_shrinks_for_odd_angles()
    {
        Assert.Equal(1, PageTilt.FitScale(612, 792, 0, 612, 792), 6);
        Assert.Equal(1, PageTilt.FitScale(612, 792, 180, 612, 792), 6);
        var s = PageTilt.FitScale(612, 792, 45, 612, 792);
        Assert.InRange(s, 0.4, 0.7);
        // A quarter-turned page on a page of the turned size fits exactly.
        Assert.Equal(1, PageTilt.FitScale(612, 792, 90, 792, 612), 6);
    }
}

public sealed class TypedZoomAndAngleTests
{
    [Theory]
    [InlineData("100", 1.0)]
    [InlineData("33%", 0.33)]
    [InlineData("2x", 2.0)]
    [InlineData("1", 0.1)]
    public void Zoom_parses(string text, double zoom)
    {
        Assert.True(Folio.Viewing.ZoomMath.TryParse(text, out var z));
        Assert.Equal(zoom, z, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-50")]
    public void Zoom_rejects(string text) => Assert.False(Folio.Viewing.ZoomMath.TryParse(text, out _));

    [Theory]
    [InlineData("45", 45)]
    [InlineData("-15°", -15)]
    [InlineData("360", 360)]
    public void Angle_parses(string text, double degrees)
    {
        Assert.True(Folio.Viewing.ZoomMath.TryParseAngle(text, out var d));
        Assert.Equal(degrees, d);
    }

    [Theory]
    [InlineData("361")]
    [InlineData("x")]
    public void Angle_rejects(string text) => Assert.False(Folio.Viewing.ZoomMath.TryParseAngle(text, out _));
}
