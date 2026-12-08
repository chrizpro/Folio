using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Writing;

namespace Folio.PdfTests;

public sealed class PdfSharpWriterTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PdfiumEngine _engine = new();
    private readonly PdfSharpWriter _writer = new();

    public void Dispose() => _dir.Dispose();

    private static string FirstWord(IPdfDocument doc, int page, params string[] candidates) =>
        candidates.Single(c => doc.Search(c, matchCase: true).Any(h => h.PageIndex == page));

    [Fact]
    public void Write_applies_order_rotation_and_deletion()
    {
        var source = MiniPdf.Write(_dir.File("src.pdf"), "One", "Two", "Three", "Four");
        var plan = PagePlan.Identity(4).Delete([1]).Rotate([0], 1).Move([2], -1);
        // Delete Two → [One, Three, Four]; turn One; move Four up → [One↻, Four, Three].
        var output = _dir.File("out.pdf");
        _writer.Write(source, plan.Pages, output);

        using var doc = _engine.Open(output);
        Assert.Equal(3, doc.PageCount);
        string[] words = ["One", "Two", "Three", "Four"];
        Assert.Equal(["One", "Four", "Three"], Enumerable.Range(0, 3).Select(i => FirstWord(doc, i, words)));
        Assert.Equal(new PageSize(792, 612), doc.GetPageSize(0));
        Assert.Equal(new PageSize(612, 792), doc.GetPageSize(1));
        Assert.Equal("Test document", doc.GetInfo().Title);
    }

    [Fact]
    public void Write_can_overwrite_its_own_source()
    {
        var source = MiniPdf.Write(_dir.File("same.pdf"), "One", "Two", "Three");
        _writer.Write(source, PagePlan.Identity(3).Keep([2]).Pages, source);
        using var doc = _engine.Open(source);
        Assert.Equal(1, doc.PageCount);
        Assert.Single(doc.Search("Three", true));
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.tmp"));
    }

    [Fact]
    public void Merge_appends_files_in_order()
    {
        var a = MiniPdf.Write(_dir.File("a.pdf"), "Apple", "Avocado");
        var b = MiniPdf.Write(_dir.File("b.pdf"), "Banana");
        var output = _dir.File("merged.pdf");
        _writer.Merge([b, a], output);
        using var doc = _engine.Open(output);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(0, Assert.Single(doc.Search("Banana", true)).PageIndex);
        Assert.Equal(2, Assert.Single(doc.Search("Avocado", true)).PageIndex);
    }

    [Fact]
    public void Split_writes_one_file_per_range()
    {
        var source = MiniPdf.Write(_dir.File("report.pdf"), "P1", "P2", "P3", "P4", "P5");
        var outDir = Path.Combine(_dir.Path, "parts");
        var files = _writer.Split(source, PageRangeParser.Parse("1-2, 3, 4-", 5), outDir);
        Assert.Equal(3, files.Count);
        Assert.Equal("report (pages 1-2).pdf", Path.GetFileName(files[0]));
        Assert.Equal("report (pages 3).pdf", Path.GetFileName(files[1]));
        Assert.Equal([2, 1, 2], files.Select(f =>
        {
            using var d = _engine.Open(f);
            return d.PageCount;
        }));
    }

    [Fact]
    public void Split_never_overwrites_an_existing_file()
    {
        var source = MiniPdf.Write(_dir.File("r.pdf"), "P1", "P2");
        var first = _writer.Split(source, [new PageRange(0, 0)], _dir.Path);
        var second = _writer.Split(source, [new PageRange(0, 0)], _dir.Path);
        Assert.NotEqual(first[0], second[0]);
        Assert.True(File.Exists(first[0]) && File.Exists(second[0]));
    }

    [Fact]
    public void Unreadable_sources_fail_with_a_message()
    {
        var junk = _dir.File("junk.pdf");
        File.WriteAllText(junk, "nope");
        var e = Assert.Throws<PdfWriteException>(() => _writer.Write(junk, [new PlannedPage(0)], _dir.File("x.pdf")));
        Assert.Contains("junk.pdf", e.Message);
        Assert.False(File.Exists(_dir.File("x.pdf")));
    }
}
