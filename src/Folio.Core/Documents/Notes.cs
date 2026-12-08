namespace Folio.Documents;

/// <summary>What a note is attached to.</summary>
public enum NoteKind
{
    /// <summary>Highlighted text, with an optional comment (a PDF Highlight annotation).</summary>
    Highlight,

    /// <summary>A comment pinned to a spot on a page (a PDF Text annotation, the "sticky note").</summary>
    Comment,
}

/// <summary>
/// A reader's note as stored in the PDF, so it travels with the file and shows in other PDF readers.
/// <see cref="Rects"/> are in page points from the top-left of the unrotated page: the highlighted lines, or the
/// sticky note's icon.
/// </summary>
public sealed record PdfNote(NoteKind Kind, IReadOnlyList<PageRect> Rects, string Text, string Author = "",
    DateTimeOffset? Modified = null, string Color = PdfNote.Yellow)
{
    public const string Yellow = "#FFD84D";
    public const string Green = "#7EE08A";
    public const string Blue = "#7CB8FF";
    public const string Pink = "#FF8FC2";

    public static IReadOnlyList<string> Colors { get; } = [Yellow, Green, Blue, Pink];

    /// <summary>The size of a sticky note's icon on the page, in points.</summary>
    public const double CommentSize = 20;

    /// <summary>PDF date text (D:YYYYMMDDHHmmSS) for <paramref name="time"/>, in UTC.</summary>
    public static string ToPdfDate(DateTimeOffset time) => "D:" + time.UtcDateTime.ToString("yyyyMMddHHmmss") + "Z";

    /// <summary>Reads a PDF date (D:YYYYMMDDHHmmSS with an optional zone); null if it isn't one.</summary>
    public static DateTimeOffset? ParsePdfDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.StartsWith("D:", StringComparison.Ordinal)) t = t[2..];
        var length = t.TakeWhile(char.IsDigit).Count();
        if (length < 8) return null;
        var digits = t[..Math.Min(length, 14)].PadRight(14, '0');
        if (!DateTime.TryParseExact(digits, "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var local))
            return null;
        // Time zone: Z, or +HH'mm' / -HH'mm'.
        var offset = TimeSpan.Zero;
        var zone = t[length..];
        if (zone.Length >= 3 && zone[0] is '+' or '-' && int.TryParse(zone.AsSpan(1, 2), out var hours))
        {
            var rest = zone[3..].Trim('\'');
            var minutes = rest.Length >= 2 && int.TryParse(rest.AsSpan(0, 2), out var m) ? m : 0;
            offset = new TimeSpan(hours, minutes, 0);
            if (zone[0] == '-') offset = -offset;
        }
        return new DateTimeOffset(local, offset);
    }
}

/// <summary>Writes notes into a PDF as standard annotations.</summary>
public interface INoteWriter
{
    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="output"/>, replacing the notes on each page listed in
    /// <paramref name="notesByPage"/> (page index → its notes, possibly none). Other pages are left as they are.
    /// </summary>
    void Write(string source, IReadOnlyDictionary<int, IReadOnlyList<PdfNote>> notesByPage, string output);
}
