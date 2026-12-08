using System.Runtime.InteropServices;
using System.Text;
using Folio.Documents;
using PDFiumCore;

namespace Folio.Pdf.Pdfium;

internal sealed class PdfiumDocument : IPdfDocument
{
    private const int BitmapFormatBgra = 4;
    private const int RenderAnnotations = 0x01;
    private const uint SearchMatchCase = 0x01;
    private const int MaxOutlineDepth = 32;
    private const int MaxOutlineItems = 20_000;

    private readonly PageSize[] _sizes;

    // Pages whose notes are already marked hidden (in memory), so renders leave them for Folio to draw.
    private readonly HashSet<int> _notesHidden = [];
    private FpdfDocumentT? _doc;
    private IntPtr _buffer;

    // Form fields (including signature boxes) are only drawn through a form-fill environment.
    private FPDF_FORMFILLINFO? _formInfo;
    private FpdfFormHandleT? _form;

    public PdfiumDocument(string path, long fileSize, FpdfDocumentT doc, IntPtr buffer)
    {
        FilePath = path;
        FileSize = fileSize;
        _doc = doc;
        _buffer = buffer;
        lock (PdfiumEngine.Sync)
        {
            _formInfo = NewFormFillInfo();
            _form = fpdf_formfill.FPDFDOC_InitFormFillEnvironment(doc, _formInfo);
            if (_form is not null && _form.__Instance == IntPtr.Zero) _form = null;
            var count = fpdfview.FPDF_GetPageCount(doc);
            _sizes = new PageSize[Math.Max(0, count)];
            for (var i = 0; i < _sizes.Length; i++)
            {
                double w = 0, h = 0;
                _sizes[i] = fpdfview.FPDF_GetPageSizeByIndex(doc, i, ref w, ref h) != 0 && w > 0 && h > 0
                    ? new PageSize(w, h)
                    : new PageSize(612, 792);
            }
        }
    }

    /// <summary>A version 1 form-fill info with every callback null. PDFiumCore doesn't zero the struct itself.</summary>
    private static FPDF_FORMFILLINFO NewFormFillInfo()
    {
        var info = new FPDF_FORMFILLINFO();
        var layout = typeof(FPDF_FORMFILLINFO).GetNestedType("__Internal", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        var size = layout is null ? 280 : Marshal.SizeOf(layout);
        unsafe { new Span<byte>((void*)info.__Instance, size).Clear(); }
        info.Version = 1;
        return info;
    }

    public string FilePath { get; }
    public long FileSize { get; }
    public int PageCount => _sizes.Length;

    public PageSize GetPageSize(int pageIndex) => _sizes[pageIndex];

    public RenderedPage Render(int pageIndex, int pixelWidth, int pixelHeight, int quarterTurns = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelHeight, 1);
        var stride = pixelWidth * 4;
        var pixels = new byte[(long)stride * pixelHeight];

        lock (PdfiumEngine.Sync)
        {
            var doc = Document;
            var page = fpdfview.FPDF_LoadPage(doc, pageIndex);
            if (Native.IsNull(page)) throw new InvalidOperationException($"Page {pageIndex + 1} couldn't be loaded.");
            try
            {
                if (_notesHidden.Add(pageIndex)) PdfiumNotes.Read(page, hide: true);
                unsafe
                {
                    fixed (byte* p = pixels)
                    {
                        var bitmap = fpdfview.FPDFBitmapCreateEx(pixelWidth, pixelHeight, BitmapFormatBgra, (IntPtr)p, stride);
                        if (Native.IsNull(bitmap)) throw new OutOfMemoryException("PDFium couldn't create a page bitmap.");
                        try
                        {
                            fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, pixelWidth, pixelHeight, 0xFFFFFFFF);
                            fpdfview.FPDF_RenderPageBitmap(bitmap, page, 0, 0, pixelWidth, pixelHeight, quarterTurns & 3, RenderAnnotations);
                            if (_form is not null)
                            {
                                fpdf_formfill.FORM_OnAfterLoadPage(page, _form);
                                fpdf_formfill.FPDF_FFLDraw(_form, bitmap, page, 0, 0, pixelWidth, pixelHeight, quarterTurns & 3, RenderAnnotations);
                                fpdf_formfill.FORM_OnBeforeClosePage(page, _form);
                            }
                        }
                        finally
                        {
                            fpdfview.FPDFBitmapDestroy(bitmap);
                        }
                    }
                }
            }
            finally
            {
                fpdfview.FPDF_ClosePage(page);
            }
        }

