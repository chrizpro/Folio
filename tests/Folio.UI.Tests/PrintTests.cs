using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.Pdf.Pdfium;
using Folio.PdfTests;
using Folio.Printing;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

public sealed class FakePrinter : IPrintService
{
    public bool IsAvailable { get; set; } = true;
    public string UnavailableReason { get; set; } = "Printing unavailable.";
    public List<PrinterInfo> Printers { get; } =
    [
        new("Office LaserJet", IsDefault: true, SupportsDuplex: true, IsOffline: false, Status: "Ready"),
        new("Microsoft Print to PDF", IsDefault: false, SupportsDuplex: false, IsOffline: false, Status: "Ready"),
    ];

    public List<PrintRequest> Requests { get; } = [];
    public Exception? ThrowOnPrint { get; set; }

    public IReadOnlyList<PrinterInfo> GetPrinters() => Printers.ToList();

    public Task PrintAsync(PrintRequest request, IProgress<PrintProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (ThrowOnPrint is not null) throw ThrowOnPrint;
        Requests.Add(request);
        var total = request.Pages.Count * Math.Clamp(request.Options.Copies, 1, 999);
        for (var i = 1; i <= total; i++)
            progress?.Report(new PrintProgress(i, total));
        return Task.CompletedTask;
    }
}

public sealed class PrintTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeCertificates _certificates = new();
    private readonly FakePrinter _printer = new();
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public PrintTests()
    {
        _vm = new MainWindowViewModel(
            FolioServices.CreateDefault() with { Certificates = _certificates, Printer = _printer },
            _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private string Sample(string name = "print-sample.pdf") => MiniPdf.Write(_dir.File(name),
        [new("Page one"), new("Page two", 792, 612), new("Page three")],
        title: "Print Sample");

    private async Task Settle()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            await Task.Delay(5);
        }
    }

    [AvaloniaFact]
    public async Task PrintCommand_requires_an_open_document()
    {
        Assert.False(_vm.PrintCommand.CanExecute(null));

        await _vm.OpenFilesAsync([Sample()]);
        await Settle();

        Assert.True(_vm.PrintCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task PrintCommand_prints_current_page_order_and_rotations()
    {
        await _vm.OpenFilesAsync([Sample()]);
        await Settle();
        var doc = _vm.ActiveDocument!;

        // Rotate page 1 clockwise and move page 1 down so printed order differs from source PDF.
        doc.RotatePages(+1);
        doc.MovePages(+1);

        _dialogs.PrintAnswers.Enqueue(new PrintOptions(
            PrinterName: "Office LaserJet",
            PagePositions: [0, 1],
            Copies: 2,
            Collate: true,
            Scale: PrintScaleMode.Fit,
            Orientation: PrintOrientation.Auto,
            Duplex: PrintDuplex.LongEdge));

        await _vm.PrintCommand.ExecuteAsync(null);
        await Settle();

        Assert.Single(_dialogs.PrintContexts);
        Assert.Equal("print-sample.pdf", _dialogs.PrintContexts[0].DocumentName);
        Assert.Equal(3, _dialogs.PrintContexts[0].PageCount);

        var request = Assert.Single(_printer.Requests);
        Assert.Equal(2, request.Pages.Count);
        // Position 0 is now source page 1 (landscape, unrotated); position 1 is source page 0 (rotated 90°).
        Assert.Equal(1, request.Pages[0].SourceIndex);
        Assert.Equal(0, request.Pages[0].QuarterTurns);
        Assert.Equal(0, request.Pages[1].SourceIndex);
        Assert.Equal(1, request.Pages[1].QuarterTurns);
        Assert.Equal("Sent 4 pages to Office LaserJet", _vm.StatusMessage);
    }

    [AvaloniaFact]
    public async Task PrintCommand_reports_errors_and_cancellations_cleanly()
    {
        await _vm.OpenFilesAsync([Sample()]);
        await Settle();

        _printer.ThrowOnPrint = new PrintException("Printer is offline.");
        _dialogs.PrintAnswers.Enqueue(new PrintOptions("Office LaserJet", [0]));
        await _vm.PrintCommand.ExecuteAsync(null);

        Assert.Contains(_dialogs.Messages, m => m.Contains("Printer is offline."));

        _printer.ThrowOnPrint = new OperationCanceledException();
        _dialogs.PrintAnswers.Enqueue(new PrintOptions("Office LaserJet", [0]));
        await _vm.PrintCommand.ExecuteAsync(null);

        Assert.Equal("Printing cancelled", _vm.StatusMessage);
    }

    [AvaloniaFact]
    public async Task PrintCommand_warns_when_no_printers_installed()
    {
        _printer.Printers.Clear();
        await _vm.OpenFilesAsync([Sample()]);
        await Settle();

        await _vm.PrintCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.PrintContexts);
        Assert.Contains(_dialogs.Messages, m => m.Contains("No printers found"));
    }

    [AvaloniaFact]
    public void PrintDialogViewModel_validates_ranges_copies_and_duplex()
    {
        var context = new PrintDialogContext(
            "Report.pdf",
            PageCount: 6,
            CurrentPageIndex: 2,
            SelectedPositions: [1, 4],
            Printers: _printer.Printers);

        var vm = new PrintDialogViewModel(context);
        Assert.Equal("Office LaserJet", vm.SelectedPrinter?.Name);
        Assert.True(vm.SupportsDuplex);
        Assert.True(vm.CanPrint);
        Assert.Equal("6 pages", vm.SummaryText);

        // Typing a custom range switches to Custom automatically.
        vm.CustomRange = "1-2, 5";
        Assert.True(vm.IsCustomPages);
        Assert.True(vm.CanPrint);
        Assert.Equal("3 pages", vm.SummaryText);

        // Invalid range disables Print and shows an error.
        vm.CustomRange = "1-9";
        Assert.False(vm.CanPrint);
        Assert.True(vm.HasRangeError);

        // Switching to a printer without duplex resets duplex to Simplex.
        vm.CustomRange = "2-3";
        vm.SelectedDuplex = vm.DuplexModes[1];
        vm.SelectedPrinter = _printer.Printers[1];
        Assert.False(vm.SupportsDuplex);
        Assert.Equal(PrintDuplex.Simplex, vm.SelectedDuplex.Value);

        vm.Copies = 3;
        vm.SelectedColorMode = vm.ColorModes[1];
        Assert.True(vm.CanCollate);
        Assert.Equal("2 pages × 3 copies (6 total)", vm.SummaryText);

        var options = vm.BuildOptions();
        Assert.NotNull(options);
        Assert.Equal([1, 2], options.PagePositions);
        Assert.Equal(3, options.Copies);
        Assert.Equal(PrintDuplex.Simplex, options.Duplex);
        Assert.Equal(PrintColorMode.Grayscale, options.ColorMode);
    }

    [AvaloniaFact]
    public async Task PrintDialog_renders_cleanly_in_headless_window()
    {
        var context = new PrintDialogContext("Report.pdf", 4, 0, [0, 2], _printer.Printers);
        var dialog = new PrintDialog(new PrintDialogViewModel(context));
        dialog.Show();
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            dialog.UpdateLayout();
            await Task.Delay(5);
        }

        Assert.True(dialog.Bounds.Height > 200);
        dialog.Close();
    }
}

