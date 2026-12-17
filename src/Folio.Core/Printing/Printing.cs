using Folio.Documents;
using Folio.Organize;

namespace Folio.Printing;

/// <summary>Prints open PDFs through the system's printers.</summary>
public interface IPrintService
{
    bool IsAvailable { get; }
    string UnavailableReason { get; }

    /// <summary>Installed printers, default first.</summary>
    IReadOnlyList<PrinterInfo> GetPrinters();

    /// <exception cref="PrintException">The printer couldn't be opened or rejected the job.</exception>
    Task PrintAsync(PrintRequest request, IProgress<PrintProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>Fallback when printing isn't supported on the current OS.</summary>
public sealed class NoPrintService(string reason) : IPrintService
{
    public bool IsAvailable => false;
    public string UnavailableReason { get; } = reason;
    public IReadOnlyList<PrinterInfo> GetPrinters() => [];

    public Task PrintAsync(PrintRequest request, IProgress<PrintProgress>? progress = null, CancellationToken cancellationToken = default) =>
        throw new PrintException(UnavailableReason);
}

public sealed record PrinterInfo(
    string Name,
    bool IsDefault,
    bool SupportsDuplex,
    bool IsOffline,
    string Status);

public enum PrintPageSelection
{
    All,
    Current,
    Selected,
    Custom,
}

public enum PrintScaleMode
{
    Fit,
    ShrinkOversized,
    ActualSize,
}

public enum PrintOrientation
{
    Auto,
    Portrait,
    Landscape,
}

public enum PrintDuplex
{
    Simplex,
    LongEdge,
    ShortEdge,
}

public enum PrintColorMode
{
    Color,
    Grayscale,
}

public sealed record PrintOptions(
    string PrinterName,
    IReadOnlyList<int> PagePositions,
    int Copies = 1,
    bool Collate = true,
    PrintScaleMode Scale = PrintScaleMode.Fit,
    PrintOrientation Orientation = PrintOrientation.Auto,
    PrintDuplex Duplex = PrintDuplex.Simplex,
    PrintColorMode ColorMode = PrintColorMode.Color);

/// <summary>One page to print: which source page in the PDF, its extra clockwise rotation, and its displayed size in points.</summary>
public readonly record struct PrintPageSpec(int SourceIndex, int QuarterTurns, PageSize DisplaySize);

public sealed record PrintRequest(
    string DocumentName,
    IPdfDocument Document,
    IReadOnlyList<PrintPageSpec> Pages,
    PrintOptions Options);

public readonly record struct PrintProgress(int CurrentPage, int TotalPages);

public readonly record struct PrintRect(int X, int Y, int Width, int Height);

public readonly record struct PixelSize(int Width, int Height);

public sealed class PrintException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Pure page-selection, copy-ordering, orientation and scaling math for printing.</summary>
public static class PrintLayout
{
    /// <summary>Resolves which zero-based page positions to print.</summary>
    public static bool TryResolvePages(
        PrintPageSelection selection,
        int pageCount,
        int currentPageIndex,
        IReadOnlyList<int> selectedPositions,
        string customRange,
        out IReadOnlyList<int> positions,
        out string? error)
    {
        if (pageCount < 1)
        {
            positions = [];
            error = "This document has no pages.";
            return false;
        }

        switch (selection)
        {
            case PrintPageSelection.All:
                positions = Enumerable.Range(0, pageCount).ToList();
                error = null;
                return true;

            case PrintPageSelection.Current:
                var current = Math.Clamp(currentPageIndex, 0, pageCount - 1);
                positions = [current];
                error = null;
                return true;

            case PrintPageSelection.Selected:
                var valid = selectedPositions.Where(i => i >= 0 && i < pageCount).Distinct().Order().ToList();
                if (valid.Count == 0)
                {
                    positions = [];
                    error = "Select one or more pages in the Pages panel first.";
                    return false;
                }
                positions = valid;
                error = null;
                return true;

            case PrintPageSelection.Custom:
                if (!PageRangeParser.TryParse(customRange, pageCount, out var ranges, out error))
                {
                    positions = [];
                    return false;
                }
                var list = new List<int>();
                foreach (var range in ranges)
                    for (var i = range.Start; i <= range.End; i++)
                        list.Add(i);
                positions = list;
                return true;

            default:
                positions = [];
                error = "Choose which pages to print.";
                return false;
        }
    }

    /// <summary>Expands a page sequence for <paramref name="copies"/>, either collated (1,2,3, 1,2,3) or uncollated (1,1, 2,2, 3,3).</summary>
    public static IReadOnlyList<T> ExpandCopies<T>(IReadOnlyList<T> pages, int copies, bool collate)
    {
        if (pages.Count == 0 || copies <= 1) return pages;
        var result = new List<T>(pages.Count * copies);
        if (collate)
        {
            for (var c = 0; c < copies; c++)
                result.AddRange(pages);
        }
        else
        {
            foreach (var page in pages)
                for (var c = 0; c < copies; c++)
                    result.Add(page);
        }
        return result;
    }

    /// <summary>Returns true when the paper should be oriented landscape for this page.</summary>
    public static bool IsLandscape(PageSize pagePoints, PrintOrientation orientation) => orientation switch
    {
        PrintOrientation.Portrait => false,
        PrintOrientation.Landscape => true,
        _ => pagePoints.Width > pagePoints.Height,
    };

    /// <summary>Computes where the page is drawn inside the printer's printable area (in device pixels), centered.</summary>
    public static PrintRect ComputeDestinationRect(
        PageSize pagePoints,
        int printableWidthPx,
        int printableHeightPx,
        double dpiX,
        double dpiY,
        PrintScaleMode scaleMode)
    {
        var pw = Math.Max(1, printableWidthPx);
        var ph = Math.Max(1, printableHeightPx);
        var actualW = Math.Max(1.0, pagePoints.Width / 72.0 * dpiX);
        var actualH = Math.Max(1.0, pagePoints.Height / 72.0 * dpiY);

        double drawW, drawH;
        switch (scaleMode)
        {
            case PrintScaleMode.ActualSize:
                drawW = actualW;
                drawH = actualH;
                break;

            case PrintScaleMode.ShrinkOversized:
                if (actualW <= pw && actualH <= ph)
                {
                    drawW = actualW;
                    drawH = actualH;
                }
                else
                {
                    var factor = Math.Min(pw / actualW, ph / actualH);
                    drawW = actualW * factor;
                    drawH = actualH * factor;
                }
                break;

            default: // Fit
            {
                var factor = Math.Min(pw / actualW, ph / actualH);
                drawW = actualW * factor;
                drawH = actualH * factor;
                break;
            }
        }

        var w = Math.Max(1, (int)Math.Round(drawW));
        var h = Math.Max(1, (int)Math.Round(drawH));
        var x = (int)Math.Round((pw - w) / 2.0);
        var y = (int)Math.Round((ph - h) / 2.0);
        return new PrintRect(x, y, w, h);
    }

    /// <summary>
    /// Computes the rasterization size for PDFium, capping effective DPI at <paramref name="maxDpi"/> so
    /// 1200+ DPI printers don't allocate huge bitmaps while keeping text and graphics sharp.
    /// </summary>
    public static PixelSize ComputeRenderSize(int destWidthPx, int destHeightPx, double dpiX, double dpiY, int maxDpi = 300)
    {
        var scaleX = dpiX > maxDpi ? maxDpi / dpiX : 1.0;
        var scaleY = dpiY > maxDpi ? maxDpi / dpiY : 1.0;
        var scale = Math.Min(scaleX, scaleY);
        var w = Math.Max(1, (int)Math.Round(destWidthPx * scale));
        var h = Math.Max(1, (int)Math.Round(destHeightPx * scale));
        return new PixelSize(w, h);
    }

    /// <summary>Converts a 32-bit BGRA pixel buffer to grayscale in place (Rec. 709 luminance).</summary>
    public static void ConvertBgraToGrayscale(byte[] bgraPixels)
    {
        for (var i = 0; i + 3 < bgraPixels.Length; i += 4)
        {
            var b = bgraPixels[i];
            var g = bgraPixels[i + 1];
            var r = bgraPixels[i + 2];
            var y = (byte)((r * 54 + g * 183 + b * 19 + 128) >> 8);
            bgraPixels[i] = y;
            bgraPixels[i + 1] = y;
            bgraPixels[i + 2] = y;
        }
    }
}