        return new RenderedPage(pixels, pixelWidth, pixelHeight, stride);
    }

    public IReadOnlyList<OutlineItem> GetOutline()
    {
        lock (PdfiumEngine.Sync)
        {
            var budget = MaxOutlineItems;
            return ReadChildren(Document, null, 0, ref budget);
        }
    }

    private static List<OutlineItem> ReadChildren(FpdfDocumentT doc, FpdfBookmarkT? parent, int depth, ref int budget)
    {
        var items = new List<OutlineItem>();
        if (depth > MaxOutlineDepth) return items;
        var seen = new HashSet<IntPtr>();
        var child = fpdf_doc.FPDFBookmarkGetFirstChild(doc, parent);
        while (!Native.IsNull(child) && budget-- > 0 && seen.Add(child.__Instance))
        {
            var current = child;
            var title = Native.ReadUtf16((buf, len) => fpdf_doc.FPDFBookmarkGetTitle(current, buf, len));
            var dest = fpdf_doc.FPDFBookmarkGetDest(doc, current);
            var page = Native.IsNull(dest) ? -1 : fpdf_doc.FPDFDestGetDestPageIndex(doc, dest);
            var children = ReadChildren(doc, current, depth + 1, ref budget);
            items.Add(new OutlineItem(title.Trim(), page, children));
            child = fpdf_doc.FPDFBookmarkGetNextSibling(doc, current);
        }
        return items;
    }

    public DocumentInfo GetInfo()
    {
        lock (PdfiumEngine.Sync)
        {
            var doc = Document;
            string Meta(string tag) => Native.ReadUtf16((buf, len) => fpdf_doc.FPDF_GetMetaText(doc, tag, buf, len)).Trim();
            return new DocumentInfo(
                Meta("Title"), Meta("Author"), Meta("Subject"), Meta("Keywords"),
                Meta("Creator"), Meta("Producer"),
                FormatPdfDate(Meta("CreationDate")), FormatPdfDate(Meta("ModDate")));
        }
    }

    public IReadOnlyList<SignatureInfo> GetSignatures()
    {
        var found = new List<(int Index, int[] Range, byte[] Contents, string SubFilter, string Reason, string Time)>();
        byte[] file;
        lock (PdfiumEngine.Sync)
        {
            var doc = Document;
            var count = fpdf_signature.FPDF_GetSignatureCount(doc);
            for (var i = 0; i < count; i++)
            {
                var signature = fpdf_signature.FPDF_GetSignatureObject(doc, i);
                if (signature is null || signature.__Instance == IntPtr.Zero) continue;
                // An empty signature field ("sign here") isn't a signature yet.
                var contents = ReadContents(signature);
                if (contents.Length == 0) continue;
                found.Add((i, ReadByteRange(signature), contents, ReadAscii(signature, subFilter: true),
                    Native.ReadUtf16((buf, len) => fpdf_signature.FPDFSignatureObjGetReason(signature, buf, len)).Trim(),
                    FormatPdfDate(ReadAscii(signature, subFilter: false))));
            }
            if (found.Count == 0) return [];
            // Copy the file so checking (which may build certificate chains slowly) runs outside the lock.
            file = new byte[FileSize];
            Marshal.Copy(_buffer, file, 0, file.Length);
        }
        var results = new List<SignatureInfo>(found.Count);
        foreach (var s in found)
            results.Add(Signing.SignatureVerifier.Verify(s.Index, file, s.Range, s.Contents, s.SubFilter, s.Reason, s.Time));
        return results;
    }

    public IReadOnlyList<Folio.Signing.SignatureField> GetEmptySignatureFields()
    {
        // Only files with a form can have fields; PDFsharp reads them (PDFium's form API needs a form environment).
        lock (PdfiumEngine.Sync)
        {
            if (fpdf_signature.FPDF_GetSignatureCount(Document) <= 0) return [];
        }
        try
        {
            return new Signing.PdfSharpSignatureFields().FindEmpty(FilePath);
        }
        catch (Exception e) when (e is Folio.Organize.PdfWriteException or IOException or InvalidOperationException)
        {
            return [];
        }
    }

    private static int[] ReadByteRange(FpdfSignatureT signature)
    {
        int probe = 0;
        var count = (int)fpdf_signature.FPDFSignatureObjGetByteRange(signature, ref probe, 0);
        if (count <= 0) return [];
        var range = new int[count];
        fpdf_signature.FPDFSignatureObjGetByteRange(signature, ref range[0], (uint)count);
        return range;
    }

    private static byte[] ReadContents(FpdfSignatureT signature)
    {
        var length = (int)fpdf_signature.FPDFSignatureObjGetContents(signature, IntPtr.Zero, 0);
        if (length <= 0) return [];
        var data = new byte[length];
        unsafe
        {
            fixed (byte* p = data) fpdf_signature.FPDFSignatureObjGetContents(signature, (IntPtr)p, (uint)length);
        }
        return data;
    }

    private static unsafe string ReadAscii(FpdfSignatureT signature, bool subFilter)
    {
        var length = (int)(subFilter
            ? fpdf_signature.FPDFSignatureObjGetSubFilter(signature, null, 0)
            : fpdf_signature.FPDFSignatureObjGetTime(signature, null, 0));
        if (length <= 1) return "";
        var buffer = new sbyte[length];
        fixed (sbyte* p = buffer)
        {
            if (subFilter) fpdf_signature.FPDFSignatureObjGetSubFilter(signature, p, (uint)length);
            else fpdf_signature.FPDFSignatureObjGetTime(signature, p, (uint)length);
            return new string(p, 0, length - 1);
        }
    }

    public string GetPageText(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, PageCount);
        lock (PdfiumEngine.Sync)
        {
            var page = fpdfview.FPDF_LoadPage(Document, pageIndex);
            if (Native.IsNull(page)) return "";
            var textPage = fpdf_text.FPDFTextLoadPage(page);
            try
            {
                if (Native.IsNull(textPage)) return "";
                var count = fpdf_text.FPDFTextCountChars(textPage);
                if (count <= 0) return "";
                var buffer = new ushort[count + 1];
                var written = fpdf_text.FPDFTextGetText(textPage, 0, count, ref buffer[0]);
                var sb = new StringBuilder(count);
                for (var i = 0; i < Math.Max(0, written - 1); i++)
                {
                    var c = (char)buffer[i];
                    if (c == '\r') continue;
                    sb.Append(c == '\n' || !char.IsControl(c) ? c : ' ');
                }
                return sb.ToString().Trim();
            }
            finally
            {
                if (!Native.IsNull(textPage)) fpdf_text.FPDFTextClosePage(textPage);
                fpdfview.FPDF_ClosePage(page);
            }
        }
    }

    public IReadOnlyList<PdfNote> GetNotes(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, PageCount);
        lock (PdfiumEngine.Sync)
        {
            var page = fpdfview.FPDF_LoadPage(Document, pageIndex);
            if (Native.IsNull(page)) return [];
            try
            {
                _notesHidden.Add(pageIndex);
                return PdfiumNotes.Read(page, hide: true);
            }
            finally
            {
                fpdfview.FPDF_ClosePage(page);
            }
        }
    }

    public PageTextLayout GetTextLayout(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, PageCount);
        lock (PdfiumEngine.Sync)
        {
            var page = fpdfview.FPDF_LoadPage(Document, pageIndex);
            if (Native.IsNull(page)) return PageTextLayout.Empty;
            var textPage = fpdf_text.FPDFTextLoadPage(page);
            try
            {
                if (Native.IsNull(textPage)) return PageTextLayout.Empty;
                var count = fpdf_text.FPDFTextCountChars(textPage);
                if (count <= 0) return PageTextLayout.Empty;
                var pageHeight = fpdfview.FPDF_GetPageHeightF(page);
                var buffer = new ushort[count + 1];
                fpdf_text.FPDFTextGetText(textPage, 0, count, ref buffer[0]);
                var chars = new char[count];
                var boxes = new PageRect[count];
                for (var i = 0; i < count; i++)
                {
                    chars[i] = (char)buffer[i];
                    double left = 0, right = 0, bottom = 0, top = 0;
                    var generated = chars[i] is (char)13 or (char)10;
                    if (!generated && fpdf_text.FPDFTextGetCharBox(textPage, i, ref left, ref right, ref bottom, ref top) != 0 && right >= left && top >= bottom)
                        boxes[i] = new PageRect(left, pageHeight - top, right - left, top - bottom);
                }
                return new PageTextLayout(new string(chars), boxes);
            }
            finally
            {
                if (!Native.IsNull(textPage)) fpdf_text.FPDFTextClosePage(textPage);
                fpdfview.FPDF_ClosePage(page);
            }
        }
    }

    public IReadOnlyList<SearchHit> Search(string text, bool matchCase, CancellationToken cancellationToken = default)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(text)) return hits;
        var needle = new ushort[text.Length + 1];
        for (var i = 0; i < text.Length; i++) needle[i] = text[i];

        for (var pageIndex = 0; pageIndex < PageCount; pageIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // One page per lock so rendering can interleave with a long search.
            lock (PdfiumEngine.Sync)
            {
                SearchPage(pageIndex, needle, matchCase, hits);
            }
        }
        return hits;
    }

    private void SearchPage(int pageIndex, ushort[] needle, bool matchCase, List<SearchHit> hits)
    {
        var page = fpdfview.FPDF_LoadPage(Document, pageIndex);
        if (Native.IsNull(page)) return;
        var textPage = fpdf_text.FPDFTextLoadPage(page);
        try
        {
            if (Native.IsNull(textPage)) return;
            var pageHeight = fpdfview.FPDF_GetPageHeightF(page);
            var charCount = fpdf_text.FPDFTextCountChars(textPage);
            var search = fpdf_text.FPDFTextFindStart(textPage, ref needle[0], matchCase ? SearchMatchCase : 0, 0);
            if (Native.IsNull(search)) return;
            try
            {
                while (fpdf_text.FPDFTextFindNext(search) != 0)
                {
                    var start = fpdf_text.FPDFTextGetSchResultIndex(search);
                    var count = fpdf_text.FPDFTextGetSchCount(search);
                    var rects = new List<PageRect>();
                    var rectCount = fpdf_text.FPDFTextCountRects(textPage, start, count);
                    for (var r = 0; r < rectCount; r++)
                    {
                        double left = 0, top = 0, right = 0, bottom = 0;
                        if (fpdf_text.FPDFTextGetRect(textPage, r, ref left, ref top, ref right, ref bottom) == 0) continue;
                        rects.Add(new PageRect(left, pageHeight - top, right - left, top - bottom));
                    }
                    hits.Add(new SearchHit(pageIndex, rects, Snippet(textPage, start, count, charCount)));
                }
            }
            finally
            {
                fpdf_text.FPDFTextFindClose(search);
            }
        }
        finally
        {
            if (!Native.IsNull(textPage)) fpdf_text.FPDFTextClosePage(textPage);
            fpdfview.FPDF_ClosePage(page);
        }
    }

    private static string Snippet(FpdfTextpageT textPage, int start, int count, int charCount)
    {
        const int context = 32;
        var from = Math.Max(0, start - context);
        var to = Math.Min(charCount, start + count + context);
        var length = to - from;
        if (length <= 0) return "";
        var buffer = new ushort[length + 1];
        var written = fpdf_text.FPDFTextGetText(textPage, from, length, ref buffer[0]);
        var sb = new StringBuilder(length);
        for (var i = 0; i < Math.Max(0, written - 1); i++)
        {
            var c = (char)buffer[i];
            sb.Append(char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c);
        }
        var s = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return (from > 0 ? "…" : "") + s + (to < charCount ? "…" : "");
    }

    /// <summary>Turns "D:20261206143000-05'00'" into "2026-12-06 14:30"; anything else comes back unchanged.</summary>
    internal static string FormatPdfDate(string value)
    {
        var s = value.StartsWith("D:", StringComparison.Ordinal) ? value[2..] : value;
        if (s.Length < 8 || !s[..8].All(char.IsAsciiDigit)) return value;
        var date = $"{s[..4]}-{s[4..6]}-{s[6..8]}";
        return s.Length >= 12 && s[8..12].All(char.IsAsciiDigit) ? $"{date} {s[8..10]}:{s[10..12]}" : date;
    }

    private FpdfDocumentT Document => _doc ?? throw new ObjectDisposedException(nameof(PdfiumDocument));

    public void Dispose()
    {
        lock (PdfiumEngine.Sync)
        {
            if (_doc is null) return;
            if (_form is not null) fpdf_formfill.FPDFDOC_ExitFormFillEnvironment(_form);
            _form = null;
            _formInfo?.Dispose();
            _formInfo = null;
            fpdfview.FPDF_CloseDocument(_doc);
            _doc = null;
            unsafe { NativeMemory.Free((void*)_buffer); }
            _buffer = IntPtr.Zero;
        }
    }
}
