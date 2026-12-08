using CommunityToolkit.Mvvm.Input;

namespace Folio.ViewModels;

/// <summary>Highlights and notes: the commands, and showing a note in the Notes panel.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The view should put the caret in this note's comment box.</summary>
    public event Action<NoteViewModel>? NoteFocusRequested;

    /// <summary>The view should copy this text to the clipboard.</summary>
    public event Action<string>? CopyRequested;

    /// <summary>Highlights the selected text (no comment yet).</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void Highlight()
    {
        if (ActiveDocument is not { } d) return;
        var made = d.HighlightSelection();
        StatusMessage = made.Count == 0
            ? "Select some text first, then Highlight (Ctrl+H)"
            : made.Count == 1 ? "Highlighted — save to keep it in the PDF" : $"Highlighted {made.Count} passages — save to keep them in the PDF";
    }

    /// <summary>Adds a note: to the selected text if any (highlighting it), otherwise to the current page.</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void AddNote()
    {
        if (ActiveDocument is not { } d) return;
        var note = d.HighlightSelection().FirstOrDefault() ?? d.AddPageNote(d.CurrentPageIndex);
        if (note is not null) ShowNote(note, focus: true);
    }

    /// <summary>Pins a note to a spot on a page (from the page's right-click menu).</summary>
    public void AddNoteAt(int position, double x, double y)
    {
        if (ActiveDocument?.AddPageNote(position, x, y) is { } note) ShowNote(note, focus: true);
    }

    /// <summary>Opens the Notes panel on <paramref name="note"/>.</summary>
    public void ShowNote(NoteViewModel note, bool focus = false)
    {
        if (ActiveDocument is not { } d) return;
        d.ActiveNote = note;
        ShowPanel(SidePanel.Notes);
        if (focus) NoteFocusRequested?.Invoke(note);
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void CopyNotes()
    {
        if (ActiveDocument is not { } d) return;
        if (d.Notes.Count == 0)
        {
            StatusMessage = "There are no notes to copy";
            return;
        }
        CopyRequested?.Invoke(d.NotesAsMarkdown());
        StatusMessage = $"Copied {d.Notes.Count} note{(d.Notes.Count == 1 ? "" : "s")} as Markdown";
    }
}
