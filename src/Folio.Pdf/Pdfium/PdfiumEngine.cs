using System.Runtime.InteropServices;
using Folio.Documents;
using PDFiumCore;

namespace Folio.Pdf.Pdfium;

/// <summary>
/// Opens PDFs with PDFium. PDFium is not thread-safe, so every call into it, across all documents, holds
/// <see cref="Sync"/>.
/// </summary>
public sealed class PdfiumEngine : IPdfEngine
{
    internal static readonly Lock Sync = new();
    private static bool s_initialized;

    internal static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (s_initialized) return;
            fpdfview.FPDF_InitLibrary();
            s_initialized = true;
        }
    }

    /// <summary>Loads PDFium ahead of the first document (the splash screen calls this).</summary>
    public static void Warmup() => EnsureInitialized();

    public IPdfDocument Open(string path, string? password = null)
    {
        if (!File.Exists(path))
            throw new PdfOpenException(PdfOpenError.NotFound, path, $"\"{Path.GetFileName(path)}\" doesn't exist.");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new PdfOpenException(PdfOpenError.NotFound, path, $"Couldn't read \"{Path.GetFileName(path)}\": {e.Message}", e);
        }

        EnsureInitialized();

        // The document is loaded from a native copy of the file so the file itself is never locked (Save can
        // overwrite it) and non-ASCII paths never reach PDFium. The buffer lives as long as the document.
        var buffer = (IntPtr)0;
        unsafe
        {
            buffer = (IntPtr)NativeMemory.Alloc((nuint)Math.Max(1, bytes.Length));
        }
        Marshal.Copy(bytes, 0, buffer, bytes.Length);

        FpdfDocumentT? doc;
        uint error;
        lock (Sync)
        {
            doc = fpdfview.FPDF_LoadMemDocument(buffer, bytes.Length, password);
            error = Native.IsNull(doc) ? fpdfview.FPDF_GetLastError() : 0;
        }

        if (Native.IsNull(doc))
        {
            unsafe { NativeMemory.Free((void*)buffer); }
            var name = Path.GetFileName(path);
            throw error switch
            {
                3 => new PdfOpenException(PdfOpenError.BadFormat, path, $"\"{name}\" isn't a PDF, or it is damaged."),
                4 => new PdfOpenException(PdfOpenError.PasswordRequired, path, $"\"{name}\" is password-protected."),
                5 => new PdfOpenException(PdfOpenError.UnsupportedSecurity, path, $"\"{name}\" uses a security handler Folio can't open."),
                2 => new PdfOpenException(PdfOpenError.NotFound, path, $"Couldn't open \"{name}\"."),
                _ => new PdfOpenException(PdfOpenError.Unknown, path, $"Couldn't open \"{name}\" (PDFium error {error})."),
            };
        }

        return new PdfiumDocument(path, bytes.LongLength, doc!, buffer);
    }
}

internal static class Native
{
    public static bool IsNull(FpdfDocumentT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfPageT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfBitmapT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfBookmarkT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfDestT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfTextpageT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfSchhandleT? h) => h is null || h.__Instance == IntPtr.Zero;
    public static bool IsNull(FpdfAnnotationT? h) => h is null || h.__Instance == IntPtr.Zero;

    /// <summary>Reads a UTF-16LE string through PDFium's "ask for the length, then fill a buffer" pattern.</summary>
    public static string ReadUtf16(Func<IntPtr, uint, uint> read)
    {
        var bytes = read(IntPtr.Zero, 0);
        if (bytes <= 2) return "";
        var buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            read(buffer, bytes);
            return Marshal.PtrToStringUni(buffer, (int)(bytes / 2) - 1) ?? "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
