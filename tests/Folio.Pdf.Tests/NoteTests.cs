using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Writing;

namespace Folio.PdfTests;

public sealed class NoteTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PdfiumEngine _engine = new();
    private readonly PdfiumNoteWriter _writer = new();

    public void Dispose() => _dir.Dispose();

    private static readonly DateTimeOffset When = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private string WithNotes(out PdfNote highlight, out PdfNote comment)
    {
        var source = MiniPdf.Write(_dir.File("plain.pdf"), "First page", "Second page");
        highlight = new PdfNote(NoteKind.Highlight, [new PageRect(70, 90, 120, 14), new PageRect(70, 106, 80, 14)],
            "Remember this — ünïcode ✓", "Reader", When, PdfNote.Green);
        comment = new PdfNote(NoteKind.Comment, [new PageRect(560, 30, PdfNote.CommentSize, PdfNote.CommentSize)],
            "A page note", "Reader", When);
        var output = _dir.File("noted.pdf");
        _writer.Write(source, new Dictionary<int, IReadOnlyList<PdfNote>> { [1] = [highlight, comment] }, output);
        return output;
    }

    [Fact]
    public void Notes_round_trip_as_annotations()
    {
        var path = WithNotes(out var highlight, out var comment);
        using var doc = _engine.Open(path);
        Assert.Empty(doc.GetNotes(0));
        var notes = doc.GetNotes(1);
        Assert.Equal(2, notes.Count);

        var h = notes.Single(n => n.Kind == NoteKind.Highlight);
        Assert.Equal(highlight.Text, h.Text);
        Assert.Equal("Reader", h.Author);
        Assert.Equal(When, h.Modified);
        Assert.Equal(PdfNote.Green, h.Color);
        Assert.Equal(2, h.Rects.Count);
        Assert.Equal(70, h.Rects[0].X, 0.5);
        Assert.Equal(90, h.Rects[0].Y, 0.5);
        Assert.Equal(120, h.Rects[0].Width, 0.5);
        Assert.Equal(14, h.Rects[0].Height, 0.5);

        var c = notes.Single(n => n.Kind == NoteKind.Comment);
        Assert.Equal(comment.Text, c.Text);
        Assert.Equal(560, c.Rects[0].X, 0.5);
        Assert.Equal(30, c.Rects[0].Y, 0.5);
    }

    [Fact]
    public void Writing_a_page_again_replaces_its_notes_only()
    {
        var path = WithNotes(out var highlight, out _);
        var again = _dir.File("again.pdf");
        _writer.Write(path, new Dictionary<int, IReadOnlyList<PdfNote>> { [1] = [highlight with { Text = "Edited" }] }, again);
        using var doc = _engine.Open(again);
        Assert.Equal(["Edited"], doc.GetNotes(1).Select(n => n.Text));

        var cleared = _dir.File("cleared.pdf");
        _writer.Write(again, new Dictionary<int, IReadOnlyList<PdfNote>> { [1] = [] }, cleared);
        using var empty = _engine.Open(cleared);
        Assert.Empty(empty.GetNotes(1));
    }

    [Fact]
    public void Notes_travel_with_their_page_when_pages_are_reordered_and_saved()
    {
        var path = WithNotes(out _, out _);
        var saved = _dir.File("reordered.pdf");
        new PdfSharpWriter().Write(path, [new PlannedPage(1, 0), new PlannedPage(0, 0)], saved);
        using var doc = _engine.Open(saved);
        Assert.Equal(2, doc.GetNotes(0).Count);
        Assert.Empty(doc.GetNotes(1));
    }

    [Fact]
    public void Renders_leave_notes_for_Folio_to_draw()
    {
        var path = WithNotes(out _, out _);
        using var doc = _engine.Open(path);
        var page = doc.Render(1, 612, 792);
        // Inside the green highlight, away from any text: still white paper.
        var x = 180;
        var y = 100;
        var i = y * page.Stride + x * 4;
        Assert.Equal([255, 255, 255], page.Pixels[i..(i + 3)]);
    }

    [Theory]
    [InlineData("D:20260304050607Z", 2026, 3, 4, 5, 6, 7, 0)]
    [InlineData("D:20260304050607+02'00'", 2026, 3, 4, 5, 6, 7, 2)]
    [InlineData("D:20260304050607-05'30", 2026, 3, 4, 5, 6, 7, -5.5)]
    [InlineData("D:20260304", 2026, 3, 4, 0, 0, 0, 0)]
    public void Pdf_dates_parse(string text, int y, int mo, int d, int h, int mi, int s, double zone)
    {
        Assert.Equal(new DateTimeOffset(y, mo, d, h, mi, s, TimeSpan.FromHours(zone)), PdfNote.ParsePdfDate(text));
    }

    [Fact]
    public void Bad_dates_are_null() => Assert.Null(PdfNote.ParsePdfDate("yesterday"));
}
