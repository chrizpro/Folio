using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Creation;
using Folio.Documents;
using Folio.Organize;
using Folio.Printing;
using Folio.Services;
using Folio.Signing;
using Folio.Threading;
using Folio.Viewing;

namespace Folio.ViewModels;

public enum RibbonTab
{
    Home,
    Create,
    Organize,
    Sign,
    View,
}

public enum SidePanel
{
    Pages,
    Outline,
    Search,
    Signatures,
    Notes,
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly FolioServices _services;
    private readonly IPdfEngine _engine;
    private readonly IPdfWriter _writer;
    private readonly IDialogService _dialogs;
    private readonly SerialWorkQueue _queue = new();
    private int _untitledCount;
    private bool _certificatesLoaded;

    public MainWindowViewModel(FolioServices services, IDialogService dialogs)
    {
        _services = services;
        _engine = services.Engine;
        _writer = services.Writer;
        _dialogs = dialogs;
        LoadSettings();
    }

    /// <summary>Where working copies of new and edited documents live until they are saved.</summary>
    internal static string WorkingDirectory { get; } = Path.Combine(Path.GetTempPath(), "Folio", "working");

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    [ObservableProperty] private DocumentViewModel? _activeDocument;
    [ObservableProperty] private RibbonTab _ribbonTab = RibbonTab.Home;
    [ObservableProperty] private SidePanel _sidePanel = SidePanel.Pages;
    [ObservableProperty] private bool _isSidebarOpen = true;
    [ObservableProperty] private bool _isInspectorOpen = true;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _splitRanges = "";

    /// <summary>What's typed in the zoom box; applied by <see cref="ApplyZoomEntryCommand"/>.</summary>
    [ObservableProperty] private string _zoomEntry = "";

    [ObservableProperty] private bool _isBusy;

    // Create tab
    public IReadOnlyList<PaperFormat> Papers => PaperFormat.All;
    public IReadOnlyList<PageOrientation> Orientations { get; } = [PageOrientation.Portrait, PageOrientation.Landscape, PageOrientation.Auto];
    [ObservableProperty] private PaperFormat _selectedPaper = PaperFormat.Letter;
    [ObservableProperty] private PageOrientation _selectedOrientation = PageOrientation.Portrait;
    [ObservableProperty] private string _watermarkText = "DRAFT";
    public PageSetup PageSetup => new(SelectedPaper, SelectedOrientation);

    // Sign tab
    public ObservableCollection<SigningCertificate> Certificates { get; } = [];
    [ObservableProperty] private SigningCertificate? _selectedCertificate;
    [ObservableProperty] private string _signReason = "I approve this document";
    [ObservableProperty] private string _signLocation = "";
    [ObservableProperty] private bool _isPlacingSignature;

    /// <summary>The box being placed is an empty signature field, not a signature.</summary>
    [ObservableProperty] private bool _isPlacingField;
    public bool HasCertificates => Certificates.Count > 0;
    public string CertificateHint => SelectedCertificate is { } c
        ? $"{c.Kind} · {c.Summary}"
        : _certificatesLoaded ? "No signing certificate found — insert your CAC and press Refresh" : "";

    partial void OnSelectedCertificateChanged(SigningCertificate? value) => OnPropertyChanged(nameof(CertificateHint));

    /// <summary>Asks the view to put the keyboard in the search box.</summary>
    public event Action? SearchFocusRequested;

    public bool HasDocument => ActiveDocument is not null;
    public bool HasNoDocument => ActiveDocument is null;
    public bool ShowInspector => IsInspectorOpen && HasDocument;
    public bool HasUnsavedChanges => Documents.Any(d => d.IsModified);

    public string WindowTitle => ActiveDocument is { } d ? $"{d.FileName}{(d.IsModified ? " •" : "")} — Folio" : "Folio";
    public string PageStatus => ActiveDocument is { Pages.Count: > 0 } d
        ? d.ReadingMode == ReadingMode.Book && d.CurrentPageIndex > 0 && d.CurrentPageIndex + 1 < d.Pages.Count
            ? $"Pages {d.CurrentPageIndex + 1}–{d.CurrentPageIndex + 2} of {d.Pages.Count}"
            : $"Page {d.CurrentPageIndex + 1} of {d.Pages.Count}"
        : "";
    public string ZoomText => ActiveDocument is { } d ? ZoomMath.Format(d.Zoom) : "";
    public string PageSizeText => ActiveDocument?.PageSizeText ?? "";
    public string SaveStateText => ActiveDocument is { } d ? d.IsUntitled ? "Not saved yet" : d.IsModified ? "Unsaved changes" : "Saved" : "";
    public string SignatureStatusText => ActiveDocument?.SignatureStatus ?? "";

    // Two-way friendly flags for the ribbon tabs and rail buttons (RadioButton.IsChecked).
    public bool IsHomeTab { get => RibbonTab == RibbonTab.Home; set { if (value) RibbonTab = RibbonTab.Home; } }
    public bool IsOrganizeTab { get => RibbonTab == RibbonTab.Organize; set { if (value) RibbonTab = RibbonTab.Organize; } }
    public bool IsViewTab { get => RibbonTab == RibbonTab.View; set { if (value) RibbonTab = RibbonTab.View; } }
    public bool IsCreateTab { get => RibbonTab == RibbonTab.Create; set { if (value) RibbonTab = RibbonTab.Create; } }
    public bool IsSignTab { get => RibbonTab == RibbonTab.Sign; set { if (value) RibbonTab = RibbonTab.Sign; } }

