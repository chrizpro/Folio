using System.Runtime.InteropServices;
using Folio.Documents;
using Folio.Organize;
using PDFiumCore;

namespace Folio.Pdf.Pdfium;

/// <summary>
/// Reads and writes notes as PDF annotations: Highlight (subtype 9) for highlighted text and Text (subtype 1) for
/// sticky-note comments. Replies (annotations with /IRT) and other markup are left alone. Call under
/// <see cref="PdfiumEngine.Sync"/>.
/// </summary>
internal static class PdfiumNotes
{
    private const int SubtypeText = 1;
    private const int SubtypeHighlight = 9;
    private const int FlagHidden = 2;
    private const int FlagPrint = 4;

    private static bool IsNote(FpdfAnnotationT annot)
    {
        var subtype = fpdf_annot.FPDFAnnotGetSubtype(annot);
        return subtype is SubtypeText or SubtypeHighlight && fpdf_annot.FPDFAnnotHasKey(annot, "IRT") == 0;
    }

    /// <summary>The page's notes. With <paramref name="hide"/> they are also marked hidden (in memory) so PDFium's
    /// render leaves them to Folio, which draws them itself.</summary>
    public static List<PdfNote> Read(FpdfPageT page, bool hide)
    {
        var notes = new List<PdfNote>();
        var height = fpdfview.FPDF_GetPageHeightF(page);
        var count = fpdf_annot.FPDFPageGetAnnotCount(page);
        for (var i = 0; i < count; i++)
        {
            var annot = fpdf_annot.FPDFPageGetAnnot(page, i);
            if (Native.IsNull(annot)) continue;
            try
            {
                if (!IsNote(annot)) continue;
                if (hide) fpdf_annot.FPDFAnnotSetFlags(annot, fpdf_annot.FPDFAnnotGetFlags(annot) | FlagHidden);
                var kind = fpdf_annot.FPDFAnnotGetSubtype(annot) == SubtypeHighlight ? NoteKind.Highlight : NoteKind.Comment;
                var rects = new List<PageRect>();
                if (kind == NoteKind.Highlight)
                {
                    var quads = (int)Math.Min(1000, fpdf_annot.FPDFAnnotCountAttachmentPoints(annot));
                    for (var q = 0; q < quads; q++)
                    {
                        using var quad = new FS_QUADPOINTSF();
                        if (fpdf_annot.FPDFAnnotGetAttachmentPoints(annot, (ulong)q, quad) == 0) continue;
                        var xs = new[] { quad.X1, quad.X2, quad.X3, quad.X4 };
                        var ys = new[] { quad.Y1, quad.Y2, quad.Y3, quad.Y4 };
                        rects.Add(new PageRect(xs.Min(), height - ys.Max(), xs.Max() - xs.Min(), ys.Max() - ys.Min()));
                    }
                }
                if (rects.Count == 0)
                {
                    using var r = new FS_RECTF_();
                    if (fpdf_annot.FPDFAnnotGetRect(annot, r) != 0)
                    {
                        var top = Math.Max(r.Top, r.Bottom);
                        var bottom = Math.Min(r.Top, r.Bottom);
                        rects.Add(new PageRect(Math.Min(r.Left, r.Right), height - top, Math.Abs(r.Right - r.Left), top - bottom));
                    }
                }
                if (rects.Count == 0) continue;
                uint red = 0, green = 0, blue = 0, alpha = 0;
                var color = fpdf_annot.FPDFAnnotGetColor(annot, FPDFANNOT_COLORTYPE.FPDFANNOT_COLORTYPE_Color, ref red, ref green, ref blue, ref alpha) != 0
                    ? SnapToPreset(red, green, blue)
                    : PdfNote.Yellow;
                notes.Add(new PdfNote(kind, rects, GetString(annot, "Contents"), GetString(annot, "T"),
                    PdfNote.ParsePdfDate(GetString(annot, "M")), color));
            }
            finally
            {
                fpdf_annot.FPDFPageCloseAnnot(annot);
            }
        }
        return notes;
    }

