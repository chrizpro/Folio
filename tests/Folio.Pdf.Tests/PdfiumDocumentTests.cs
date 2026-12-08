using Folio.Documents;
using Folio.Pdf.Pdfium;

namespace Folio.PdfTests;

public sealed class PdfiumDocumentTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _dir.Dispose();

    private string ThreePages() => MiniPdf.Write(_dir.File("three.pdf"),
        [new("Alpha page"), new("Beta page", 792, 612), new("Gamma page")],
        title: "Quarterly (draft)", author: "Folio tests",
        outline: [("Intro", 0), ("Wide chart", 1), ("End", 2)]);

    [Fact]
    public void Opens_pages_with_their_sizes()
    {
        using var doc = _engine.Open(ThreePages());
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(new PageSize(612, 792), doc.GetPageSize(0));
        Assert.Equal(new PageSize(792, 612), doc.GetPageSize(1));
        Assert.True(doc.FileSize > 0);
    }

    [Fact]
    public void Reads_info_and_formats_the_date()
    {
        using var doc = _engine.Open(ThreePages());
        var info = doc.GetInfo();
        Assert.Equal("Quarterly (draft)", info.Title);
        Assert.Equal("Folio tests", info.Author);
        Assert.Equal("2026-12-06 14:30", info.CreationDate);
        Assert.Equal("", info.Subject);
    }

    [Fact]
    public void Reads_the_outline_with_page_targets()
    {
        using var doc = _engine.Open(ThreePages());
        var outline = doc.GetOutline();
        Assert.Equal(["Intro", "Wide chart", "End"], outline.Select(o => o.Title));
        Assert.Equal([0, 1, 2], outline.Select(o => o.PageIndex));
    }

    [Fact]
    public void Renders_text_as_dark_pixels_on_white()
    {
        using var doc = _engine.Open(ThreePages());
        var page = doc.Render(0, 306, 396);
        Assert.Equal(306 * 4, page.Stride);
        var dark = 0;
        for (var i = 0; i < page.Pixels.Length; i += 4)
            if (page.Pixels[i] < 100 && page.Pixels[i + 1] < 100 && page.Pixels[i + 2] < 100) dark++;
        Assert.InRange(dark, 50, 306 * 396 / 10);
        // Bottom-right corner is blank paper.
        var corner = page.Pixels.Length - 4;
        Assert.Equal([255, 255, 255, 255], page.Pixels[corner..(corner + 4)]);
    }

    [Fact]
    public void Rendering_turned_puts_text_on_the_turned_side()
    {
        using var doc = _engine.Open(ThreePages());
        // Text sits near the top of an upright page; a quarter turn clockwise moves it to the right edge.
        var page = doc.Render(0, 396, 306, quarterTurns: 1);
        int DarkInColumns(int from, int to)
        {
            var n = 0;
            for (var y = 0; y < page.Height; y++)
            for (var x = from; x < to; x++)
                if (page.Pixels[y * page.Stride + x * 4] < 100) n++;
            return n;
        }
        Assert.True(DarkInColumns(page.Width / 2, page.Width) > 10 * Math.Max(1, DarkInColumns(0, page.Width / 2)));
    }

    [Fact]
    public void Search_finds_text_with_snippets_and_rects_in_top_left_space()
    {
        using var doc = _engine.Open(ThreePages());
        var hits = doc.Search("page", matchCase: false);
        Assert.Equal([0, 1, 2], hits.Select(h => h.PageIndex));
        var gamma = Assert.Single(doc.Search("gamma", matchCase: false));
        Assert.Equal(2, gamma.PageIndex);
        Assert.Contains("Gamma", gamma.Snippet);
        var rect = Assert.Single(gamma.Rects);
        // Baseline at 100pt from the top, 24pt text: the match sits roughly 80–105pt down, starting at x=72.
        Assert.InRange(rect.X, 70, 75);
        Assert.InRange(rect.Y, 70, 100);
        Assert.InRange(rect.Height, 10, 30);
    }

    [Fact]
    public void Search_can_match_case()
    {
        using var doc = _engine.Open(ThreePages());
        Assert.Empty(doc.Search("GAMMA", matchCase: true));
        Assert.Single(doc.Search("Gamma", matchCase: true));
    }

    [Fact]
    public void Missing_and_damaged_files_fail_with_a_reason()
    {
        var missing = Assert.Throws<PdfOpenException>(() => _engine.Open(_dir.File("nope.pdf")));
        Assert.Equal(PdfOpenError.NotFound, missing.Error);

        var junk = _dir.File("junk.pdf");
        File.WriteAllText(junk, "this is not a pdf");
        var bad = Assert.Throws<PdfOpenException>(() => _engine.Open(junk));
        Assert.Equal(PdfOpenError.BadFormat, bad.Error);
    }

    [Fact]
    public void The_file_is_not_locked_while_open()
    {
        var path = ThreePages();
        using var doc = _engine.Open(path);
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.Equal(3, doc.PageCount);
        Assert.NotNull(doc.Render(1, 100, 80));
    }

    [Theory]
    [InlineData("D:20261206143000-05'00'", "2026-12-06 14:30")]
    [InlineData("D:20261206", "2026-12-06")]
    [InlineData("yesterday", "yesterday")]
    [InlineData("", "")]
    public void Formats_pdf_dates(string raw, string expected) =>
        Assert.Equal(expected, PdfiumDocument.FormatPdfDate(raw));
}

public sealed class PageTextTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Page_text_comes_back_per_page()
    {
        using var doc = new Folio.Pdf.Pdfium.PdfiumEngine().Open(MiniPdf.Write(_dir.File("t.pdf"), "First page words", "Second"));
        Assert.Equal("First page words", doc.GetPageText(0));
        Assert.Equal("Second", doc.GetPageText(1));
    }
}

public sealed class TextLayoutTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Characters_come_with_boxes_where_they_are_drawn()
    {
        using var doc = new Folio.Pdf.Pdfium.PdfiumEngine().Open(MiniPdf.Write(_dir.File("t.pdf"), "Hello there"));
        var layout = doc.GetTextLayout(0);
        Assert.Equal("Hello there", layout.Text);
        // MiniPdf draws 24pt text with its baseline 100pt below the top, from x = 72.
        var h = layout.Boxes[0];
        Assert.InRange(h.X, 70, 76);
        Assert.InRange(h.Y, 75, 100);
        Assert.Equal(0, layout.CharAt(h.X + 1, h.Y + 1, nearest: false));
        var line = Assert.Single(layout.RectsFor(0, layout.Length));
        Assert.True(line.Width > 100);
    }
}