public sealed class WindowsPrintServiceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void WindowsPrintService_prints_to_Microsoft_Print_to_PDF_when_available()
    {
        if (!OperatingSystem.IsWindows()) return;
        var service = new WindowsPrintService();
        var printers = service.GetPrinters();
        var pdfPrinter = printers.FirstOrDefault(p =>
            string.Equals(p.Name, "Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase));
        if (pdfPrinter is null) return;

        var sourcePath = MiniPdf.Write(_dir.File("win-print-source.pdf"),
            [new("Page one"), new("Page two", 792, 612)],
            title: "Print Sample");
        var outputPath = _dir.File("win-print-output.pdf");
        using var doc = new PdfiumEngine().Open(sourcePath);

        var specs = new List<PrintPageSpec>
        {
            new(0, 0, doc.GetPageSize(0)),
            new(1, 0, doc.GetPageSize(1)),
        };
        var options = new PrintOptions(pdfPrinter.Name, [0, 1], Copies: 1, Scale: PrintScaleMode.Fit, Orientation: PrintOrientation.Auto);
        var request = new PrintRequest("win-print-source.pdf", doc, specs, options);

        var reported = new List<PrintProgress>();
        service.PrintToFile(request, outputPath, new Progress<PrintProgress>(p => reported.Add(p)));

        Assert.True(File.Exists(outputPath), "Expected Microsoft Print to PDF to write the output file.");
        Assert.True(new FileInfo(outputPath).Length > 0);
        using var printed = new PdfiumEngine().Open(outputPath);
        Assert.Equal(2, printed.PageCount);
    }
}
