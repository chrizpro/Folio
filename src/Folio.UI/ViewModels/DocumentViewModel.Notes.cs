using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Documents;

namespace Folio.ViewModels;

/// <summary>
/// Notes: highlights and page comments, stored in the PDF as standard annotations. They're edited here in memory;
/// <see cref="PendingNotes"/> lists the changed pages, which are written into the working copy before any save or
/// page edit (<see cref="AdoptNotesCopy"/>).
/// </summary>
public sealed partial class DocumentViewModel
{
    private readonly HashSet<int> _dirtyNotePages = [];
    private bool _notesInWorkingCopy;
    private int _notesLoad;

    /// <summary>Every note in the document, in page order.</summary>
    public ObservableCollection<NoteViewModel> Notes { get; } = [];

    [ObservableProperty] private NoteViewModel? _activeNote;

    /// <summary>The colour new notes get (the last one picked).</summary>
    public string NoteColor { get; set; } = PdfNote.Yellow;

    public bool HasNotes => Notes.Count > 0;

    /// <summary>Notes changed since they were last written into the working copy.</summary>
    public bool HasNoteChanges => _dirtyNotePages.Count > 0;

    public int PositionOfSourcePage(int sourceIndex) => PositionOfSource(sourceIndex);

    private async Task LoadNotesAsync()
    {
        var load = ++_notesLoad;
        var pdf = _pdf;
        Notes.Clear();
        ActiveNote = null;
        _dirtyNotePages.Clear();
        OnPropertyChanged(nameof(HasNotes));
        List<(int Source, PdfNote Note, string Quote)> found;
        try
        {
            found = await _queue.Enqueue(() =>
            {
                var list = new List<(int, PdfNote, string)>();
                for (var i = 0; i < pdf.PageCount; i++)
                {
                    var notes = pdf.GetNotes(i);
                    if (notes.Count == 0) continue;
                    var layout = notes.Any(n => n.Kind == NoteKind.Highlight) ? pdf.GetTextLayout(i) : PageTextLayout.Empty;
                    foreach (var note in notes)
                        list.Add((i, note, note.Kind == NoteKind.Highlight ? layout.TextInside(note.Rects) : ""));
                }
                return list;
            });
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
        {
            return;
        }
        if (load != _notesLoad || !ReferenceEquals(pdf, _pdf)) return;
        foreach (var (source, note, quote) in found) Notes.Add(new NoteViewModel(this, source, note, quote));
        SortNotes();
        RefreshNoteMarks();
    }

    private void SortNotes()
    {
        var sorted = Notes.OrderBy(n => PositionOfSource(n.SourceIndex)).ThenBy(n => n.Rects.Min(r => r.Y)).ThenBy(n => n.Rects.Min(r => r.X)).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var at = Notes.IndexOf(sorted[i]);
            if (at != i) Notes.Move(at, i);
        }
        foreach (var note in Notes) note.RefreshPage();
        OnPropertyChanged(nameof(HasNotes));
    }

    /// <summary>
    /// Makes a highlight of each selected passage (one per page it covers) and returns them; the first becomes
    /// the active note so its comment can be typed. Empty when no text is selected.
    /// </summary>
    public IReadOnlyList<NoteViewModel> HighlightSelection()
    {
        var made = new List<NoteViewModel>();
        foreach (var (position, span) in SelectedSpanPositions())
        {
            var layout = LayoutFor(position);
            var end = Math.Min(span.End, layout.Length);
            var rects = layout.RectsFor(span.Start, end);
            if (rects.Count == 0) continue;
            var quote = PageTextLayout.Clean(layout.TextFor(span.Start, end));
            var note = new NoteViewModel(this, Pages[position].SourceIndex,
                new PdfNote(NoteKind.Highlight, rects, "", Environment.UserName, DateTimeOffset.Now, NoteColor), quote);
            Notes.Add(note);
            _dirtyNotePages.Add(note.SourceIndex);
            made.Add(note);
        }
        if (made.Count == 0) return made;
        ClearTextSelection();
        NotesChanged();
        ActiveNote = made[0];
        return made;
    }

    /// <summary>Pins a comment to page <paramref name="position"/>, at a spot (page points as shown) or in its top-right corner.</summary>
    public NoteViewModel? AddPageNote(int position, double? x = null, double? y = null)
    {
        if (position < 0 || position >= Pages.Count) return null;
        var page = Pages[position];
        PageRect spot;
        if (x is { } px && y is { } py)
        {
            var size = PdfNote.CommentSize;
            var shown = new PageRect(px - size / 2, py - size / 2, size, size);
            spot = shown.Unrotated(page.DisplaySizePoints, page.QuarterTurns);
        }
        else
        {
            // Stack page notes down the top-right corner so they don't cover each other.
            var stacked = Notes.Count(n => n.SourceIndex == page.SourceIndex && n.IsComment);
            spot = new PageRect(page.BaseSize.Width - 36, 24 + stacked * (PdfNote.CommentSize + 8), PdfNote.CommentSize, PdfNote.CommentSize);
        }
        var note = new NoteViewModel(this, page.SourceIndex,
            new PdfNote(NoteKind.Comment, [spot], "", Environment.UserName, DateTimeOffset.Now, NoteColor), "");
        Notes.Add(note);
        _dirtyNotePages.Add(note.SourceIndex);
        NotesChanged();
        ActiveNote = note;
        return note;
    }

