using Folio.Creation;
using Folio.Documents;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Writing;

namespace Folio.PdfTests;

public sealed class CreationTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PdfiumEngine _engine = new();
    private readonly PdfSharpComposer _composer = new();

    public void Dispose() => _dir.Dispose();

    private static PageSetup Setup(PaperFormat paper, PageOrientation orientation = PageOrientation.Portrait) => new(paper, orientation);

    [Fact]
    public void Blank_pages_get_their_sizes_and_properties()
    {
        var output = _dir.File("blank.pdf");
        _composer.Compose(
            [new BlankPageSource(Setup(PaperFormat.A4).Size), new BlankPageSource(Setup(PaperFormat.Letter, PageOrientation.Landscape).Size)],
            output,
            new ComposeOptions(DocumentInfo.Empty with { Title = "Fresh", Author = "Me" }));

        using var doc = _engine.Open(output);
        Assert.Equal(2, doc.PageCount);
        Assert.Equal(new PageSize(595, 842), doc.GetPageSize(0));
        Assert.Equal(new PageSize(792, 612), doc.GetPageSize(1));
        Assert.Equal("Fresh", doc.GetInfo().Title);
        Assert.Equal("Me", doc.GetInfo().Author);
        Assert.Null(TestAssets.InkBounds(doc, 0, TestAssets.NotWhite));
    }

    [Fact]
    public void Pictures_fit_inside_the_margins_and_auto_orientation_follows_them()
    {
        var wide = TestAssets.Png(_dir.File("wide.png"), 300, 100);
        var tall = TestAssets.Png(_dir.File("tall.png"), 100, 300, 30, 90, 200);
        var setup = new PageSetup(PaperFormat.Letter, PageOrientation.Auto, Margin: 36);
        var output = _dir.File("pictures.pdf");
        _composer.Compose([new ImagePageSource(wide, setup), new ImagePageSource(tall, setup)], output);

        using var doc = _engine.Open(output);
        Assert.Equal(new PageSize(792, 612), doc.GetPageSize(0));
        Assert.Equal(new PageSize(612, 792), doc.GetPageSize(1));

        var ink = TestAssets.InkBounds(doc, 0, TestAssets.NotWhite)!.Value;
        // A 3:1 picture fills the width between the margins and is centred vertically.
        Assert.InRange(ink.X, 34, 39);
        Assert.InRange(ink.Width, 716, 723);
        Assert.InRange(ink.Height, 236, 244);
        Assert.InRange(ink.Y + ink.Height / 2, 300, 312);
    }

    [Fact]
    public void Markdown_flows_onto_pages_without_its_punctuation()
    {
        var text = "# Field report\n\nIntro with **bold** and `code`.\n\n## Findings\n\n- First point\n- Second point\n\n1. Step one\n\n" +
                   "> A quote\n\n```\nvar x = 1;\n```\n\n---\n\n" +
                   string.Join("\n\n", Enumerable.Range(1, 120).Select(i => $"Paragraph {i} " + string.Concat(Enumerable.Repeat("lorem ipsum dolor ", 8)))) +
                   "\n\nThe very last line.";
        var output = _dir.File("report.pdf");
        var pages = _composer.CreateFromText(text, TextFormat.Markdown, PageSetup.Default, output);

        using var doc = _engine.Open(output);
        Assert.Equal(pages, doc.PageCount);
        Assert.True(pages > 3);
        Assert.Contains(doc.Search("Field report", true), h => h.PageIndex == 0);
        Assert.Contains(doc.Search("Intro with bold and code.", true), h => h.PageIndex == 0);
        Assert.Contains(doc.Search("var x = 1;", true), h => h.PageIndex == 0);
        Assert.Contains(doc.Search("The very last line.", true), h => h.PageIndex == pages - 1);
        Assert.Empty(doc.Search("**", true));
        Assert.Empty(doc.Search("# Field", true));

        // Text stays inside the margins on every page.
        for (var i = 0; i < pages; i++)
        {
            var ink = TestAssets.InkBounds(doc, i, TestAssets.Dark)!.Value;
            Assert.InRange(ink.X, 50, 80);
            Assert.InRange(ink.X + ink.Width, 0, 612 - 50);
            Assert.InRange(ink.Y + ink.Height, 0, 792 - 50);
        }
    }

    [Fact]
    public void Plain_text_keeps_every_line()
    {
        var output = _dir.File("notes.pdf");
        _composer.CreateFromText("line one\nline two\n\n    indented # not a heading", TextFormat.Plain, PageSetup.Default, output);
        using var doc = _engine.Open(output);
        Assert.Single(doc.Search("line one", true));
        Assert.Single(doc.Search("line two", true));
        Assert.Single(doc.Search("# not a heading", true));
    }

    [Fact]
    public void Empty_text_still_makes_one_page()
    {
        var output = _dir.File("empty.pdf");
        Assert.Equal(1, _composer.CreateFromText("", TextFormat.Markdown, PageSetup.Default, output));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Page_numbers_sit_upright_at_the_bottom_of_turned_pages(int quarterTurns)
    {
        var source = MiniPdf.Write(_dir.File("src.pdf"), "");
        var output = _dir.File("numbered.pdf");
        _composer.Compose([new PdfPageSource(source, 0, quarterTurns)], output,
            new ComposeOptions(PageNumbers: new PageNumberStamp()));

        using var doc = _engine.Open(output);
        var size = doc.GetPageSize(0);
        var ink = TestAssets.InkBounds(doc, 0, TestAssets.Dark)!.Value;
        Assert.True(ink.Y > size.Height * 0.9, $"number at y={ink.Y} on a page {size.Height} tall");
        Assert.InRange(ink.X + ink.Width / 2, size.Width / 2 - 6, size.Width / 2 + 6);
        Assert.True(ink.Width > ink.Height * 3, "the number reads across the page, not down it");
        Assert.Single(doc.Search("Page 1 of 1", true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Watermark_crosses_the_middle_of_the_page(int quarterTurns)
    {
        var source = MiniPdf.Write(_dir.File("src.pdf"), "");
        var output = _dir.File("draft.pdf");
        _composer.Compose([new PdfPageSource(source, 0, quarterTurns)], output,
            new ComposeOptions(Watermark: new WatermarkStamp("DRAFT")));

        using var doc = _engine.Open(output);
        var size = doc.GetPageSize(0);
        var ink = TestAssets.InkBounds(doc, 0, TestAssets.NotWhite)!.Value;
        Assert.InRange(ink.X + ink.Width / 2, size.Width / 2 - 16, size.Width / 2 + 16);
        Assert.InRange(ink.Y + ink.Height / 2, size.Height / 2 - 16, size.Height / 2 + 16);
        Assert.True(ink.Width > size.Width * 0.5 && ink.Height > size.Height * 0.4, "diagonal across the page");
        Assert.Single(doc.Search("DRAFT", true));
    }

    [Fact]
    public void Mixed_sources_keep_the_first_documents_properties()
    {
        var a = MiniPdf.Write(_dir.File("a.pdf"), "Alpha");
        var picture = TestAssets.Png(_dir.File("p.png"), 40, 40);
        var output = _dir.File("mixed.pdf");
        _composer.Compose([new PdfPageSource(a, 0), new BlankPageSource(new PageSize(612, 792)), new ImagePageSource(picture, PageSetup.Default)], output);
        using var doc = _engine.Open(output);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal("Test document", doc.GetInfo().Title);
    }

    [Fact]
    public void Unreadable_picture_is_reported()
    {
        var bad = _dir.File("bad.png");
        File.WriteAllText(bad, "not a picture");
        var e = Assert.Throws<Folio.Organize.PdfWriteException>(() =>
            _composer.Compose([new ImagePageSource(bad, PageSetup.Default)], _dir.File("x.pdf")));
        Assert.Contains("bad.png", e.Message);
    }

    [Fact]
    public void A_half_turn_tilt_puts_the_top_left_text_bottom_right()
    {
        var source = MiniPdf.Write(_dir.File("src.pdf"), "Hello");
        var output = _dir.File("tilt.pdf");
        _composer.Compose([new PdfPageSource(source, 0, 0, 180)], output);
        using var doc = _engine.Open(output);
        Assert.Equal(new PageSize(612, 792), doc.GetPageSize(0));
        var ink = TestAssets.InkBounds(doc, 0, TestAssets.Dark)!.Value;
        Assert.True(ink.Y > 792 / 2.0, $"text at y={ink.Y}");
        Assert.True(ink.X > 612 / 2.0, $"text at x={ink.X}");
    }

    [Fact]
    public void A_tilt_on_a_turned_page_keeps_the_turned_size_and_adds_to_the_turn()
    {
        var source = MiniPdf.Write(_dir.File("src.pdf"), "Hello");
        var turned = _dir.File("turned.pdf");
        _composer.Compose([new PdfPageSource(source, 0, 1)], turned);
        PageRect before;
        using (var t = _engine.Open(turned))
        {
            before = TestAssets.InkBounds(t, 0, TestAssets.Dark)!.Value;
            Assert.True(before.X > 792 / 2.0, "a quarter turn puts the top-left text top-right");
        }

        // The page (already /Rotate 90) tilted another half turn: the text ends up bottom-left of a landscape page.
        var output = _dir.File("tilt.pdf");
        _composer.Compose([new PdfPageSource(turned, 0, 0, 180)], output);
        using var doc = _engine.Open(output);
        Assert.Equal(new PageSize(792, 612), doc.GetPageSize(0));
        var ink = TestAssets.InkBounds(doc, 0, TestAssets.Dark)!.Value;
        Assert.True(ink.X < 792 / 2.0, $"text at x={ink.X}");
        Assert.True(ink.Y > 612 / 2.0, $"text at y={ink.Y}");
        Assert.True(ink.Height > ink.Width, "the text still runs down the page");
        Assert.InRange(ink.Height, before.Height - 3, before.Height + 3);
        Assert.InRange(ink.Width, before.Width - 3, before.Width + 3);
    }

    [Fact]
    public void An_odd_angle_shrinks_the_page_to_fit_and_keeps_its_size()
    {
        var source = MiniPdf.Write(_dir.File("src.pdf"), "Hello");
        var output = _dir.File("tilt.pdf");
        _composer.Compose([new PdfPageSource(source, 0, 0, 30)], output);
        using var doc = _engine.Open(output);
        Assert.Equal(new PageSize(612, 792), doc.GetPageSize(0));
        var ink = TestAssets.InkBounds(doc, 0, TestAssets.Dark)!.Value;
        // The page shrinks to fit, so its text is smaller and slanted: about as tall as it is wide.
        Assert.True(ink.Height > ink.Width * 0.5, $"ink {ink}");
        Assert.InRange(ink.X, 0, 612);
    }
}
