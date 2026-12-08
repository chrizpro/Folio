using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Documents;

namespace Folio.ViewModels;

/// <summary>A colour a note can have, for the colour dots on its card.</summary>
public sealed record NoteColorChoice(string Hex)
{
    public IBrush Brush { get; } = new SolidColorBrush(Avalonia.Media.Color.Parse(Hex));
}

/// <summary>A note as drawn on a page: where (display coordinates), its colour, and what it is.</summary>
public sealed record NoteMark(PageRect Rect, Color Color, bool IsComment, bool HasText, bool IsActive);

/// <summary>A note in the Notes panel: highlighted text and/or a comment, kept on a page of the file.</summary>
public sealed partial class NoteViewModel : ObservableObject
{
    private readonly DocumentViewModel _owner;
    private bool _loading = true;

    public NoteViewModel(DocumentViewModel owner, int sourceIndex, PdfNote note, string quote)
    {
        _owner = owner;
        SourceIndex = sourceIndex;
        Kind = note.Kind;
        Rects = note.Rects;
        Author = note.Author;
        Quote = quote;
        _text = note.Text;
        _color = note.Color;
        _modified = note.Modified ?? DateTimeOffset.Now;
        _loading = false;
    }

    /// <summary>The page in the file this note is on.</summary>
    public int SourceIndex { get; }

    public NoteKind Kind { get; }

    /// <summary>Highlighted lines or the sticky note's icon, in unrotated page points.</summary>
    public IReadOnlyList<PageRect> Rects { get; }

    public string Author { get; }

    /// <summary>The highlighted text, if any.</summary>
    public string Quote { get; }

    public bool HasQuote => Quote.Length > 0;
    public bool IsComment => Kind == NoteKind.Comment;

    [ObservableProperty] private string _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ColorBrush))]
    private string _color;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WhenText))]
    private DateTimeOffset _modified;

    /// <summary>The note being looked at (its card is highlighted and its mark outlined on the page).</summary>
    [ObservableProperty] private bool _isActive;

    public IBrush ColorBrush => new SolidColorBrush(Avalonia.Media.Color.TryParse(Color, out var c) ? c : Colors.Gold);

    public string KindLabel => Kind == NoteKind.Highlight ? "Highlight" : "Page note";

    public string PageLabel => _owner.PositionOfSourcePage(SourceIndex) is var p and >= 0 ? $"p. {p + 1}" : "";

    public string WhenText => Modified.ToLocalTime().ToString("d MMM yyyy, HH:mm");

    public static IReadOnlyList<NoteColorChoice> ColorChoices { get; } = PdfNote.Colors.Select(c => new NoteColorChoice(c)).ToList();

    internal void RefreshPage() => OnPropertyChanged(nameof(PageLabel));

    partial void OnTextChanged(string value)
    {
        if (!_loading) _owner.NoteEdited(this);
    }

    partial void OnColorChanged(string value)
    {
        if (!_loading) _owner.NoteEdited(this);
    }

    partial void OnIsActiveChanged(bool value) => _owner.RefreshNoteMarks(SourceIndex);

    [RelayCommand] private void Go() => _owner.GoToNote(this);
    [RelayCommand] private void Delete() => _owner.DeleteNote(this);
    [RelayCommand] private void SetColor(string? color) { if (!string.IsNullOrEmpty(color)) Color = color; }

    public PdfNote ToPdfNote() => new(Kind, Rects, Text, Author, Modified, Color);

    /// <summary>This note as Markdown, for "Copy all notes".</summary>
    public string ToMarkdown()
    {
        var lines = new List<string> { $"- **{PageLabel}** · {KindLabel}" };
        if (HasQuote) lines.Add($"  > {Quote}");
        if (!string.IsNullOrWhiteSpace(Text)) lines.Add("  " + Text.Trim().Replace("\n", "\n  "));
        return string.Join(Environment.NewLine, lines);
    }
}