    public void DeleteNote(NoteViewModel note)
    {
        if (!Notes.Remove(note)) return;
        _dirtyNotePages.Add(note.SourceIndex);
        if (ReferenceEquals(ActiveNote, note)) ActiveNote = null;
        NotesChanged();
    }

    /// <summary>A note's text or colour changed.</summary>
    internal void NoteEdited(NoteViewModel note)
    {
        note.Modified = DateTimeOffset.Now;
        NoteColor = note.Color;
        _dirtyNotePages.Add(note.SourceIndex);
        UpdateModified();
        RefreshNoteMarks(note.SourceIndex);
    }

    private void NotesChanged()
    {
        SortNotes();
        UpdateModified();
        RefreshNoteMarks();
    }

    partial void OnActiveNoteChanged(NoteViewModel? oldValue, NoteViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null) newValue.IsActive = true;
    }

    /// <summary>Shows a note on its page (and makes it the active one).</summary>
    public void GoToNote(NoteViewModel note)
    {
        ActiveNote = note;
        var position = PositionOfSource(note.SourceIndex);
        if (position < 0) return;
        var page = Pages[position];
        var shown = note.Rects.Select(r => r.Rotated(page.BaseSize, page.QuarterTurns)).ToList();
        var box = new PageRect(shown.Min(r => r.X), shown.Min(r => r.Y), 1, shown.Max(r => r.Y + r.Height) - shown.Min(r => r.Y));
        if (position != CurrentPageIndex) GoToPage(position);
        Reveal(position, box);
    }

    /// <summary>The note under a point on page <paramref name="position"/> (page points as shown), if any.</summary>
    public NoteViewModel? NoteAt(int position, double x, double y)
    {
        if (position < 0 || position >= Pages.Count) return null;
        var page = Pages[position];
        var p = new PageRect(x, y, 0, 0).Unrotated(page.DisplaySizePoints, page.QuarterTurns);
        // Comments sit on top of highlights; later notes on top of earlier ones.
        return Notes.Where(n => n.SourceIndex == page.SourceIndex)
            .OrderBy(n => n.IsComment ? 1 : 0)
            .LastOrDefault(n => n.Rects.Any(r => p.X >= r.X - 1 && p.X <= r.X + r.Width + 1 && p.Y >= r.Y - 1 && p.Y <= r.Y + r.Height + 1));
    }

    /// <summary>Redraws the note marks on every page, or just the page showing <paramref name="sourceIndex"/>.</summary>
    internal void RefreshNoteMarks(int sourceIndex = -1)
    {
        foreach (var page in Pages)
            if (sourceIndex < 0 || page.SourceIndex == sourceIndex) ApplyNoteMarks(page);
    }

    private void ApplyNoteMarks(PageViewModel page)
    {
        var marks = new List<NoteMark>();
        foreach (var note in Notes)
        {
            if (note.SourceIndex != page.SourceIndex) continue;
            var color = Color.TryParse(note.Color, out var c) ? c : Colors.Gold;
            var hasText = !string.IsNullOrWhiteSpace(note.Text);
            for (var i = 0; i < note.Rects.Count; i++)
                marks.Add(new NoteMark(note.Rects[i].Rotated(page.BaseSize, page.QuarterTurns), color, note.IsComment,
                    hasText && i == 0, note.IsActive));
        }
        page.NoteMarks = marks;
    }

    /// <summary>The notes of every page changed since they were last written, for <see cref="INoteWriter"/>.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<PdfNote>> PendingNotes() =>
        _dirtyNotePages.ToDictionary(p => p,
            p => (IReadOnlyList<PdfNote>)Notes.Where(n => n.SourceIndex == p).Select(n => n.ToPdfNote()).ToList());

    /// <summary>
    /// Switches to a working copy that now holds the pending notes. Pages, order, turns and notes stay as they are
    /// (the file's pages are the same), so nothing is reloaded or redrawn.
    /// </summary>
    public void AdoptNotesCopy(IPdfDocument pdf)
    {
        var old = _pdf;
        var oldOwned = _ownsWorkingFile;
        _pdf = pdf;
        _ownsWorkingFile = true;
        old.Dispose();
        if (oldOwned && !string.Equals(old.FilePath, pdf.FilePath, StringComparison.OrdinalIgnoreCase)) DeleteQuietly(old.FilePath);
        _dirtyNotePages.Clear();
        _notesInWorkingCopy = true;
        UpdateModified();
        OnPropertyChanged(nameof(WorkingPath));
        OnPropertyChanged(nameof(FileSize));
    }

    /// <summary>All notes as Markdown, for the clipboard.</summary>
    public string NotesAsMarkdown() =>
        $"# Notes — {FileName}{Environment.NewLine}{Environment.NewLine}" + string.Join(Environment.NewLine, Notes.Select(n => n.ToMarkdown()));
}
