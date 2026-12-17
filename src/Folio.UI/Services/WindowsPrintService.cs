using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Folio.Printing;

namespace Folio.Services;

/// <summary>
/// Prints PDFs through Windows GDI (winspool.drv + gdi32.dll), rasterizing each page via PDFium at up to 300 DPI.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPrintService : IPrintService
{
    public static IPrintService CreateForPlatform() =>
        OperatingSystem.IsWindows()
            ? new WindowsPrintService()
            : new NoPrintService("Printing uses Windows print services; it isn't available on this system yet.");

    public bool IsAvailable => true;
    public string UnavailableReason => "";

    public IReadOnlyList<PrinterInfo> GetPrinters()
    {
        var defaultName = GetDefaultPrinterName();
        var flags = PrinterEnumLocal | PrinterEnumConnections;

        EnumPrintersW(flags, null, 2, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0) return [];

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrintersW(flags, null, 2, buffer, needed, out _, out var count) || count == 0)
                return [];

            var results = new List<PrinterInfo>((int)count);
            var structSize = Marshal.SizeOf<PRINTER_INFO_2W>();
            for (var i = 0; i < count; i++)
            {
                var entry = Marshal.PtrToStructure<PRINTER_INFO_2W>(IntPtr.Add(buffer, i * structSize));
                var name = Marshal.PtrToStringUni(entry.pPrinterName);
                if (string.IsNullOrWhiteSpace(name)) continue;

                var port = Marshal.PtrToStringUni(entry.pPortName) ?? "";
                var isDefault = string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase);
                var isOffline = (entry.Attributes & PrinterAttributeWorkOffline) != 0
                                || (entry.Status & PrinterStatusOffline) != 0;
                var supportsDuplex = DeviceCapabilitiesW(name, port, DcDuplex, IntPtr.Zero, IntPtr.Zero) == 1;
                var status = DescribeStatus(entry.Status, isOffline);
                results.Add(new PrinterInfo(name, isDefault, supportsDuplex, isOffline, status));
            }

            return results
                .OrderByDescending(p => p.IsDefault)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public Task PrintAsync(PrintRequest request, IProgress<PrintProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => PrintCore(request, outputFile: null, progress, cancellationToken), cancellationToken);

    /// <summary>Internal overload allowing tests to direct GDI output to a file (e.g. Microsoft Print to PDF) without a prompt.</summary>
    internal void PrintToFile(PrintRequest request, string outputFile, IProgress<PrintProgress>? progress = null, CancellationToken cancellationToken = default) =>
        PrintCore(request, outputFile, progress, cancellationToken);

    private static void PrintCore(PrintRequest request, string? outputFile, IProgress<PrintProgress>? progress, CancellationToken cancellationToken)
    {
        if (request.Pages.Count == 0)
            throw new PrintException("There are no pages to print.");

        var options = request.Options;
        if (string.IsNullOrWhiteSpace(options.PrinterName))
            throw new PrintException("Choose a printer first.");

        var copies = Math.Clamp(options.Copies, 1, 999);

        // If printing collated duplex copies of an odd-length selection, send each copy as its own job
        // so copy 2 starts on a fresh sheet instead of the back of copy 1's last page.
        var splitJobsPerCopy = copies > 1 && options.Collate && options.Duplex != PrintDuplex.Simplex && (request.Pages.Count & 1) == 1;
        var jobCount = splitJobsPerCopy ? copies : 1;
        var pagesPerJob = splitJobsPerCopy ? request.Pages : PrintLayout.ExpandCopies(request.Pages, copies, options.Collate);
        var totalPages = pagesPerJob.Count * jobCount;
        var printedSoFar = 0;

        if (!OpenPrinterW(options.PrinterName, out var hPrinter, IntPtr.Zero))
            throw new PrintException($"Couldn't open printer \"{options.PrinterName}\".");

        var devModePtr = IntPtr.Zero;
        try
        {
            var devModeSize = DocumentPropertiesW(IntPtr.Zero, hPrinter, options.PrinterName, IntPtr.Zero, IntPtr.Zero, 0);
            if (devModeSize > 0)
            {
                devModePtr = Marshal.AllocHGlobal(devModeSize);
                if (DocumentPropertiesW(IntPtr.Zero, hPrinter, options.PrinterName, devModePtr, IntPtr.Zero, DmOutBuffer) < 0)
                {
                    Marshal.FreeHGlobal(devModePtr);
                    devModePtr = IntPtr.Zero;
                }
            }

            if (devModePtr != IntPtr.Zero)
            {
                var firstLandscape = PrintLayout.IsLandscape(pagesPerJob[0].DisplaySize, options.Orientation);
                ConfigureDevMode(hPrinter, options.PrinterName, devModePtr, firstLandscape, options.Duplex, options.ColorMode);
            }

            var hdc = CreateDCW("WINSPOOL", options.PrinterName, null, devModePtr);
            if (hdc == IntPtr.Zero)
                throw new PrintException($"Couldn't start printing on \"{options.PrinterName}\".");

            try
            {
                SetStretchBltMode(hdc, StretchHalftone);
                var currentLandscape = PrintLayout.IsLandscape(pagesPerJob[0].DisplaySize, options.Orientation);

                for (var job = 0; job < jobCount; job++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var docInfo = new DOCINFOW
                    {
                        cbSize = Marshal.SizeOf<DOCINFOW>(),
                        lpszDocName = string.IsNullOrWhiteSpace(request.DocumentName) ? "Folio Document" : request.DocumentName,
                        lpszOutput = outputFile,
                    };

                    var jobId = StartDocW(hdc, ref docInfo);
                    if (jobId <= 0)
                    {
                        var err = Marshal.GetLastWin32Error();
                        if (err == ErrorCancelled) throw new OperationCanceledException(cancellationToken);
                        throw new PrintException($"The printer \"{options.PrinterName}\" couldn't start the print job (error {err}).");
                    }

                    var docStarted = true;
                    try
                    {
                        foreach (var page in pagesPerJob)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            var wantLandscape = PrintLayout.IsLandscape(page.DisplaySize, options.Orientation);
                            if (devModePtr != IntPtr.Zero && wantLandscape != currentLandscape)
                            {
                                ConfigureDevMode(hPrinter, options.PrinterName, devModePtr, wantLandscape, options.Duplex, options.ColorMode);
                                ResetDCW(hdc, devModePtr);
                                SetStretchBltMode(hdc, StretchHalftone);
                                currentLandscape = wantLandscape;
                            }

                            var printableW = GetDeviceCaps(hdc, HorzRes);
                            var printableH = GetDeviceCaps(hdc, VertRes);
                            var dpiX = Math.Max(72, GetDeviceCaps(hdc, LogPixelsX));
                            var dpiY = Math.Max(72, GetDeviceCaps(hdc, LogPixelsY));

                            var dest = PrintLayout.ComputeDestinationRect(page.DisplaySize, printableW, printableH, dpiX, dpiY, options.Scale);
                            var renderSize = PrintLayout.ComputeRenderSize(dest.Width, dest.Height, dpiX, dpiY, maxDpi: 300);
                            var rendered = request.Document.Render(page.SourceIndex, renderSize.Width, renderSize.Height, page.QuarterTurns);
                            if (options.ColorMode == PrintColorMode.Grayscale)
                                PrintLayout.ConvertBgraToGrayscale(rendered.Pixels);

                            cancellationToken.ThrowIfCancellationRequested();

                            if (StartPage(hdc) <= 0)
                                throw new PrintException($"Couldn't send page {printedSoFar + 1} to \"{options.PrinterName}\".");

                            try
                            {
                                DrawBitmap(hdc, rendered.Pixels, rendered.Width, rendered.Height, dest);
                            }
                            finally
                            {
                                EndPage(hdc);
                            }

                            printedSoFar++;
                            progress?.Report(new PrintProgress(printedSoFar, totalPages));
                        }

                        EndDoc(hdc);
                        docStarted = false;
                    }
                    finally
                    {
                        if (docStarted) AbortDoc(hdc);
                    }
                }
            }
            finally
            {
                DeleteDC(hdc);
            }
        }
        finally
        {
            if (devModePtr != IntPtr.Zero) Marshal.FreeHGlobal(devModePtr);
            ClosePrinter(hPrinter);
        }
    }

    private static void ConfigureDevMode(IntPtr hPrinter, string printerName, IntPtr devModePtr, bool landscape, PrintDuplex duplex, PrintColorMode colorMode)
    {
        var fields = (uint)Marshal.ReadInt32(devModePtr, DevModeFieldsOffset);
        fields |= DmOrientation | DmCopies | DmColor | DmDuplex;
        Marshal.WriteInt32(devModePtr, DevModeFieldsOffset, unchecked((int)fields));
        Marshal.WriteInt16(devModePtr, DevModeOrientationOffset, landscape ? DmOrientLandscape : DmOrientPortrait);
        Marshal.WriteInt16(devModePtr, DevModeCopiesOffset, 1);
        Marshal.WriteInt16(devModePtr, DevModeColorOffset, colorMode == PrintColorMode.Grayscale ? DmColorMonochrome : DmColorColor);
        Marshal.WriteInt16(devModePtr, DevModeDuplexOffset, duplex switch
        {
            PrintDuplex.LongEdge => DmDupVertical,
            PrintDuplex.ShortEdge => DmDupHorizontal,
            _ => DmDupSimplex,
        });
        DocumentPropertiesW(IntPtr.Zero, hPrinter, printerName, devModePtr, devModePtr, DmInBuffer | DmOutBuffer);
    }

    private static unsafe void DrawBitmap(IntPtr hdc, byte[] bgraPixels, int srcWidth, int srcHeight, PrintRect dest)
    {
        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = srcWidth,
            biHeight = -srcHeight, // negative = top-down DIB matching PDFium's BGRA layout
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BiRgb,
            biSizeImage = (uint)bgraPixels.Length,
        };

        fixed (byte* p = bgraPixels)
        {
            StretchDIBits(
                hdc,
                dest.X, dest.Y, dest.Width, dest.Height,
                0, 0, srcWidth, srcHeight,
                (IntPtr)p, ref bmi, DibRgbColors, SrcCopy);
        }
    }

    private static string GetDefaultPrinterName()
    {
        uint len = 0;
        GetDefaultPrinterW(null, ref len);
        if (len == 0) return "";
        var sb = new StringBuilder((int)len);
        return GetDefaultPrinterW(sb, ref len) ? sb.ToString() : "";
    }

    private static string DescribeStatus(uint status, bool isOffline)
    {
        if (isOffline) return "Offline";
        if ((status & PrinterStatusPaused) != 0) return "Paused";
        if ((status & PrinterStatusPaperOut) != 0) return "Out of paper";
        if ((status & PrinterStatusPaperJam) != 0) return "Paper jam";
        if ((status & PrinterStatusError) != 0) return "Error";
        return "Ready";
    }

    // ---- Win32 constants & interop -------------------------------------------------------------------------

    private const uint PrinterEnumLocal = 0x00000002;
    private const uint PrinterEnumConnections = 0x00000004;
    private const uint PrinterAttributeWorkOffline = 0x00000400;
    private const uint PrinterStatusPaused = 0x00000001;
    private const uint PrinterStatusError = 0x00000002;
    private const uint PrinterStatusPaperJam = 0x00000008;
    private const uint PrinterStatusPaperOut = 0x00000010;
    private const uint PrinterStatusOffline = 0x00000080;

    private const short DcDuplex = 7;
    private const int DmOutBuffer = 2;
    private const int DmInBuffer = 8;

    private const int DevModeFieldsOffset = 72;
    private const int DevModeOrientationOffset = 76;
    private const int DevModeCopiesOffset = 86;
    private const int DevModeColorOffset = 92;
    private const int DevModeDuplexOffset = 94;

    private const uint DmOrientation = 0x00000001;
    private const uint DmCopies = 0x00000100;
    private const uint DmColor = 0x00000800;
    private const uint DmDuplex = 0x00001000;
    private const short DmOrientPortrait = 1;
    private const short DmOrientLandscape = 2;
    private const short DmColorMonochrome = 1;
    private const short DmColorColor = 2;
    private const short DmDupSimplex = 1;
    private const short DmDupVertical = 2;
    private const short DmDupHorizontal = 3;

    private const int HorzRes = 8;
    private const int VertRes = 10;
    private const int LogPixelsX = 88;
    private const int LogPixelsY = 90;
    private const int StretchHalftone = 4;
    private const uint BiRgb = 0;
    private const uint DibRgbColors = 0;
    private const uint SrcCopy = 0x00CC0020;
    private const int ErrorCancelled = 1223;

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTER_INFO_2W
    {
        public IntPtr pServerName;
        public IntPtr pPrinterName;
        public IntPtr pShareName;
        public IntPtr pPortName;
        public IntPtr pDriverName;
        public IntPtr pComment;
        public IntPtr pLocation;
        public IntPtr pDevMode;
        public IntPtr pSepFile;
        public IntPtr pPrintProcessor;
        public IntPtr pDatatype;
        public IntPtr pParameters;
        public IntPtr pSecurityDescriptor;
        public uint Attributes;
        public uint Priority;
        public uint DefaultPriority;
        public uint StartTime;
        public uint UntilTime;
        public uint Status;
        public uint cJobs;
        public uint AveragePPM;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        public int cbSize;
        public string? lpszDocName;
        public string? lpszOutput;
        public string? lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumPrintersW(
        uint flags, string? name, uint level, IntPtr pPrinterEnum, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDefaultPrinterW(StringBuilder? pszBuffer, ref uint pcchBuffer);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int DocumentPropertiesW(
        IntPtr hwnd, IntPtr hPrinter, string pDeviceName, IntPtr pDevModeOutput, IntPtr pDevModeInput, int fMode);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int DeviceCapabilitiesW(
        string pDevice, string pPort, short fwCapability, IntPtr pOutput, IntPtr pDevMode);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDCW(string lpszDriver, string lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr ResetDCW(IntPtr hdc, IntPtr lpInitData);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDocW(IntPtr hdc, ref DOCINFOW lpdi);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int EndDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int AbortDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int StartPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int EndPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int StretchDIBits(
        IntPtr hdc,
        int xDest, int yDest, int destWidth, int destHeight,
        int xSrc, int ySrc, int srcWidth, int srcHeight,
        IntPtr lpBits, ref BITMAPINFOHEADER lpbmi, uint iUsage, uint rop);
}
