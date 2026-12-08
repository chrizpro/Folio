namespace Folio.Documents;

/// <summary>Opens PDF files for viewing.</summary>
public interface IPdfEngine
{
    /// <exception cref="PdfOpenException">The file is missing, damaged, encrypted or otherwise unreadable.</exception>
    IPdfDocument Open(string path, string? password = null);
}

/// <summary>
/// An open PDF. Implementations are safe to call from any thread; callers should still keep heavy work
/// (rendering, searching) off the UI thread.
/// </summary>
public interface IPdfDocument : IDisposable
{
    string FilePath { get; }
    long FileSize { get; }
    int PageCount { get; }

    /// <summary>The page's displayed size in points (its own /Rotate applied).</summary>
    PageSize GetPageSize(int pageIndex);

    /// <summary>Renders a page into a <paramref name="pixelWidth"/> × <paramref name="pixelHeight"/> bitmap.</summary>
    /// <param name="quarterTurns">Extra clockwise rotation in 90° steps; the pixel size is of the turned page.</param>
    RenderedPage Render(int pageIndex, int pixelWidth, int pixelHeight, int quarterTurns = 0);

    IReadOnlyList<OutlineItem> GetOutline();

    DocumentInfo GetInfo();

    /// <summary>Every digital signature in the file, each checked against the bytes it covers.</summary>
    IReadOnlyList<SignatureInfo> GetSignatures();

    /// <summary>Signature fields nobody has signed yet ("sign here" boxes).</summary>
    IReadOnlyList<Signing.SignatureField> GetEmptySignatureFields();

    /// <summary>The page's text in reading order, or "" for a page with none (a scan, a picture).</summary>
    string GetPageText(int pageIndex);

    /// <summary>The page's characters with their boxes, for selecting text.</summary>
    PageTextLayout GetTextLayout(int pageIndex);

    /// <summary>The notes (highlights and sticky-note comments) on a page. Folio draws these itself.</summary>
    IReadOnlyList<PdfNote> GetNotes(int pageIndex);

    /// <summary>Finds every occurrence of <paramref name="text"/>, in page order.</summary>
    IReadOnlyList<SearchHit> Search(string text, bool matchCase, CancellationToken cancellationToken = default);
}

public enum PdfOpenError
{
    Unknown,
    NotFound,
    BadFormat,
    PasswordRequired,
    UnsupportedSecurity,
}

public sealed class PdfOpenException(PdfOpenError error, string path, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public PdfOpenError Error { get; } = error;
    public string Path { get; } = path;
}
