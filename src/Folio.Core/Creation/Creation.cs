using Folio.Documents;

namespace Folio.Creation;

/// <summary>A named paper size, in points, portrait.</summary>
public sealed record PaperFormat(string Name, double Width, double Height)
{
    public static PaperFormat Letter { get; } = new("Letter", 612, 792);
    public static PaperFormat Legal { get; } = new("Legal", 612, 1008);
    public static PaperFormat Tabloid { get; } = new("Tabloid", 792, 1224);
    public static PaperFormat A3 { get; } = new("A3", 842, 1191);
    public static PaperFormat A4 { get; } = new("A4", 595, 842);
    public static PaperFormat A5 { get; } = new("A5", 420, 595);

    public static IReadOnlyList<PaperFormat> All { get; } = [Letter, Legal, Tabloid, A3, A4, A5];

    public override string ToString() => Name;
}

public enum PageOrientation
{
    Portrait,
    Landscape,

    /// <summary>Each page follows its content: wide images get landscape pages.</summary>
    Auto,
}

/// <summary>Paper, orientation and margins for pages Folio creates.</summary>
public sealed record PageSetup(PaperFormat Paper, PageOrientation Orientation = PageOrientation.Portrait, double Margin = 54)
{
    public static PageSetup Default { get; } = new(PaperFormat.Letter);

    /// <summary>The page size; <see cref="PageOrientation.Auto"/> counts as portrait.</summary>
    public PageSize Size => SizeFor(landscape: Orientation == PageOrientation.Landscape);

    /// <summary>The page size for content that is <paramref name="contentWidth"/> × <paramref name="contentHeight"/>.</summary>
    public PageSize SizeFor(double contentWidth, double contentHeight) =>
        Orientation == PageOrientation.Auto ? SizeFor(landscape: contentWidth > contentHeight) : Size;

    private PageSize SizeFor(bool landscape) => landscape ? new PageSize(Paper.Height, Paper.Width) : new PageSize(Paper.Width, Paper.Height);
}

/// <summary>One page of a document being composed.</summary>
public abstract record PageSource;

/// <summary>
/// A page copied from an existing PDF, optionally turned clockwise by <paramref name="QuarterTurns"/> (lossless) and
/// then tilted clockwise by any further <paramref name="Degrees"/>. A tilt redraws the page onto a new one of the same
/// displayed size, shrunk just enough that no corner is cut off; links and form fields on that page don't survive it.
/// </summary>
public sealed record PdfPageSource(string Path, int PageIndex, int QuarterTurns = 0, double Degrees = 0) : PageSource
{
    /// <summary>True when <see cref="Degrees"/> is more than a whole number of turns.</summary>
    public bool IsTilted => PageTilt.IsTilt(Degrees);
}

/// <summary>Arithmetic for tilting a page by an arbitrary angle.</summary>
public static class PageTilt
{
    /// <summary>Wraps an angle into [0, 360).</summary>
    public static double Normalize(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        var d = degrees % 360;
        if (d < 0) d += 360;
        return d >= 360 - 1e-9 ? 0 : d;
    }

    public static bool IsTilt(double degrees) => Normalize(degrees) is var d && d > 1e-6 && d < 360 - 1e-6;

    /// <summary>True when the angle is a whole number of quarter turns (which can be done losslessly).</summary>
    public static bool IsQuarterTurns(double degrees, out int quarterTurns)
    {
        var d = Normalize(degrees);
        var q = Math.Round(d / 90);
        quarterTurns = (int)q & 3;
        return Math.Abs(d - q * 90) < 1e-6;
    }

    /// <summary>
    /// The scale at which content <paramref name="width"/> × <paramref name="height"/>, turned by
    /// <paramref name="degrees"/>, still fits inside a page <paramref name="pageWidth"/> × <paramref name="pageHeight"/>.
    /// Never more than 1.
    /// </summary>
    public static double FitScale(double width, double height, double degrees, double pageWidth, double pageHeight)
    {
        var r = Normalize(degrees) * Math.PI / 180;
        var c = Math.Abs(Math.Cos(r));
        var s = Math.Abs(Math.Sin(r));
        var bw = width * c + height * s;
        var bh = width * s + height * c;
        if (bw <= 0 || bh <= 0) return 1;
        return Math.Min(1, Math.Min(pageWidth / bw, pageHeight / bh));
    }
}

/// <summary>An empty page.</summary>
public sealed record BlankPageSource(PageSize Size) : PageSource;

/// <summary>A page holding one picture (JPEG, PNG, BMP, GIF or TIFF), scaled to fit inside the margins.</summary>
public sealed record ImagePageSource(string Path, PageSetup Setup) : PageSource;

public enum StampPosition
{
    BottomCenter,
    BottomRight,
    BottomLeft,
    TopRight,
}

/// <summary>Page numbers drawn on every page. <c>{n}</c> is the page number and <c>{N}</c> the page count.</summary>
public sealed record PageNumberStamp(string Format = "Page {n} of {N}", StampPosition Position = StampPosition.BottomCenter)
{
    public string TextFor(int number, int count) => Format.Replace("{n}", $"{number}").Replace("{N}", $"{count}");
}

/// <summary>Large diagonal text across every page, e.g. DRAFT or CONFIDENTIAL.</summary>
public sealed record WatermarkStamp(string Text, double Opacity = 0.16);

/// <summary>Extras applied while composing.</summary>
/// <param name="Info">Document properties; null keeps those of the first source PDF.</param>
public sealed record ComposeOptions(
    DocumentInfo? Info = null,
    PageNumberStamp? PageNumbers = null,
    WatermarkStamp? Watermark = null);

public enum TextFormat
{
    /// <summary>Every line is kept as written.</summary>
    Plain,

    /// <summary>Headings, lists, quotes, code blocks and rules in Markdown style.</summary>
    Markdown,
}

/// <summary>Builds new PDFs from pages, pictures and text.</summary>
public interface IPdfComposer
{
    /// <summary>Writes <paramref name="pages"/>, in order, to <paramref name="output"/>.</summary>
    /// <exception cref="Organize.PdfWriteException">A source can't be read or the output can't be written.</exception>
    void Compose(IReadOnlyList<PageSource> pages, string output, ComposeOptions? options = null);

    /// <summary>Lays <paramref name="text"/> out on pages of <paramref name="setup"/> and writes the result.</summary>
    /// <returns>The number of pages written.</returns>
    int CreateFromText(string text, TextFormat format, PageSetup setup, string output, ComposeOptions? options = null);
}
