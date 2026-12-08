namespace Folio.Documents;

/// <summary>A page's size in PDF points (1/72 inch), as it is displayed (the file's own /Rotate applied).</summary>
public readonly record struct PageSize(double Width, double Height)
{
    /// <summary>The size after turning the page by <paramref name="quarterTurns"/> × 90° clockwise.</summary>
    public PageSize Rotated(int quarterTurns) => (quarterTurns & 1) == 0 ? this : new PageSize(Height, Width);

    public override string ToString() => $"{Width:0.#} × {Height:0.#} pt";
}

/// <summary>A rectangle on a page in points, origin at the top-left of the displayed page.</summary>
public readonly record struct PageRect(double X, double Y, double Width, double Height)
{
    /// <summary>
    /// Maps this rectangle from an unturned page of <paramref name="size"/> onto the same page turned
    /// <paramref name="quarterTurns"/> × 90° clockwise.
    /// </summary>
    public PageRect Rotated(PageSize size, int quarterTurns) => (quarterTurns & 3) switch
    {
        1 => new PageRect(size.Height - (Y + Height), X, Height, Width),
        2 => new PageRect(size.Width - (X + Width), size.Height - (Y + Height), Width, Height),
        3 => new PageRect(Y, size.Width - (X + Width), Height, Width),
        _ => this,
    };

    /// <summary>The inverse of <see cref="Rotated"/>: maps a rectangle on a page of <paramref name="turnedSize"/>,
    /// shown turned <paramref name="quarterTurns"/> × 90° clockwise, back onto the unturned page.</summary>
    public PageRect Unrotated(PageSize turnedSize, int quarterTurns) => Rotated(turnedSize, (4 - (quarterTurns & 3)) & 3);
}

/// <summary>One entry of the document's outline (bookmarks).</summary>
/// <param name="PageIndex">Zero-based target page, or -1 when the entry has no page destination.</param>
public sealed record OutlineItem(string Title, int PageIndex, IReadOnlyList<OutlineItem> Children);

/// <summary>The document information dictionary. Missing entries are empty strings.</summary>
public sealed record DocumentInfo(
    string Title,
    string Author,
    string Subject,
    string Keywords,
    string Creator,
    string Producer,
    string CreationDate,
    string ModificationDate)
{
    public static DocumentInfo Empty { get; } = new("", "", "", "", "", "", "", "");
}

/// <summary>A text match: the page it is on, the rectangles it covers and some surrounding text.</summary>
public sealed record SearchHit(int PageIndex, IReadOnlyList<PageRect> Rects, string Snippet);

/// <summary>
/// A rendered page: 32-bit BGRA pixels, premultiplied and fully opaque, rows <see cref="Stride"/> bytes apart.
/// </summary>
public sealed class RenderedPage(byte[] pixels, int width, int height, int stride)
{
    public byte[] Pixels { get; } = pixels;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Stride { get; } = stride;
}

/// <summary>How far a digital signature in a document can be trusted.</summary>
public enum SignatureStatus
{
    /// <summary>The signed bytes are intact and the signer's certificate chains to a trusted root.</summary>
    Valid,

    /// <summary>The signed bytes are intact, but the signer's certificate isn't trusted on this computer.</summary>
    ValidUntrusted,

    /// <summary>The signature is intact, but the document was changed after it was signed.</summary>
    Modified,

    /// <summary>The signed bytes don't match the signature: the document was altered or the signature is broken.</summary>
    Invalid,

    /// <summary>The signature uses a format Folio can't check.</summary>
    Unknown,
}

/// <summary>A digital signature found in a document, and the result of checking it.</summary>
public sealed record SignatureInfo(
    int Index,
    string Signer,
    string Issuer,
    string SignedAt,
    string Reason,
    SignatureStatus Status,
    string Detail);