    /// <summary>Removes the page's notes (and their pop-up windows), then adds <paramref name="notes"/>.</summary>
    public static void Replace(FpdfPageT page, IReadOnlyList<PdfNote> notes)
    {
        var remove = new SortedSet<int>();
        var count = fpdf_annot.FPDFPageGetAnnotCount(page);
        for (var i = 0; i < count; i++)
        {
            var annot = fpdf_annot.FPDFPageGetAnnot(page, i);
            if (Native.IsNull(annot)) continue;
            try
            {
                if (!IsNote(annot)) continue;
                remove.Add(i);
                var popup = fpdf_annot.FPDFAnnotGetLinkedAnnot(annot, "Popup");
                if (!Native.IsNull(popup))
                {
                    var index = fpdf_annot.FPDFPageGetAnnotIndex(page, popup);
                    if (index >= 0) remove.Add(index);
                    fpdf_annot.FPDFPageCloseAnnot(popup);
                }
            }
            finally
            {
                fpdf_annot.FPDFPageCloseAnnot(annot);
            }
        }
        foreach (var index in remove.Reverse()) fpdf_annot.FPDFPageRemoveAnnot(page, index);

        var height = fpdfview.FPDF_GetPageHeightF(page);
        foreach (var note in notes) Add(page, height, note);
    }

    private static void Add(FpdfPageT page, float height, PdfNote note)
    {
        if (note.Rects.Count == 0) return;
        var annot = fpdf_annot.FPDFPageCreateAnnot(page, note.Kind == NoteKind.Highlight ? SubtypeHighlight : SubtypeText);
        if (Native.IsNull(annot)) throw new InvalidOperationException("PDFium couldn't add a note to the page.");
        try
        {
            var (r, g, b) = ParseColor(note.Color);
            fpdf_annot.FPDFAnnotSetColor(annot, FPDFANNOT_COLORTYPE.FPDFANNOT_COLORTYPE_Color, r, g, b, 255);
            if (note.Kind == NoteKind.Highlight)
            {
                foreach (var rect in note.Rects)
                {
                    using var quad = new FS_QUADPOINTSF
                    {
                        // Upper-left, upper-right, lower-left, lower-right, in PDF space (y up).
                        X1 = (float)rect.X, Y1 = (float)(height - rect.Y),
                        X2 = (float)(rect.X + rect.Width), Y2 = (float)(height - rect.Y),
                        X3 = (float)rect.X, Y3 = (float)(height - rect.Y - rect.Height),
                        X4 = (float)(rect.X + rect.Width), Y4 = (float)(height - rect.Y - rect.Height),
                    };
                    fpdf_annot.FPDFAnnotAppendAttachmentPoints(annot, quad);
                }
            }
            var left = note.Rects.Min(x => x.X);
            var top = note.Rects.Min(x => x.Y);
            var right = note.Rects.Max(x => x.X + x.Width);
            var bottom = note.Rects.Max(x => x.Y + x.Height);
            using (var box = new FS_RECTF_ { Left = (float)left, Top = (float)(height - top), Right = (float)right, Bottom = (float)(height - bottom) })
                fpdf_annot.FPDFAnnotSetRect(annot, box);
            SetString(annot, "Contents", note.Text);
            if (note.Author.Length > 0) SetString(annot, "T", note.Author);
            SetString(annot, "M", PdfNote.ToPdfDate(note.Modified ?? DateTimeOffset.UtcNow));
            fpdf_annot.FPDFAnnotSetFlags(annot, FlagPrint);
        }
        finally
        {
            fpdf_annot.FPDFPageCloseAnnot(annot);
        }
    }

