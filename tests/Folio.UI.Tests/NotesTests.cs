using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.Documents;
using Folio.Pdf.Pdfium;
using Folio.PdfTests;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

/// <summary>Highlights and notes: making them, editing them, and keeping them in the PDF.</summary>
public sealed class NotesTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public NotesTests()
    {
        _vm = new MainWindowViewModel(FolioServices.CreateDefault(), _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private async Task Settle(Func<bool>? done = null, int minimum = 5)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            if (i >= minimum && (done is null || done())) return;
            await Task.Delay(10);
        }
        Assert.Fail("Timed out waiting for the UI.");
    }

    private async Task<DocumentViewModel> OpenAsync(string path)
    {
        await _vm.OpenFilesAsync([path]);
        await Settle();
        return _vm.ActiveDocument!;
    }

    private static (double X, double Y) At(DocumentViewModel d, int position, int index)
    {
        var box = d.LayoutFor(position).Boxes[index];
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    private static void Select(DocumentViewModel d, int position, int from, int to)
    {
        var (x0, y0) = At(d, position, from);
        var (x1, y1) = At(d, position, to);
        d.BeginTextSelection(position, x0, y0, add: false, extend: false);
        d.ExtendTextSelection(position, x1, y1);
    }

    [AvaloniaFact]
    public async Task Highlighting_a_selection_makes_a_note_that_saves_into_the_pdf()
    {
        var path = MiniPdf.Write(_dir.File("doc.pdf"), "Alpha beta gamma", "Second page");
        var d = await OpenAsync(path);
        Assert.False(d.HasNotes);

        _vm.HighlightCommand.Execute(null);                 // nothing selected: just a hint
        Assert.False(d.HasNotes);
        Assert.Contains("Select some text", _vm.StatusMessage);

        Select(d, 0, 6, 9);                                 // "beta"
        _vm.HighlightCommand.Execute(null);
        await Settle();
        var note = Assert.Single(d.Notes);
        Assert.Equal(NoteKind.Highlight, note.Kind);
        Assert.Equal("beta", note.Quote);
        Assert.True(d.IsModified);
        Assert.NotEmpty(d.Pages[0].NoteMarks);

        note.Text = "Remember this";
        note.SetColorCommand.Execute(PdfNote.Colors[1]);

        d.GoToPage(1);
        await Settle();
        _vm.AddNoteCommand.Execute(null);                   // no selection: a note on the page
        await Settle();
        Assert.True(_vm.IsNotesPanel);
        Assert.Equal(2, d.Notes.Count);
        var pageNote = d.Notes[1];
        Assert.Equal(NoteKind.Comment, pageNote.Kind);
        Assert.Same(pageNote, d.ActiveNote);
        pageNote.Text = "Page two thought";

        await _vm.SaveCommand.ExecuteAsync(null);
        await Settle();
        Assert.False(d.IsModified);

        using (var saved = new PdfiumEngine().Open(path))
        {
            var first = Assert.Single(saved.GetNotes(0));
            Assert.Equal(NoteKind.Highlight, first.Kind);
            Assert.Equal("Remember this", first.Text);
            Assert.Equal(PdfNote.Colors[1], first.Color);
            Assert.Equal("Page two thought", Assert.Single(saved.GetNotes(1)).Text);
            Assert.Equal(2, saved.PageCount);
        }

        // Opened again, the notes come back.
        var copy = _dir.File("copy.pdf");
        File.Copy(path, copy);
        var again = await OpenAsync(copy);
        await Settle(() => again.Notes.Count == 2);
        Assert.Equal(["Remember this", "Page two thought"], again.Notes.Select(n => n.Text));
        Assert.Contains("Remember this", again.NotesAsMarkdown());
    }

    [AvaloniaFact]
    public async Task Notes_follow_their_pages_through_edits_and_can_be_deleted()
    {
        var path = MiniPdf.Write(_dir.File("doc.pdf"), "Alpha beta gamma", "Second page");
        var d = await OpenAsync(path);
        Select(d, 0, 0, 4);                                 // "Alpha"
        _vm.HighlightCommand.Execute(null);
        d.GoToPage(1);
        await Settle();
        _vm.AddNoteCommand.Execute(null);
        await Settle();
        Assert.Equal(2, d.Notes.Count);

        // Clicking the page note finds it.
        var comment = d.Notes[1];
        var r = comment.Rects[0];
        Assert.Same(comment, d.NoteAt(1, r.X + r.Width / 2, r.Y + r.Height / 2));

        comment.DeleteCommand.Execute(null);
        Assert.Single(d.Notes);

        // A content edit writes the notes into the working copy first, so they survive it.
        d.GoToPage(0);
        await _vm.InsertBlankPageCommand.ExecuteAsync(null);
        await Settle(() => d.Pages.Count == 3);
        await Settle(() => d.Notes.Count == 1);
        await _vm.SaveCommand.ExecuteAsync(null);
        await Settle();

        using var saved = new PdfiumEngine().Open(path);
        Assert.Equal(3, saved.PageCount);
        var all = Enumerable.Range(0, 3).SelectMany(saved.GetNotes).ToList();
        Assert.Equal(NoteKind.Highlight, Assert.Single(all).Kind);
        Assert.Single(saved.GetNotes(0));
    }

    [AvaloniaFact]
    public async Task The_notes_panel_shows_a_card_per_note()
    {
        var d = await OpenAsync(MiniPdf.Write(_dir.File("doc.pdf"), "Alpha beta gamma"));
        _vm.AddNoteCommand.Execute(null);
        await Settle();
        var list = _window.FindControl<ItemsControl>("NoteList")!;
        Assert.True(list.IsEffectivelyVisible);
        Assert.Equal(1, list.ItemCount);
        _vm.CopyNotesCommand.Execute(null);
        Assert.Contains("Copied 1 note", _vm.StatusMessage);
    }
}
