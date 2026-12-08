using System.Runtime.InteropServices;
using PDFiumCore;

namespace Folio.Pdf.Pdfium;

/// <summary>
/// Has PDFium write a complete fresh copy of a PDF. PDFium is far more forgiving than PDFsharp, so a file that
/// PDFsharp rejects (odd syntax, broken cross-references) usually reads fine once PDFium has rewritten it.
/// </summary>
internal static class PdfiumRewriter
{
    private const uint NoIncremental = 2;

    /// <summary>The rewritten file, or null if PDFium can't open or save it either.</summary>
    public static byte[]? Rewrite(byte[] bytes, string? password = null)
    {
        PdfiumEngine.EnsureInitialized();
        var buffer = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            using var output = new MemoryStream(bytes.Length + bytes.Length / 4);
            lock (PdfiumEngine.Sync)
            {
                var doc = fpdfview.FPDF_LoadMemDocument(buffer, bytes.Length, password);
                if (Native.IsNull(doc)) return null;
                try
                {
                    var chunk = Array.Empty<byte>();
                    // Keep the delegate referenced until the save returns: PDFium calls back through it.
                    PDFiumCore.Delegates.Func_int___IntPtr___IntPtr_uint write = (_, data, size) =>
                    {
                        if (size == 0) return 1;
                        if (chunk.Length < size) chunk = new byte[size];
                        Marshal.Copy(data, chunk, 0, (int)size);
                        output.Write(chunk, 0, (int)size);
                        return 1;
                    };
                    using var sink = new FPDF_FILEWRITE_ { Version = 1, WriteBlock = write };
                    var ok = fpdf_save.FPDF_SaveAsCopy(doc, sink, NoIncremental) != 0;
                    GC.KeepAlive(write);
                    if (!ok || output.Length == 0) return null;
                }
                finally
                {
                    fpdfview.FPDF_CloseDocument(doc);
                }
            }
            return output.ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