    /// <summary>PDF stores colours as fractions, so Folio's own colours come back a shade off; snap them back.</summary>
    private static string SnapToPreset(uint r, uint g, uint b)
    {
        foreach (var preset in PdfNote.Colors)
        {
            var (pr, pg, pb) = ParseColor(preset);
            if (Math.Abs((int)pr - (int)r) <= 2 && Math.Abs((int)pg - (int)g) <= 2 && Math.Abs((int)pb - (int)b) <= 2) return preset;
        }
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static (uint R, uint G, uint B) ParseColor(string hex)
    {
        var h = (hex ?? "").TrimStart('#');
        if (h.Length != 6 || !uint.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)) return (0xFF, 0xD8, 0x4D);
        return ((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
    }

    private static string GetString(FpdfAnnotationT annot, string key)
    {
        ushort probe = 0;
        var bytes = fpdf_annot.FPDFAnnotGetStringValue(annot, key, ref probe, 0);
        if (bytes <= 2) return "";
        var buffer = new ushort[bytes / 2];
        fpdf_annot.FPDFAnnotGetStringValue(annot, key, ref buffer[0], bytes);
        var length = Array.IndexOf(buffer, (ushort)0);
        if (length < 0) length = buffer.Length;
        var chars = new char[length];
        for (var i = 0; i < length; i++) chars[i] = (char)buffer[i];
        return new string(chars);
    }

    private static void SetString(FpdfAnnotationT annot, string key, string value)
    {
        var buffer = new ushort[value.Length + 1];
        for (var i = 0; i < value.Length; i++) buffer[i] = value[i];
        fpdf_annot.FPDFAnnotSetStringValue(annot, key, ref buffer[0]);
    }
}

/// <summary>Writes notes into a copy of a PDF with PDFium.</summary>
/// <remarks>
/// A full rewrite: PDFium's incremental save doesn't record changes to existing pages, so it can't append notes.
/// Like any other edit, that means saving notes into a signed file invalidates its signatures.
/// </remarks>
public sealed class PdfiumNoteWriter : INoteWriter
{
    private const uint NoIncremental = 2;

    public void Write(string source, IReadOnlyDictionary<int, IReadOnlyList<PdfNote>> notesByPage, string output)
    {
        PdfiumEngine.EnsureInitialized();
        var bytes = File.ReadAllBytes(source);
        var buffer = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            lock (PdfiumEngine.Sync)
            {
                var doc = fpdfview.FPDF_LoadMemDocument(buffer, bytes.Length, null);
                if (Native.IsNull(doc)) throw new PdfWriteException($"\"{Path.GetFileName(source)}\" couldn't be opened to save its notes.");
                try
                {
                    var pages = fpdfview.FPDF_GetPageCount(doc);
                    foreach (var (index, notes) in notesByPage)
                    {
                        if (index < 0 || index >= pages) continue;
                        var page = fpdfview.FPDF_LoadPage(doc, index);
                        if (Native.IsNull(page)) throw new PdfWriteException($"Page {index + 1} couldn't be loaded to save its notes.");
                        try
                        {
                            PdfiumNotes.Replace(page, notes);
                        }
                        finally
                        {
                            fpdfview.FPDF_ClosePage(page);
                        }
                    }
                    Save(doc, output);
                }
                finally
                {
                    fpdfview.FPDF_CloseDocument(doc);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void Save(FpdfDocumentT doc, string output)
    {
        var temp = output + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var chunk = Array.Empty<byte>();
            // Keep the delegate referenced until the save returns: PDFium calls back through it.
            PDFiumCore.Delegates.Func_int___IntPtr___IntPtr_uint write = (_, data, size) =>
            {
                if (size == 0) return 1;
                if (chunk.Length < size) chunk = new byte[size];
                Marshal.Copy(data, chunk, 0, (int)size);
                file.Write(chunk, 0, (int)size);
                return 1;
            };
            using var sink = new FPDF_FILEWRITE_ { Version = 1, WriteBlock = write };
            var ok = fpdf_save.FPDF_SaveAsCopy(doc, sink, NoIncremental) != 0;
            GC.KeepAlive(write);
            if (!ok) throw new PdfWriteException("PDFium couldn't save the notes.");
        }
        File.Move(temp, output, overwrite: true);
    }
}
