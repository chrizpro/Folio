using System.Text;

namespace Folio.Documents;

/// <summary>
/// A page's characters and where each sits: <c>Boxes[i]</c> is the box of <c>Text[i]</c> in points, origin at the
/// top-left of the unturned page. Characters the PDF doesn't draw (line breaks PDFium adds) have empty boxes.
/// </summary>
public sealed class PageTextLayout(string text, IReadOnlyList<PageRect> boxes)
{
    public static PageTextLayout Empty { get; } = new("", []);

    public string Text { get; } = text;
    public IReadOnlyList<PageRect> Boxes { get; } = boxes;
    public int Length => Text.Length;

    private static bool IsDrawn(PageRect r) => r.Width > 0 || r.Height > 0;

    /// <summary>
    /// The character at a point: one whose box holds it, else (with <paramref name="nearest"/>) the closest one,
    /// preferring the same line. -1 for a page without text.
    /// </summary>
    public int CharAt(double x, double y, bool nearest = true)
    {
        var best = -1;
        var bestScore = double.MaxValue;
        for (var i = 0; i < Boxes.Count && i < Length; i++)
        {
            var b = Boxes[i];
            if (!IsDrawn(b)) continue;
            if (x >= b.X - 1 && x <= b.X + b.Width + 1 && y >= b.Y - 1 && y <= b.Y + b.Height + 1) return i;
            if (!nearest) continue;
            var dx = x < b.X ? b.X - x : x > b.X + b.Width ? x - (b.X + b.Width) : 0;
            var dy = y < b.Y ? b.Y - y : y > b.Y + b.Height ? y - (b.Y + b.Height) : 0;
            var score = dy * 4 + dx; // being on the right line matters more than being near horizontally
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        return best;
    }

    /// <summary>The characters [start, end) as one rectangle per line, for drawing a selection.</summary>
    public IReadOnlyList<PageRect> RectsFor(int start, int end)
    {
        var rects = new List<PageRect>();
        start = Math.Clamp(start, 0, Length);
        end = Math.Clamp(end, start, Length);
        PageRect? line = null;
        for (var i = start; i < end && i < Boxes.Count; i++)
        {
            var b = Boxes[i];
            if (!IsDrawn(b)) continue;
            if (line is { } l && SameLine(l, b) && b.X >= l.X - 2)
            {
                var x0 = Math.Min(l.X, b.X);
                var y0 = Math.Min(l.Y, b.Y);
                var x1 = Math.Max(l.X + l.Width, b.X + b.Width);
                var y1 = Math.Max(l.Y + l.Height, b.Y + b.Height);
                line = new PageRect(x0, y0, x1 - x0, y1 - y0);
            }
            else
            {
                if (line is { } done) rects.Add(done);
                line = b;
            }
        }
        if (line is { } last) rects.Add(last);
        return rects;
    }

    private static bool SameLine(PageRect a, PageRect b)
    {
        var mid = b.Y + b.Height / 2;
        return mid >= a.Y - 1 && mid <= a.Y + a.Height + 1;
    }

    /// <summary>The text of [start, end) with PDF line breaks as spaces and soft hyphens at line ends removed.</summary>
    /// <summary>The text whose characters sit inside <paramref name="rects"/> (a highlight's lines), cleaned up.</summary>
    public string TextInside(IReadOnlyList<PageRect> rects)
    {
        int first = -1, last = -1;
        var chars = new System.Text.StringBuilder();
        for (var i = 0; i < Length; i++)
        {
            var b = Boxes[i];
            if (b.Width <= 0 && b.Height <= 0) continue;
            var cx = b.X + b.Width / 2;
            var cy = b.Y + b.Height / 2;
            if (!rects.Any(r => cx >= r.X && cx <= r.X + r.Width && cy >= r.Y && cy <= r.Y + r.Height)) continue;
            if (first < 0) first = i;
            else if (i > last + 1) chars.Append(' ');
            chars.Append(Text[i]);
            last = i;
        }
        return Clean(chars.ToString());
    }

    public string TextFor(int start, int end)
    {
        start = Math.Clamp(start, 0, Length);
        end = Math.Clamp(end, start, Length);
        return Clean(Text[start..end]);
    }

    /// <summary>Text for reading or copying: one paragraph per line break run, hyphenated words rejoined.</summary>
    public static string Clean(string text)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(\p{L})-\n(\p{Ll})", "$1$2");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[ \t]*\n[ \t]*", " ");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ");
        return s.Trim();
    }

    /// <summary>The word around <paramref name="index"/> as [start, end).</summary>
    public (int Start, int End) WordAt(int index)
    {
        if (index < 0 || index >= Length) return (0, 0);
        static bool InWord(char c) => char.IsLetterOrDigit(c) || c is '\'' or '’' or '-' or '_';
        if (!InWord(Text[index])) return (index, index + 1);
        var s = index;
        var e = index;
        while (s > 0 && InWord(Text[s - 1])) s--;
        while (e < Length && InWord(Text[e])) e++;
        return (s, e);
    }

    /// <summary>
    /// The paragraph around <paramref name="index"/> as [start, end): neighbouring lines that sit close together
    /// (a gap under about a line), stopping at a blank line or a bigger gap.
    /// </summary>
    public (int Start, int End) ParagraphAt(int index)
    {
        if (index < 0 || index >= Length) return (0, 0);
        var lines = Lines();
        var li = lines.FindIndex(l => index >= l.Start && index < l.End);
        if (li < 0) return WordAt(index);
        var first = li;
        var last = li;
        while (first > 0 && Joined(lines[first - 1], lines[first])) first--;
        while (last < lines.Count - 1 && Joined(lines[last], lines[last + 1])) last++;
        return (lines[first].Start, lines[last].End);
    }

    private sealed record Line(int Start, int End, PageRect Box);

    private static bool Joined(Line upper, Line lower)
    {
        var height = Math.Max(1, Math.Min(upper.Box.Height, lower.Box.Height));
        var gap = lower.Box.Y - (upper.Box.Y + upper.Box.Height);
        return gap < height * 1.0 && gap > -height;
    }

    /// <summary>The page split into lines at PDFium's line breaks, each with its ink box.</summary>
    private List<Line> Lines()
    {
        var lines = new List<Line>();
        var start = 0;
        for (var i = 0; i <= Length; i++)
        {
            if (i < Length && Text[i] != '\n') continue;
            var end = i;
            var lineEnd = i < Length ? i + 1 : i;
            var rects = RectsFor(start, end);
            if (rects.Count > 0)
            {
                var x0 = rects.Min(r => r.X);
                var y0 = rects.Min(r => r.Y);
                var x1 = rects.Max(r => r.X + r.Width);
                var y1 = rects.Max(r => r.Y + r.Height);
                lines.Add(new Line(start, lineEnd, new PageRect(x0, y0, x1 - x0, y1 - y0)));
            }
            start = lineEnd;
        }
        return lines;
    }
}

/// <summary>Selected characters [Start, End) on one page of the file.</summary>
public readonly record struct TextSpan(int SourcePage, int Start, int End)
{
    public bool IsEmpty => End <= Start;
}