    public bool IsPagesPanel { get => SidePanel == SidePanel.Pages; set { if (value) ShowPanel(SidePanel.Pages); } }
    public bool IsOutlinePanel { get => SidePanel == SidePanel.Outline; set { if (value) ShowPanel(SidePanel.Outline); } }
    public bool IsSearchPanel { get => SidePanel == SidePanel.Search; set { if (value) ShowPanel(SidePanel.Search); } }
    public bool IsSignaturesPanel { get => SidePanel == SidePanel.Signatures; set { if (value) ShowPanel(SidePanel.Signatures); } }
    public bool IsNotesPanel { get => SidePanel == SidePanel.Notes; set { if (value) ShowPanel(SidePanel.Notes); } }

    private void ShowPanel(SidePanel panel)
    {
        SidePanel = panel;
        IsSidebarOpen = true;
    }

    partial void OnRibbonTabChanged(RibbonTab value)
    {
        OnPropertyChanged(nameof(IsHomeTab));
        OnPropertyChanged(nameof(IsOrganizeTab));
        OnPropertyChanged(nameof(IsViewTab));
        OnPropertyChanged(nameof(IsCreateTab));
        OnPropertyChanged(nameof(IsSignTab));
        if (value != RibbonTab.Sign) IsPlacingSignature = false;
        if (value == RibbonTab.Sign && !_certificatesLoaded) _ = RefreshCertificatesAsync();
    }

    partial void OnSidePanelChanged(SidePanel value)
    {
        OnPropertyChanged(nameof(IsPagesPanel));
        OnPropertyChanged(nameof(IsOutlinePanel));
        OnPropertyChanged(nameof(IsSearchPanel));
        OnPropertyChanged(nameof(IsSignaturesPanel));
        OnPropertyChanged(nameof(IsNotesPanel));
    }

    partial void OnIsInspectorOpenChanged(bool value) => OnPropertyChanged(nameof(ShowInspector));

