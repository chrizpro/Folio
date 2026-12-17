using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Printing;

namespace Folio.ViewModels;

public sealed record PrintChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record PrintDialogContext(
    string DocumentName,
    int PageCount,
    int CurrentPageIndex,
    IReadOnlyList<int> SelectedPositions,
    IReadOnlyList<PrinterInfo> Printers);

public sealed partial class PrintDialogViewModel : ObservableObject
{
    private readonly PrintDialogContext _context;

    public PrintDialogViewModel(PrintDialogContext context)
    {
        _context = context;
        Printers = context.Printers;
        _selectedPrinter = Printers.FirstOrDefault(p => p.IsDefault) ?? Printers.FirstOrDefault();
        _selectedColorMode = ColorModes[0];
        _selectedScale = ScaleModes[0];
        _selectedOrientation = Orientations[0];
        _selectedDuplex = DuplexModes[0];
        Revalidate();
    }

    public string DocumentName => _context.DocumentName;
    public int PageCount => _context.PageCount;
    public string AllPagesLabel => _context.PageCount == 1 ? "All (1 page)" : $"All (1–{_context.PageCount})";
    public string CurrentPageLabel => $"Current page ({_context.CurrentPageIndex + 1})";
    public bool HasSelectedPages => _context.SelectedPositions.Count > 0;
    public string SelectedPagesLabel => HasSelectedPages
        ? $"Selected pages ({_context.SelectedPositions.Count})"
        : "Selected pages";

    public IReadOnlyList<PrinterInfo> Printers { get; }
    public bool HasPrinters => Printers.Count > 0;

    public IReadOnlyList<PrintChoice<PrintColorMode>> ColorModes { get; } =
    [
        new(PrintColorMode.Color, "Color"),
        new(PrintColorMode.Grayscale, "Black & white"),
    ];

    public IReadOnlyList<PrintChoice<PrintScaleMode>> ScaleModes { get; } =
    [
        new(PrintScaleMode.Fit, "Fit to page"),
        new(PrintScaleMode.ShrinkOversized, "Shrink oversized pages"),
        new(PrintScaleMode.ActualSize, "Actual size (100%)"),
    ];

    public IReadOnlyList<PrintChoice<PrintOrientation>> Orientations { get; } =
    [
        new(PrintOrientation.Auto, "Auto (match each page)"),
        new(PrintOrientation.Portrait, "Portrait"),
        new(PrintOrientation.Landscape, "Landscape"),
    ];

    public IReadOnlyList<PrintChoice<PrintDuplex>> DuplexModes { get; } =
    [
        new(PrintDuplex.Simplex, "Off (one-sided)"),
        new(PrintDuplex.LongEdge, "Flip on long edge"),
        new(PrintDuplex.ShortEdge, "Flip on short edge"),
    ];

    [ObservableProperty] private PrinterInfo? _selectedPrinter;
    [ObservableProperty] private PrintPageSelection _pageSelection = PrintPageSelection.All;
    [ObservableProperty] private string _customRange = "";
    [ObservableProperty] private decimal? _copies = 1;
    [ObservableProperty] private bool _collate = true;
    [ObservableProperty] private PrintChoice<PrintColorMode> _selectedColorMode;
    [ObservableProperty] private PrintChoice<PrintScaleMode> _selectedScale;
    [ObservableProperty] private PrintChoice<PrintOrientation> _selectedOrientation;
    [ObservableProperty] private PrintChoice<PrintDuplex> _selectedDuplex;

    [ObservableProperty] private string _rangeError = "";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private bool _canPrint;

    public bool IsAllPages { get => PageSelection == PrintPageSelection.All; set { if (value) PageSelection = PrintPageSelection.All; } }
    public bool IsCurrentPage { get => PageSelection == PrintPageSelection.Current; set { if (value) PageSelection = PrintPageSelection.Current; } }
    public bool IsSelectedPages { get => PageSelection == PrintPageSelection.Selected; set { if (value) PageSelection = PrintPageSelection.Selected; } }
    public bool IsCustomPages { get => PageSelection == PrintPageSelection.Custom; set { if (value) PageSelection = PrintPageSelection.Custom; } }

    public bool CanCollate => ResolvedCopies > 1 && ResolvedPages.Count > 1;
    public bool SupportsDuplex => SelectedPrinter?.SupportsDuplex == true;
    public bool HasRangeError => !string.IsNullOrEmpty(RangeError);

    public string PrinterStatusText => SelectedPrinter is { } p
        ? p.IsDefault ? $"{p.Status} · Default printer" : p.Status
        : "No printers found on this PC.";

    public string DuplexHint => SelectedPrinter is null
        ? ""
        : SupportsDuplex ? "" : "This printer does not report automatic two-sided printing.";

    private int ResolvedCopies => Math.Clamp((int)Math.Round(Copies ?? 1m), 1, 999);
    private IReadOnlyList<int> ResolvedPages { get; set; } = [];

    partial void OnSelectedPrinterChanged(PrinterInfo? value)
    {
        if (value is { SupportsDuplex: false })
            SelectedDuplex = DuplexModes[0];
        OnPropertyChanged(nameof(SupportsDuplex));
        OnPropertyChanged(nameof(PrinterStatusText));
        OnPropertyChanged(nameof(DuplexHint));
        Revalidate();
    }

    partial void OnPageSelectionChanged(PrintPageSelection value)
    {
        OnPropertyChanged(nameof(IsAllPages));
        OnPropertyChanged(nameof(IsCurrentPage));
        OnPropertyChanged(nameof(IsSelectedPages));
        OnPropertyChanged(nameof(IsCustomPages));
        Revalidate();
    }

    partial void OnCustomRangeChanged(string value)
    {
        if (!string.IsNullOrEmpty(value) && PageSelection != PrintPageSelection.Custom)
            PageSelection = PrintPageSelection.Custom;
        else
            Revalidate();
    }

    partial void OnCopiesChanged(decimal? value) => Revalidate();

    private void Revalidate()
    {
        var ok = PrintLayout.TryResolvePages(
            PageSelection,
            _context.PageCount,
            _context.CurrentPageIndex,
            _context.SelectedPositions,
            CustomRange,
            out var pages,
            out var error);

        ResolvedPages = pages;
        RangeError = ok ? "" : (error ?? "");
        OnPropertyChanged(nameof(HasRangeError));
        OnPropertyChanged(nameof(CanCollate));

        CanPrint = SelectedPrinter is not null && ok && pages.Count > 0;

        if (!ok)
        {
            SummaryText = "";
            return;
        }

        var copies = ResolvedCopies;
        var pageWord = pages.Count == 1 ? "page" : "pages";
        var copyWord = copies == 1 ? "copy" : "copies";
        SummaryText = copies == 1
            ? $"{pages.Count} {pageWord}"
            : $"{pages.Count} {pageWord} × {copies} {copyWord} ({pages.Count * copies} total)";
    }

    public PrintOptions? BuildOptions()
    {
        Revalidate();
        if (!CanPrint || SelectedPrinter is null) return null;
        return new PrintOptions(
            PrinterName: SelectedPrinter.Name,
            PagePositions: ResolvedPages,
            Copies: ResolvedCopies,
            Collate: Collate,
            Scale: SelectedScale.Value,
            Orientation: SelectedOrientation.Value,
            Duplex: SupportsDuplex ? SelectedDuplex.Value : PrintDuplex.Simplex,
            ColorMode: SelectedColorMode.Value);
    }
}
