using Folio.Creation;
using Folio.Pdf.Fonts;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Folio.Pdf.Writing;

/// <summary>Flows text blocks onto pages: word wrap, headings, lists, quotes, code and page breaks.</summary>
internal sealed class TextLayout(PdfDocument document, PageSetup setup)
{
    private const double BodySize = 11;
    private const double LineFactor = 1.38;
    private const double ListIndent = 18;

    private static readonly XBrush Ink = new XSolidBrush(XColor.FromArgb(255, 28, 30, 34));
    private static readonly XBrush Muted = new XSolidBrush(XColor.FromArgb(255, 88, 94, 102));
    private static readonly XBrush CodeBackground = new XSolidBrush(XColor.FromArgb(255, 243, 244, 246));
    private static readonly XPen RulePen = new(XColor.FromArgb(255, 200, 204, 210), 0.75);
    private static readonly XPen QuotePen = new(XColor.FromArgb(255, 170, 176, 184), 2.5);

    private readonly XFont _body = new(SystemFontResolver.Sans, BodySize);
    private readonly XFont _italic = new(SystemFontResolver.Sans, BodySize, XFontStyleEx.Italic);
    private readonly XFont _h1 = new(SystemFontResolver.Sans, 22, XFontStyleEx.Bold);
    private readonly XFont _h2 = new(SystemFontResolver.Sans, 16, XFontStyleEx.Bold);
    private readonly XFont _h3 = new(SystemFontResolver.Sans, 13, XFontStyleEx.Bold);
    private readonly XFont _code = new(SystemFontResolver.Mono, 9.5);

    private XGraphics? _gfx;
    private double _y;
    private double _left;
    private double _right;
    private double _top;
    private double _bottom;

    public void Write(IReadOnlyList<MarkupBlock> blocks)
    {
        NewPage();
        try
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                var previous = i > 0 ? blocks[i - 1].Kind : MarkupKind.Spacer;
                switch (block.Kind)
                {
                    case MarkupKind.Spacer:
                        Advance(BodySize * 0.6);
                        break;
                    case MarkupKind.Rule:
                        EnsureRoom(BodySize);
                        _gfx!.DrawLine(RulePen, _left, _y + BodySize / 2, _right, _y + BodySize / 2);
                        Advance(BodySize);
                        break;
                    case MarkupKind.Heading1 or MarkupKind.Heading2 or MarkupKind.Heading3:
                        var font = block.Kind switch { MarkupKind.Heading1 => _h1, MarkupKind.Heading2 => _h2, _ => _h3 };
                        if (_y > _top && previous != MarkupKind.Spacer) Advance(font.Size * 0.5);
                        // Keep a heading with at least two lines of what follows.
                        EnsureRoom(font.Size * LineFactor + BodySize * LineFactor * 2);
                        Paragraph(block.Text, font, Ink, _left, _right);
                        Advance(font.Size * 0.25);
                        break;
                    case MarkupKind.Bullet or MarkupKind.Numbered:
                        ListItem(block);
                        break;
                    case MarkupKind.Quote:
                        var startY = _y;
                        var startPage = document.PageCount;
                        Paragraph(block.Text, _italic, Muted, _left + 14, _right);
                        if (document.PageCount == startPage) _gfx!.DrawLine(QuotePen, _left + 3, startY + 2, _left + 3, _y - 2);
                        break;
                    case MarkupKind.Code:
                        CodeLine(block.Text);
                        break;
                    default:
                        Paragraph(block.Text, _body, Ink, _left, _right);
                        break;
                }
            }
        }
        finally
        {
            _gfx?.Dispose();
            _gfx = null;
        }
    }

    private void ListItem(MarkupBlock block)
    {
        var lineHeight = _body.Size * LineFactor;
        EnsureRoom(lineHeight);
        var markerX = _left + 4;
        _gfx!.DrawString(block.Marker, _body, Ink, new XRect(markerX, _y, ListIndent, lineHeight), XStringFormats.CenterLeft);
        Paragraph(block.Text, _body, Ink, _left + ListIndent + 4, _right);
    }

    private void CodeLine(string text)
    {
        var lineHeight = _code.Size * 1.45;
        var lines = Wrap(text.Length == 0 ? " " : text, _code, _right - _left - 12, keepSpaces: true);
        foreach (var line in lines)
        {
            EnsureRoom(lineHeight);
            _gfx!.DrawRectangle(CodeBackground, _left, _y, _right - _left, lineHeight);
            _gfx.DrawString(line, _code, Ink, new XRect(_left + 6, _y, _right - _left - 12, lineHeight), XStringFormats.CenterLeft);
            Advance(lineHeight);
        }
    }

    private void Paragraph(string text, XFont font, XBrush brush, double left, double right)
    {
        var lineHeight = font.Size * LineFactor;
        foreach (var line in Wrap(text, font, right - left, keepSpaces: false))
        {
            EnsureRoom(lineHeight);
            _gfx!.DrawString(line, font, brush, new XRect(left, _y, right - left, lineHeight), XStringFormats.CenterLeft);
            Advance(lineHeight);
        }
    }

    /// <summary>Greedy word wrap; a word longer than the line is broken between characters.</summary>
    private List<string> Wrap(string text, XFont font, double width, bool keepSpaces)
    {
        var lines = new List<string>();
        if (text.Length == 0)
        {
            lines.Add("");
            return lines;
        }

        double Measure(string s) => _gfx!.MeasureString(s, font).Width;

        if (keepSpaces)
        {
            var rest = text;
            while (rest.Length > 0)
            {
                var take = FitChars(rest, width, Measure);
                lines.Add(rest[..take]);
                rest = rest[take..];
            }
            return lines;
        }

        var current = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : $"{current} {word}";
            if (Measure(candidate) <= width)
            {
                current = candidate;
                continue;
            }
            if (current.Length > 0) lines.Add(current);
            current = word;
            while (Measure(current) > width && current.Length > 1)
            {
                var take = FitChars(current, width, Measure);
                lines.Add(current[..take]);
                current = current[take..];
            }
        }
        if (current.Length > 0 || lines.Count == 0) lines.Add(current);
        return lines;
    }

    /// <summary>How many leading characters of <paramref name="text"/> fit in <paramref name="width"/> (at least one).</summary>
    private static int FitChars(string text, double width, Func<string, double> measure)
    {
        int lo = 1, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (measure(text[..mid]) <= width) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    private void EnsureRoom(double height)
    {
        if (_y + height > _bottom && _y > _top) NewPage();
    }

    /// <summary>Moves down; the next thing drawn starts a new page if this ran past the bottom margin.</summary>
    private void Advance(double height) => _y += height;

    private void NewPage()
    {
        _gfx?.Dispose();
        var size = setup.Size;
        var page = PdfSharpComposer.AddSizedPage(document, size);
        _gfx = XGraphics.FromPdfPage(page);
        var margin = Math.Min(setup.Margin, Math.Min(size.Width, size.Height) / 4);
        _left = margin;
        _right = size.Width - margin;
        _top = margin;
        _bottom = size.Height - margin;
        _y = _top;
    }
}