    partial void OnActiveDocumentChanged(DocumentViewModel? oldValue, DocumentViewModel? newValue)
    {
        IsPlacingSignature = false;
        if (oldValue is not null) oldValue.PropertyChanged -= OnDocumentPropertyChanged;
        if (newValue is not null)
        {
            newValue.PropertyChanged += OnDocumentPropertyChanged;
            newValue.ReadingMode = ReadingMode;
        }
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(HasNoDocument));
        OnPropertyChanged(nameof(ShowInspector));
        RefreshDocumentState();
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentViewModel.CurrentPageIndex) or nameof(DocumentViewModel.Zoom)
            or nameof(DocumentViewModel.ReadingMode)
            or nameof(DocumentViewModel.IsModified) or nameof(DocumentViewModel.PageSizeText)
            or nameof(DocumentViewModel.FileName) or nameof(DocumentViewModel.SignatureStatus))
            RefreshDocumentState();
    }

    private void RefreshDocumentState()
    {
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(PageStatus));
        OnPropertyChanged(nameof(ZoomText));
        ZoomEntry = ZoomText;
        OnPropertyChanged(nameof(PageRotationText));
        OnPropertyChanged(nameof(PageSizeText));
        OnPropertyChanged(nameof(SaveStateText));
        OnPropertyChanged(nameof(SignatureStatusText));
        foreach (var command in DocumentCommands) command.NotifyCanExecuteChanged();
    }

    private IEnumerable<IRelayCommand> DocumentCommands =>
    [
        SaveCommand, SaveAsCommand, PrintCommand, CloseCommand, ZoomInCommand, ZoomOutCommand, ActualSizeCommand, FitWidthCommand,
        FitPageCommand, NextPageCommand, PreviousPageCommand, FirstPageCommand, LastPageCommand, RotateLeftCommand,
        RotateRightCommand, DeletePagesCommand, MoveUpCommand, MoveDownCommand, ExtractPagesCommand, SplitCommand,
        FindCommand, InsertBlankPageCommand, InsertImagesCommand, InsertPdfCommand, AddPageNumbersCommand,
        AddWatermarkCommand, PlaceSignatureCommand, SignInvisiblyCommand, AddSignatureFieldCommand, ApplyZoomEntryCommand, RotateThisPageLeftCommand,
        RotateThisPageRightCommand, ZoomToCommand, HighlightCommand, AddNoteCommand, CopyNotesCommand,
    ];

    private bool CanUseDocument() => ActiveDocument is not null && !IsBusy;
    private bool CanSave() => ActiveDocument is { } d && (d.IsModified || d.IsUntitled) && !IsBusy;
    private bool CanGoForward() => ActiveDocument is { } d && d.CurrentPageIndex < d.Pages.Count - 1;
    private bool CanGoBack() => ActiveDocument is { CurrentPageIndex: > 0 };

    partial void OnIsBusyChanged(bool value)
    {
        foreach (var command in DocumentCommands) command.NotifyCanExecuteChanged();
    }

    // ---- Files -------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task OpenAsync()
    {
        var files = await _dialogs.PickPdfFilesAsync("Open PDF", allowMultiple: true);
        await OpenFilesAsync(files);
    }

    public async Task OpenFilesAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            var existing = Documents.FirstOrDefault(d => string.Equals(d.FilePath, full, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                ActiveDocument = existing;
                continue;
            }

            try
            {
                StatusMessage = $"Opening {Path.GetFileName(full)}…";
                var pdf = await Task.Run(() => _engine.Open(full));
                AddDocument(new DocumentViewModel(pdf, _queue));
                StatusMessage = "";
            }
            catch (PdfOpenException e)
            {
                StatusMessage = "";
                await _dialogs.ShowMessageAsync("Couldn't open file", e.Message);
            }
        }
    }

    private void AddDocument(DocumentViewModel document)
    {
        document.CloseRequested += d => CloseCommand.Execute(d);
        TrackRecent(document);
        Documents.Add(document);
        ActiveDocument = document;
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task CloseAsync(DocumentViewModel? document)
    {
        document ??= ActiveDocument;
        if (document is null) return;
        if (document.IsModified &&
            !await _dialogs.ConfirmAsync("Discard changes?",
                document.IsUntitled
                    ? $"\"{document.FileName}\" has never been saved."
                    : $"\"{document.FileName}\" has changes that haven't been saved.", "Discard"))
            return;

        var index = Documents.IndexOf(document);
        Documents.Remove(document);
        if (ReferenceEquals(ActiveDocument, document))
            ActiveDocument = Documents.Count == 0 ? null : Documents[Math.Clamp(index, 0, Documents.Count - 1)];
        document.Dispose();
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync() => ActiveDocument switch
    {
        { IsUntitled: true } => SaveAsAsync(),
        { FilePath: { } path } d => SaveToAsync(d, path),
        _ => Task.CompletedTask,
    };

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task SaveAsAsync()
    {
        if (ActiveDocument is not { } d) return;
        var path = await _dialogs.PickSaveFileAsync("Save as", d.FileName);
        if (path is not null) await SaveToAsync(d, path);
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task PrintAsync()
    {
        if (ActiveDocument is not { } d) return;
        if (!_services.Printer.IsAvailable)
        {
            await _dialogs.ShowMessageAsync("Can't print", _services.Printer.UnavailableReason);
            return;
        }

        IReadOnlyList<PrinterInfo> printers;
        try
        {
            printers = await Task.Run(() => _services.Printer.GetPrinters());
        }
        catch (Exception e)
        {
            await _dialogs.ShowMessageAsync("Couldn't list printers", e.Message);
            return;
        }

        if (printers.Count == 0)
        {
            await _dialogs.ShowMessageAsync("No printers found", "Install or connect a printer in Windows Settings → Bluetooth & devices → Printers & scanners.");
            return;
        }

        var selectedPositions = d.SelectedPages.Select(p => d.Pages.IndexOf(p)).Where(i => i >= 0).Order().ToList();
        var context = new PrintDialogContext(d.FileName, d.Pages.Count, d.CurrentPageIndex, selectedPositions, printers);
        var options = await _dialogs.ShowPrintDialogAsync(context);
        if (options is null) return;

        var request = d.BuildPrintRequest(options);
        if (request.Pages.Count == 0) return;

        var totalPages = request.Pages.Count * Math.Clamp(options.Copies, 1, 999);
        var printing = true;
        var progress = new Progress<PrintProgress>(p =>
        {
            if (printing) StatusMessage = $"Printing page {p.CurrentPage} of {p.TotalPages}…";
        });

        await RunBusyAsync($"Printing to {options.PrinterName}…", async () =>
        {
            try
            {
                await _services.Printer.PrintAsync(request, progress);
                printing = false;
                var pageWord = totalPages == 1 ? "page" : "pages";
                StatusMessage = $"Sent {totalPages} {pageWord} to {options.PrinterName}";
            }
            catch (OperationCanceledException)
            {
                printing = false;
                StatusMessage = "Printing cancelled";
            }
            finally
            {
                printing = false;
            }
        });
    }

    /// <summary>Writes the document's current pages to <paramref name="path"/> and continues editing that file.</summary>
    public async Task SaveToAsync(DocumentViewModel document, string path)
    {
        if (!await ConfirmBreaksSignaturesAsync(document, "Saving")) return;
        if (!await FlushNotesAsync(document)) return;
        var plan = document.Plan;
        var source = document.WorkingPath;
        var info = document.EditedInfo;
        await RunBusyAsync($"Saving {Path.GetFileName(path)}…", async () =>
        {
            await Task.Run(() => _writer.Write(source, plan.Pages, path, info));
            var reopened = await Task.Run(() => _engine.Open(path));
            document.ReplaceDocument(reopened);
            StatusMessage = $"Saved {Path.GetFileName(path)}";
        });
    }

    // ---- View ------------------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void ZoomIn() => ActiveDocument?.ZoomIn();
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void ZoomOut() => ActiveDocument?.ZoomOut();
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void ActualSize() => ActiveDocument?.ActualSize();
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void FitWidth() => ActiveDocument?.FitWidth();
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void FitPage() => ActiveDocument?.FitPage();
    [RelayCommand(CanExecute = nameof(CanGoForward))] private void NextPage() => ActiveDocument?.NextPage();
    [RelayCommand(CanExecute = nameof(CanGoBack))] private void PreviousPage() => ActiveDocument?.PreviousPage();
    [RelayCommand(CanExecute = nameof(CanGoBack))] private void FirstPage() => ActiveDocument?.FirstPage();
    [RelayCommand(CanExecute = nameof(CanGoForward))] private void LastPage() => ActiveDocument?.LastPage();

    [RelayCommand] private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;
    [RelayCommand] private void ToggleInspector() => IsInspectorOpen = !IsInspectorOpen;

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void Find()
    {
        ShowPanel(SidePanel.Search);
        SearchFocusRequested?.Invoke();
    }

    [RelayCommand]
    private Task AboutAsync() => _dialogs.ShowMessageAsync("About Folio",
        $"Folio {typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3)} — view, print, create, organize and sign PDFs.\n\n" +
        "Licensed under the MIT License (© 2026 chrizpro).\n" +
        "Rendering by PDFium (BSD-3-Clause). Writing by PDFsharp (MIT). UI by Avalonia (MIT). See THIRD-PARTY-NOTICES.md for all bundled libraries.");

    // ---- Organize ----------------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void RotateLeft() => ActiveDocument?.RotatePages(-1);
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void RotateRight() => ActiveDocument?.RotatePages(1);
    /// <summary>Applies the zoom box: "150", "150%", "1.5x", or "width" / "page" to fit.</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void ApplyZoomEntry()
    {
        if (ActiveDocument is not { } d) return;
        var text = ZoomEntry.Trim().ToLowerInvariant();
        if (text is "width" or "fit width" or "w") d.FitWidth();
        else if (text is "page" or "fit page" or "fit" or "p") d.FitPage();
        else if (ZoomMath.TryParse(text, out var zoom)) d.SetZoom(zoom);
        else StatusMessage = "Type a zoom such as 150, 150% or 1.5x (or width / page)";
        ZoomEntry = ZoomText;
    }

    /// <summary>How far the current page is turned (0°, 90°, 180° or 270°).</summary>
    public string PageRotationText => $"{(ActiveDocument?.CurrentPage?.QuarterTurns ?? 0) * 90}°";

    /// <summary>Turns just the current page a quarter turn (status bar), whatever is selected.</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void RotateThisPageLeft() => RotateThisPage(-1);
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void RotateThisPageRight() => RotateThisPage(1);

    internal void RotateThisPage(int quarterTurns)
    {
        if (ActiveDocument is not { CurrentPage: not null } d) return;
        d.RotateCurrentPage(quarterTurns);
        StatusMessage = $"Page {d.CurrentPageIndex + 1} turned to {PageRotationText} — save to keep the change";
    }

    /// <summary>Applies a zoom picked from the status bar's zoom menu (a percentage, "width" or "page").</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void ZoomTo(string? zoom)
    {
        ZoomEntry = zoom ?? "";
        ApplyZoomEntry();
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void MoveUp() => ActiveDocument?.MovePages(-1);
    [RelayCommand(CanExecute = nameof(CanUseDocument))] private void MoveDown() => ActiveDocument?.MovePages(1);

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task DeletePagesAsync()
    {
        if (ActiveDocument is not { } d) return;
        var count = d.TargetPositions().Count;
        if (!d.DeletePages())
        {
            await _dialogs.ShowMessageAsync("Can't delete every page", "A PDF needs at least one page. Select fewer pages and try again.");
            return;
        }
        StatusMessage = count == 1 ? "Deleted 1 page — save to keep the change" : $"Deleted {count} pages — save to keep the change";
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task ExtractPagesAsync()
    {
        if (ActiveDocument is not { } d) return;
        var positions = d.TargetPositions();
        if (positions.Count == 0) return;
        var pages = d.Plan.Keep(positions).Pages;
        var label = positions.Count == 1 ? $"page {positions[0] + 1}" : $"{positions.Count} pages";
        var path = await _dialogs.PickSaveFileAsync("Extract pages to",
            $"{Path.GetFileNameWithoutExtension(d.FileName)} ({label}).pdf");
        if (path is null) return;

        if (!await FlushNotesAsync(d)) return;
        var source = d.WorkingPath;
        var info = d.EditedInfo;
        await RunBusyAsync($"Extracting {label}…", async () =>
        {
            await Task.Run(() => _writer.Write(source, pages, path, info));
            StatusMessage = $"Extracted {label} to {Path.GetFileName(path)}";
            await OpenFilesAsync([path]);
        });
    }

    [RelayCommand]
    private async Task CombineFilesAsync()
    {
        var files = await _dialogs.PickPdfFilesAsync("Choose PDFs to combine", allowMultiple: true);
        if (files.Count == 0) return;
        if (files.Count < 2)
        {
            await _dialogs.ShowMessageAsync("Choose two or more files", "Select every PDF to combine in the same dialog.");
            return;
        }
        // Pickers don't report click order, so combine by file name; reorder pages afterwards if needed.
        var ordered = files.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var path = await _dialogs.PickSaveFileAsync("Save combined PDF as", "Combined.pdf");
        if (path is null) return;

        await RunBusyAsync($"Combining {ordered.Count} files…", async () =>
        {
            await Task.Run(() => _writer.Merge(ordered, path));
            StatusMessage = $"Combined {ordered.Count} files into {Path.GetFileName(path)}";
            await OpenFilesAsync([path]);
        });
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task SplitAsync()
    {
        if (ActiveDocument is not { } d) return;
        if (d.IsModified)
        {
            await _dialogs.ShowMessageAsync("Save first", "Split works on the saved file. Save your page changes, then split.");
            return;
        }
        if (!PageRangeParser.TryParse(SplitRanges, d.SourcePageCount, out var ranges, out var error))
        {
            await _dialogs.ShowMessageAsync("Check the page ranges", error!);
            return;
        }
        var folder = await _dialogs.PickFolderAsync("Save the split files in");
        if (folder is null) return;

        if (!await FlushNotesAsync(d)) return;
        var source = d.WorkingPath;
        await RunBusyAsync($"Splitting into {ranges.Count} files…", async () =>
        {
            var written = await Task.Run(() => _writer.Split(source, ranges, folder));
            StatusMessage = $"Wrote {written.Count} files to {folder}";
        });
    }

    // ---- Create ------------------------------------------------------------------------------------------

    private string NextUntitledName() => $"Untitled {++_untitledCount}.pdf";

    internal static string NewWorkingPath()
    {
        Directory.CreateDirectory(WorkingDirectory);
        return Path.Combine(WorkingDirectory, $"{Guid.NewGuid():N}.pdf");
    }

    /// <summary>Builds a new document into a working copy and opens it as an unsaved tab.</summary>
    private Task CreateDocumentAsync(string message, string name, Action<string> build) =>
        RunBusyAsync(message, async () =>
        {
            var working = NewWorkingPath();
            try
            {
                await Task.Run(() => build(working));
                var pdf = await Task.Run(() => _engine.Open(working));
                AddDocument(new DocumentViewModel(pdf, _queue, filePath: null, untitledName: name));
                StatusMessage = $"Created {name} — save to keep it";
            }
            catch
            {
                try { File.Delete(working); } catch (IOException) { }
                throw;
            }
        });

    private static DocumentInfo NewInfo(string title) => DocumentInfo.Empty with { Title = title, Creator = "Folio" };

    [RelayCommand]
    private Task NewBlankAsync()
    {
        var name = NextUntitledName();
        var setup = PageSetup;
        return CreateDocumentAsync("Creating a blank document…", name, path =>
            _services.Composer.Compose([new BlankPageSource(setup.Size)], path, new ComposeOptions(NewInfo(Path.GetFileNameWithoutExtension(name)))));
    }

    [RelayCommand]
    private async Task CreateFromImagesAsync()
    {
        var images = await _dialogs.PickFilesAsync("Choose pictures — one page each", FileKind.Image, allowMultiple: true);
        if (images.Count == 0) return;
        var ordered = images.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var name = ordered.Count == 1 ? $"{Path.GetFileNameWithoutExtension(ordered[0])}.pdf" : NextUntitledName();
        var setup = PageSetup with { Margin = 36 };
        await CreateDocumentAsync($"Creating a PDF from {Plural(ordered.Count, "picture")}…", name, path =>
            _services.Composer.Compose(ordered.Select(i => (PageSource)new ImagePageSource(i, setup)).ToList(), path,
                new ComposeOptions(NewInfo(Path.GetFileNameWithoutExtension(name)))));
    }

    [RelayCommand]
    private async Task CreateFromTextAsync()
    {
        var files = await _dialogs.PickFilesAsync("Choose a text or Markdown file", FileKind.Text, allowMultiple: false);
        if (files.Count == 0) return;
        var file = files[0];
        string text;
        try
        {
            text = await File.ReadAllTextAsync(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync("Couldn't read the file", e.Message);
            return;
        }
        var extension = Path.GetExtension(file).ToLowerInvariant();
        var format = extension is ".md" or ".markdown" ? TextFormat.Markdown : TextFormat.Plain;
        var title = Path.GetFileNameWithoutExtension(file);
        var setup = PageSetup with { Orientation = SelectedOrientation == PageOrientation.Landscape ? PageOrientation.Landscape : PageOrientation.Portrait, Margin = 72 };
        await CreateDocumentAsync($"Laying out {Path.GetFileName(file)}…", $"{title}.pdf", path =>
            _services.Composer.CreateFromText(text, format, setup, path, new ComposeOptions(NewInfo(title))));
    }

    /// <summary>The open document's pages, in their current order and rotation, as composer sources.</summary>
    private static List<PageSource> CurrentPages(DocumentViewModel d) =>
        d.Plan.Pages.Select(p => (PageSource)new PdfPageSource(d.WorkingPath, p.SourceIndex, p.QuarterTurns)).ToList();

    /// <summary>Rewrites the working copy with new content; the saved file changes only on Save.</summary>
    private async Task EditContentAsync(DocumentViewModel d, string message, List<PageSource> pages, ComposeOptions options,
        int goTo, string done)
    {
        if (!await ConfirmBreaksSignaturesAsync(d, "Changing the pages")) return;
        var before = d.WorkingPath;
        if (!await FlushNotesAsync(d)) return;
        // The pages came from the working copy; after writing the notes into it that's a new file.
        pages = pages.Select(p => p is PdfPageSource s && string.Equals(s.Path, before, StringComparison.OrdinalIgnoreCase)
            ? s with { Path = d.WorkingPath } : p).ToList();
        options = options with { Info = d.EditedInfo };
        await RunBusyAsync(message, async () =>
        {
            var working = NewWorkingPath();
            await Task.Run(() => _services.Composer.Compose(pages, working, options));
            var pdf = await Task.Run(() => _engine.Open(working));
            d.ReplaceWorkingCopy(pdf, goTo);
            StatusMessage = $"{done} — save to keep the change";
        });
    }

    /// <summary>
    /// Writes changed notes into a new working copy, so whatever reads the working file next (save, page edits,
    /// extract, sign) includes them. False if that failed (the user has been told).
    /// </summary>
    internal async Task<bool> FlushNotesAsync(DocumentViewModel d)
    {
        if (!d.HasNoteChanges) return true;
        var pending = d.PendingNotes();
        var source = d.WorkingPath;
        try
        {
            var working = NewWorkingPath();
            await Task.Run(() => _services.Notes.Write(source, pending, working));
            var pdf = await Task.Run(() => _engine.Open(working));
            d.AdoptNotesCopy(pdf);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PdfWriteException or InvalidOperationException)
        {
            await _dialogs.ShowMessageAsync("Couldn't write the notes", e.Message);
            return false;
        }
    }

    private int InsertPosition(DocumentViewModel d) => Math.Min(d.Pages.Count, d.CurrentPageIndex + 1);

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private Task InsertBlankPageAsync()
    {
        if (ActiveDocument is not { CurrentPage: { } page } d) return Task.CompletedTask;
        var pages = CurrentPages(d);
        var at = InsertPosition(d);
        pages.Insert(at, new BlankPageSource(page.DisplaySizePoints));
        return EditContentAsync(d, "Inserting a blank page…", pages, new ComposeOptions(), at, $"Inserted a blank page as page {at + 1}");
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task InsertImagesAsync()
    {
        if (ActiveDocument is not { CurrentPage: { } page } d) return;
        var images = await _dialogs.PickFilesAsync("Choose pictures to insert", FileKind.Image, allowMultiple: true);
        if (images.Count == 0) return;
        var size = page.DisplaySizePoints;
        // Match the current page: the closest paper, turned to suit each picture.
        var setup = new PageSetup(new PaperFormat("Page", Math.Min(size.Width, size.Height), Math.Max(size.Width, size.Height)),
            PageOrientation.Auto, 36);
        var pages = CurrentPages(d);
        var at = InsertPosition(d);
        pages.InsertRange(at, images.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).Select(i => (PageSource)new ImagePageSource(i, setup)));
        await EditContentAsync(d, $"Inserting {Plural(images.Count, "picture")}…", pages, new ComposeOptions(), at,
            $"Inserted {Plural(images.Count, "picture")}");
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task InsertPdfAsync()
    {
        if (ActiveDocument is not { } d) return;
        var files = await _dialogs.PickPdfFilesAsync("Choose PDFs to insert", allowMultiple: true);
        if (files.Count == 0) return;
        var inserted = new List<PageSource>();
        foreach (var file in files.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
        {
            try
            {
                using var pdf = await Task.Run(() => _engine.Open(file));
                for (var i = 0; i < pdf.PageCount; i++) inserted.Add(new PdfPageSource(file, i));
            }
            catch (PdfOpenException e)
            {
                await _dialogs.ShowMessageAsync("Couldn't open file", e.Message);
                return;
            }
        }
        var pages = CurrentPages(d);
        var at = InsertPosition(d);
        pages.InsertRange(at, inserted);
        await EditContentAsync(d, $"Inserting {Plural(inserted.Count, "page")}…", pages, new ComposeOptions(), at,
            $"Inserted {Plural(inserted.Count, "page")}");
    }

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private Task AddPageNumbersAsync() => ActiveDocument is { } d
        ? EditContentAsync(d, "Adding page numbers…", CurrentPages(d), new ComposeOptions(PageNumbers: new PageNumberStamp()),
            d.CurrentPageIndex, "Added page numbers")
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task AddWatermarkAsync()
    {
        if (ActiveDocument is not { } d) return;
        var text = WatermarkText.Trim();
        if (text.Length == 0)
        {
            await _dialogs.ShowMessageAsync("Enter watermark text", "Type the watermark text, such as DRAFT or CONFIDENTIAL, then try again.");
            return;
        }
        await EditContentAsync(d, "Adding a watermark…", CurrentPages(d), new ComposeOptions(Watermark: new WatermarkStamp(text)),
            d.CurrentPageIndex, $"Added the \"{text}\" watermark");
    }

    private async Task<bool> ConfirmBreaksSignaturesAsync(DocumentViewModel d, string action)
    {
        if (!d.HasSignatures) return true;
        return await _dialogs.ConfirmAsync("Break the signatures?",
            $"\"{d.FileName}\" is digitally signed. {action} rewrites the file, so its {Plural(d.Signatures.Count, "signature")} will no longer verify.",
            "Continue");
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    // ---- Sign --------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task RefreshCertificatesAsync()
    {
        var previous = SelectedCertificate;
        var fromFiles = Certificates.Where(c => !c.IsSmartCard && !IsInStore(c)).ToList();
        IReadOnlyList<SigningCertificate> found;
        try
        {
            found = await Task.Run(_services.Certificates.FindSigningCertificates);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
        {
            found = [];
            StatusMessage = $"Couldn't read certificates: {e.Message}";
        }
        Certificates.Clear();
        foreach (var c in found) Certificates.Add(c);
        foreach (var c in fromFiles) Certificates.Add(c);
        _storeThumbprints = found.Select(c => c.Certificate.Thumbprint).ToHashSet();
        _certificatesLoaded = true;
        SelectedCertificate = Certificates.FirstOrDefault(c => c.Certificate.Thumbprint == previous?.Certificate.Thumbprint)
                              ?? Certificates.FirstOrDefault();
        OnPropertyChanged(nameof(HasCertificates));
        OnPropertyChanged(nameof(CertificateHint));
    }

    private HashSet<string> _storeThumbprints = [];
    private bool IsInStore(SigningCertificate c) => _storeThumbprints.Contains(c.Certificate.Thumbprint);

    [RelayCommand]
    private async Task LoadCertificateFileAsync()
    {
        var files = await _dialogs.PickFilesAsync("Choose a certificate file (.pfx or .p12)", FileKind.Certificate, allowMultiple: false);
        if (files.Count == 0) return;
        var password = await _dialogs.PromptAsync("Certificate password", $"Enter the password for \"{Path.GetFileName(files[0])}\".", isPassword: true);
        if (password is null) return;
        try
        {
            var certificate = await Task.Run(() => _services.Certificates.LoadFromFile(files[0], password));
            Certificates.Add(certificate);
            SelectedCertificate = certificate;
            _certificatesLoaded = true;
            OnPropertyChanged(nameof(HasCertificates));
        }
        catch (PdfWriteException e)
        {
            await _dialogs.ShowMessageAsync("Couldn't load the certificate", e.Message);
        }
    }

    private async Task<SigningCertificate?> RequireCertificateAsync()
    {
        if (!_certificatesLoaded) await RefreshCertificatesAsync();
        if (SelectedCertificate is { } c) return c;
        await _dialogs.ShowMessageAsync("No signing certificate",
            "Folio didn't find a certificate it can sign with. Insert your CAC and wait for Windows to read it " +
            "(ActivClient or the built-in smart card support adds its certificates), then press Refresh. " +
            "You can also load a .pfx certificate file.");
        return null;
    }

    /// <summary>Starts placing a visible signature: the next box dragged on a page is where it goes.</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private async Task PlaceSignatureAsync()
    {
        if (IsPlacingSignature)
        {
            var wasField = IsPlacingField;
            CancelPlacement();
            if (!wasField) return;
        }
        if (await RequireCertificateAsync() is null) return;
        IsPlacingField = false;
        IsPlacingSignature = true;
        StatusMessage = "Drag a box on a page where the signature should appear — Esc cancels";
    }

    /// <summary>Starts placing an empty signature field: a box someone signs later, here or in another reader.</summary>
    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private void AddSignatureField()
    {
        if (IsPlacingSignature)
        {
            var wasField = IsPlacingField;
            CancelPlacement();
            if (wasField) return;
        }
        IsPlacingField = true;
        IsPlacingSignature = true;
        StatusMessage = "Drag a box where someone should sign (a click gives 3 × 1 in) — Esc cancels";
    }

    /// <summary>The user drew the field's box: ask who signs there, then add it to the working copy.</summary>
    public async Task AddFieldAtAsync(PageViewModel page, PageRect box)
    {
        IsPlacingSignature = false;
        IsPlacingField = false;
        try
        {
            if (ActiveDocument is not { } d) return;
            var position = d.Pages.IndexOf(page);
            if (position < 0) return;
            var label = await _dialogs.PromptAsync("Signature field",
                "Who signs here? This shows under the signing line, e.g. \"Approving official\" or a name. Leave it empty for none.");
            if (label is null)
            {
                StatusMessage = "";
                return;
            }
            if (!await ConfirmBreaksSignaturesAsync(d, "Adding a signature field")) return;
            if (!await FlushNotesAsync(d)) return;
            var source = d.WorkingPath;
            var pages = d.Plan.Pages;
            var info = d.EditedInfo;
            var field = new SignatureField("Signature", position, box, label.Trim());
            await RunBusyAsync("Adding a signature field…", async () =>
            {
                var working = NewWorkingPath();
                await Task.Run(() => _services.SignatureFields.Add(source, pages, working, field, info));
                var pdf = await Task.Run(() => _engine.Open(working));
                d.ReplaceWorkingCopy(pdf, position);
                StatusMessage = "Added a signature field — save to keep it; anyone can sign it in Folio, Acrobat or another reader";
            });
        }
        finally
        {
            page.PlacementRect = null;
        }
    }

    /// <summary>Signs into an empty signature field (from the Signatures panel).</summary>
    [RelayCommand]
    private Task SignFieldAsync(SignatureFieldViewModel? field) =>
        ActiveDocument is { } d && field is not null ? SignAsync(d, null, field.Field.Name) : Task.CompletedTask;

    [RelayCommand]
    private void GoToField(SignatureFieldViewModel? field)
    {
        if (ActiveDocument is not { } d || field is not { Position: >= 0 }) return;
        d.GoToPage(field.Position);
    }

    [RelayCommand]
    private void CancelPlacement()
    {
        if (!IsPlacingSignature) return;
        IsPlacingSignature = false;
        IsPlacingField = false;
        if (ActiveDocument is { } d) foreach (var page in d.Pages) page.PlacementRect = null;
        StatusMessage = "";
    }

    /// <summary>
    /// The signature box for a drag from (x0, y0) to (x1, y1) in page points: the dragged box, or a standard
    /// 3 × 1 inch box centred on the point for a click or tiny drag; always kept on the page.
    /// </summary>
    internal static PageRect PlacementBox(PageSize page, double x0, double y0, double x1, double y1)
    {
        double left = Math.Min(x0, x1), top = Math.Min(y0, y1), width = Math.Abs(x1 - x0), height = Math.Abs(y1 - y0);
        if (width < 36 || height < 14)
        {
            width = 216;
            height = 72;
            left = x0 - width / 2;
            top = y0 - height / 2;
        }
        width = Math.Min(width, page.Width);
        height = Math.Min(height, page.Height);
        left = Math.Clamp(left, 0, page.Width - width);
        top = Math.Clamp(top, 0, page.Height - height);
        return new PageRect(left, top, width, height);
    }

    /// <summary>The user drew the signature box: sign with it.</summary>
    public async Task SignAtAsync(PageViewModel page, PageRect box)
    {
        if (IsPlacingField)
        {
            await AddFieldAtAsync(page, box);
            return;
        }
        IsPlacingSignature = false;
        if (ActiveDocument is not { } d) return;
        var position = d.Pages.IndexOf(page);
        if (position < 0) return;
        try
        {
            await SignAsync(d, new SignaturePlacement(position, box));
        }
        finally
        {
            page.PlacementRect = null;
        }
    }

    [RelayCommand]
    private void ShowSignatures() => ShowPanel(SidePanel.Signatures);

    [RelayCommand(CanExecute = nameof(CanUseDocument))]
    private Task SignInvisiblyAsync() => ActiveDocument is { } d ? SignAsync(d, null) : Task.CompletedTask;

    private async Task SignAsync(DocumentViewModel d, SignaturePlacement? placement, string? fieldName = null)
    {
        if (await RequireCertificateAsync() is not { } certificate) return;
        if (d.HasSignatures && !await _dialogs.ConfirmAsync("Sign again?",
                $"\"{d.FileName}\" is already signed. Folio writes a new copy to sign, so the existing signatures won't verify in it.",
                "Sign anyway"))
            return;

        var baseName = Path.GetFileNameWithoutExtension(d.FileName);
        var path = await _dialogs.PickSaveFileAsync("Save the signed PDF as", $"{baseName} (signed).pdf");
        if (path is null) return;

        var request = new SignatureRequest(certificate.Certificate, SignReason.Trim(), SignLocation.Trim(), "", placement, d.EditedInfo, fieldName);
        if (!await FlushNotesAsync(d)) return;
        var source = d.WorkingPath;
        var pages = d.Plan.Pages;
        var message = certificate.IsSmartCard ? "Signing — enter your PIN when Windows asks…" : "Signing…";
        await RunBusyAsync(message, async () =>
        {
            await Task.Run(() => _services.Signer.Sign(source, pages, path, request));
            var signed = await Task.Run(() => _engine.Open(path));
            d.ReplaceDocument(signed);
            ShowPanel(SidePanel.Signatures);
            StatusMessage = $"Signed as {certificate.Name} and saved {Path.GetFileName(path)}";
        });
    }

    private async Task RunBusyAsync(string message, Func<Task> work)
    {
        IsBusy = true;
        StatusMessage = message;
        try
        {
            await work();
        }
        catch (Exception e) when (e is PdfWriteException or PdfOpenException or PrintException or IOException or UnauthorizedAccessException)
        {
            StatusMessage = "";
            await _dialogs.ShowMessageAsync("Something went wrong", e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Anything else (a PDF library or signing failure) is reported rather than closing the app and losing work.
            StatusMessage = "";
            await _dialogs.ShowMessageAsync("Something went wrong", $"{e.Message} ({e.GetType().Name})");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        foreach (var document in Documents) document.Dispose();
        Documents.Clear();
        _queue.Dispose();
    }
}
