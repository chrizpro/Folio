using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Documents;
using Folio.Organize;
using Folio.Printing;
using Folio.Threading;
using Folio.Viewing;

namespace Folio.ViewModels;

public enum FitMode
{
    None,
    Width,
    Page,
}

/// <summary>
/// One open PDF: its pages in their current (possibly edited) order, zoom and scroll state, outline, search and
/// signatures. Page order and rotation are kept as a plan and written only on Save. Edits that add content
/// (inserted pages, stamps) are written to a private working copy, which Save then copies to the real file.
/// </summary>
public sealed partial class DocumentViewModel : ObservableObject, IDisposable
{
    /// <summary>Space above the first page and below the last, and around pages horizontally.</summary>
    public const double PagePadding = 24;

    public const double PageSpacing = 16;

    /// <summary>Space between the two pages of a book spread.</summary>
    public const double SpreadGap = 6;

    private readonly SerialWorkQueue _queue;
    private IPdfDocument _pdf;
    private PageStackLayout _layout = new([], PagePadding, PageSpacing);
    private readonly PageTurner _turner = new();
    private string _rowsKey = "";

    /// <summary>The viewer's rows: one page each, or two-page spreads in book mode.</summary>
    public ObservableCollection<PageRowViewModel> Rows { get; } = [];

    /// <summary>How pages are laid out: continuous, book spreads, or one page at a time.</summary>
    [ObservableProperty] private ReadingMode _readingMode = ReadingMode.Continuous;

    /// <summary>Gap between rows; in page mode a full screen, so only one page is ever in view.</summary>
    [ObservableProperty] private double _rowSpacing = PageSpacing;
    private Dictionary<int, IReadOnlyList<PageRect>> _hitsBySource = [];
    private IReadOnlyList<SearchHit> _lastHits = [];
    private bool _hasSearched;
    private CancellationTokenSource? _searchCts;
    private (int Index, double Fraction)? _zoomAnchor;
    private double _viewportWidth;
    private double _viewportHeight;
    private bool _disposed;
    private bool _hasPendingContent;
    private bool _ownsWorkingFile;
    private bool _loadingInfo;
    private readonly string _untitledName;
    private int _signatureLoad;

    /// <param name="filePath">Where the document is saved, or null for a new, never-saved document.</param>
    /// <param name="untitledName">The tab name of a new document.</param>
    public DocumentViewModel(IPdfDocument pdf, SerialWorkQueue queue, string? filePath, string untitledName = "Untitled.pdf")
    {
        _queue = queue;
        _pdf = pdf;
        _untitledName = untitledName;
        FilePath = filePath;
        if (filePath is null)
        {
            // A new document lives only in its working copy until it is saved.
            _ownsWorkingFile = true;
            _hasPendingContent = true;
        }
        Load();
    }

    public DocumentViewModel(IPdfDocument pdf, SerialWorkQueue queue) : this(pdf, queue, pdf.FilePath)
    {
    }

    /// <summary>Where the document is saved; null until a new document is first saved.</summary>
    public string? FilePath { get; private set; }

    /// <summary>The file the pages are read from: the saved file, or a private working copy.</summary>
    public string WorkingPath => _pdf.FilePath;

    public bool IsUntitled => FilePath is null;
    public string FileName => FilePath is null ? _untitledName : Path.GetFileName(FilePath);
    public string ToolTipText => FilePath ?? "Not saved yet";
    public long FileSize => _pdf.FileSize;
    public int SourcePageCount => _pdf.PageCount;

    public ObservableCollection<PageViewModel> Pages { get; } = [];
    public ObservableCollection<OutlineNodeViewModel> Outline { get; } = [];
    public ObservableCollection<SearchResultViewModel> SearchResults { get; } = [];
    public ObservableCollection<SignatureViewModel> Signatures { get; } = [];
    public bool HasOutline => Outline.Count > 0;
    public bool HasSignatures => Signatures.Count > 0;

    /// <summary>Signature fields waiting to be signed.</summary>
    public ObservableCollection<SignatureFieldViewModel> EmptySignatureFields { get; } = [];

    public bool HasEmptySignatureFields => EmptySignatureFields.Count > 0;

    /// <summary>Nothing to show in the Signatures panel: no signatures and no fields to sign.</summary>
    public bool HasNoSignatureItems => !HasSignatures && !HasEmptySignatureFields;

    /// <summary>The empty signature field under a point on page <paramref name="position"/> (page points as shown), if any.</summary>
    public SignatureFieldViewModel? SignatureFieldAt(int position, double x, double y)
    {
        if (position < 0 || position >= Pages.Count) return null;
        var page = Pages[position];
        var shown = page.DisplaySizePoints;
        var before = (page.QuarterTurns & 1) == 0 ? shown : new PageSize(shown.Height, shown.Width);
        return EmptySignatureFields.FirstOrDefault(f =>
        {
            if (f.Position != position) return false;
            var r = f.Field.Rect.Rotated(before, page.QuarterTurns);
            return x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;
        });
    }

    [ObservableProperty] private string _signatureStatus = "";
    [ObservableProperty] private bool _isCheckingSignatures;

    // Document properties, editable in the inspector and written on Save.
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _author = "";
    [ObservableProperty] private string _subject = "";
    [ObservableProperty] private string _keywords = "";

    /// <summary>The document properties with the inspector's edits applied.</summary>
    public DocumentInfo EditedInfo => Info with { Title = Title.Trim(), Author = Author.Trim(), Subject = Subject.Trim(), Keywords = Keywords.Trim() };

    private bool HasInfoEdits => EditedInfo != Info;

    partial void OnTitleChanged(string value) => InfoEdited();
    partial void OnAuthorChanged(string value) => InfoEdited();
    partial void OnSubjectChanged(string value) => InfoEdited();
    partial void OnKeywordsChanged(string value) => InfoEdited();

    private void InfoEdited()
    {
        if (!_loadingInfo) UpdateModified();
    }

    public DocumentInfo Info { get; private set; } = DocumentInfo.Empty;
    public IReadOnlyList<InfoRow> InfoRows { get; private set; } = [];
    public IReadOnlyList<InfoRow> PageRows { get; private set; } = [];

    /// <summary>Pages selected in the thumbnail strip; organize commands act on them (or on the current page).</summary>
    public IReadOnlyList<PageViewModel> SelectedPages { get; private set; } = [];

    public double ScrollOffsetX { get; set; }
    public double ScrollOffsetY { get; private set; }
    public double ExtentHeight => _layout.ExtentHeight;

    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] private FitMode _fitMode = FitMode.Width;
    [ObservableProperty] private int _currentPageIndex;
    [ObservableProperty] private bool _isModified;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _searchStatus = "";
    [ObservableProperty] private SearchResultViewModel? _selectedSearchResult;

    /// <summary>The view should scroll vertically to this offset; true asks for a short glide instead of a jump.</summary>
    public event Action<double, bool>? ScrollRequested;

    /// <summary>The tab's close button was pressed.</summary>
    public event Action<DocumentViewModel>? CloseRequested;

    public PageViewModel? CurrentPage => CurrentPageIndex >= 0 && CurrentPageIndex < Pages.Count ? Pages[CurrentPageIndex] : null;

    public PagePlan Plan => PagePlan.From(Pages.Select(p => new PlannedPage(p.SourceIndex, p.QuarterTurns)));

    /// <summary>Builds a print request for the chosen page positions in their current order and rotation.</summary>
    public PrintRequest BuildPrintRequest(PrintOptions options)
    {
        var specs = options.PagePositions
            .Where(i => i >= 0 && i < Pages.Count)
            .Select(i => Pages[i])
            .Select(p => new PrintPageSpec(p.SourceIndex, p.QuarterTurns, p.DisplaySizePoints))
            .ToList();
        return new PrintRequest(FileName, _pdf, specs, options);
    }

    [RelayCommand]
    private void RequestClose() => CloseRequested?.Invoke(this);

    // ---- Loading ------------------------------------------------------------------------------------------

    private void Load()
    {
        Pages.Clear();
        for (var i = 0; i < _pdf.PageCount; i++) Pages.Add(new PageViewModel(this, i, _pdf.GetPageSize(i)));

        Outline.Clear();
        _outlinePicks = [];
        foreach (var item in _pdf.GetOutline()) Outline.Add(new OutlineNodeViewModel(item));

        Info = _pdf.GetInfo();
        _loadingInfo = true;
        Title = Info.Title;
        Author = Info.Author;
        Subject = Info.Subject;
        Keywords = Info.Keywords;
        _loadingInfo = false;
        InfoRows = BuildInfoRows();
        SelectedPages = [];
        _hitsBySource = [];
        _textRanges.Clear();
        _lastHits = [];
        _hasSearched = false;
        SearchResults.Clear();
        SearchStatus = "";
        CurrentPageIndex = 0;
        Relayout();
        UpdatePageRows();
        _notesInWorkingCopy = false;
        _dirtyNotePages.Clear();
        UpdateModified();
        _ = LoadSignaturesAsync();
        _ = LoadNotesAsync();
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(WorkingPath));
        OnPropertyChanged(nameof(IsUntitled));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(FileSize));
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(InfoRows));
        OnPropertyChanged(nameof(HasOutline));
    }

    /// <summary>Swaps in the file just saved (which becomes the document's file): the plan becomes the new identity.</summary>
    public void ReplaceDocument(IPdfDocument pdf)
    {
        FilePath = pdf.FilePath;
        _hasPendingContent = false;
        Swap(pdf, ownsWorkingFile: false);
    }

    /// <summary>
    /// Swaps in a new working copy that holds unsaved content (inserted pages, stamps). The saved file is untouched
    /// until Save. <paramref name="goTo"/> is the position to show afterwards, or -1 to stay put.
    /// </summary>
    public void ReplaceWorkingCopy(IPdfDocument pdf, int goTo = -1)
    {
        _hasPendingContent = true;
        Swap(pdf, ownsWorkingFile: true, goTo);
    }

    private void Swap(IPdfDocument pdf, bool ownsWorkingFile, int goTo = -1)
    {
        var position = goTo >= 0 ? goTo : CurrentPageIndex;
        var old = _pdf;
        var oldOwned = _ownsWorkingFile;
        _pdf = pdf;
        _ownsWorkingFile = ownsWorkingFile;
        old.Dispose();
        if (oldOwned && !string.Equals(old.FilePath, pdf.FilePath, StringComparison.OrdinalIgnoreCase)) DeleteQuietly(old.FilePath);
        Load();
        GoToPage(Math.Min(position, Pages.Count - 1));
    }

    private static void DeleteQuietly(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void UpdateModified() =>
        IsModified = _hasPendingContent || _notesInWorkingCopy || HasNoteChanges || !Plan.IsIdentity(_pdf.PageCount) || HasInfoEdits;

    // ---- Signatures ----------------------------------------------------------------------------------------

    /// <summary>Checks the file's signatures in the background (building certificate chains can be slow).</summary>
    public async Task LoadSignaturesAsync()
    {
        var load = ++_signatureLoad;
        Signatures.Clear();
        EmptySignatureFields.Clear();
        OnPropertyChanged(nameof(HasSignatures));
        OnPropertyChanged(nameof(HasEmptySignatureFields));
        OnPropertyChanged(nameof(HasNoSignatureItems));
        SignatureStatus = "";
        var pdf = _pdf;
        IsCheckingSignatures = true;
        try
        {
            var (found, fields) = await Task.Run(() => (pdf.GetSignatures(), pdf.GetEmptySignatureFields()));
            if (load != _signatureLoad || _disposed) return;
            foreach (var info in found) Signatures.Add(new SignatureViewModel(info));
            foreach (var field in fields)
            {
                var position = PositionOfSource(field.PageIndex);
                EmptySignatureFields.Add(new SignatureFieldViewModel(field, position));
            }
            SignatureStatus = DescribeSignatures(found);
            if (fields.Count > 0)
                SignatureStatus = (found.Count == 0 ? "" : SignatureStatus + " ") +
                                  (fields.Count == 1 ? "1 signature field is waiting to be signed." : $"{fields.Count} signature fields are waiting to be signed.");
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            if (load == _signatureLoad)
            {
                IsCheckingSignatures = false;
                OnPropertyChanged(nameof(HasSignatures));
                OnPropertyChanged(nameof(HasEmptySignatureFields));
                OnPropertyChanged(nameof(HasNoSignatureItems));
            }
        }
    }

    internal static string DescribeSignatures(IReadOnlyList<SignatureInfo> found)
    {
        if (found.Count == 0) return "";
        var invalid = found.Count(s => s.Status == Documents.SignatureStatus.Invalid);
        var modified = found.Count(s => s.Status == Documents.SignatureStatus.Modified);
        var untrusted = found.Count(s => s.Status is Documents.SignatureStatus.ValidUntrusted or Documents.SignatureStatus.Unknown);
        var noun = found.Count == 1 ? "signature" : "signatures";
        if (invalid > 0) return $"{invalid} of {found.Count} {noun} invalid";
        if (modified > 0) return $"Changed after signing";
        if (untrusted > 0) return found.Count == 1 ? "Signed · signer not trusted here" : $"{found.Count} {noun} · some signers not trusted here";
        return found.Count == 1 ? "Signed · signature valid" : $"{found.Count} valid {noun}";
    }

    private List<InfoRow> BuildInfoRows()
    {
        var rows = new List<InfoRow>();
        void Add(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) rows.Add(new InfoRow(label, value));
        }
        Add("Created", Info.CreationDate);
        Add("Modified", Info.ModificationDate);
        Add("Creator", Info.Creator);
        Add("Producer", Info.Producer);
        Add("Pages", $"{_pdf.PageCount}");
        Add("File size", FormatBytes(_pdf.FileSize));
        Add("Location", FilePath is null ? "Not saved yet" : Path.GetDirectoryName(FilePath) ?? "");
        return rows;
    }

    private void UpdatePageRows()
    {
        var page = CurrentPage;
        var rows = new List<InfoRow>();
        if (page is not null)
        {
            rows.Add(new InfoRow("Page", $"{page.DisplayNumber} of {Pages.Count}"));
            if (page.SourceIndex != CurrentPageIndex) rows.Add(new InfoRow("In file", $"page {page.SourceIndex + 1}"));
            rows.Add(new InfoRow("Size", DescribeSize(page.DisplaySizePoints)));
            if (page.QuarterTurns != 0) rows.Add(new InfoRow("Rotation", $"{page.QuarterTurns * 90}° (unsaved)"));
        }
        if (SelectedPages.Count > 1) rows.Add(new InfoRow("Selected", $"{SelectedPages.Count} pages"));
        PageRows = rows;
        OnPropertyChanged(nameof(PageRows));
    }

    public string PageSizeText => CurrentPage is { } p ? DescribeSize(p.DisplaySizePoints) : "";

    internal static string DescribeSize(PageSize size)
    {
        var w = size.Width / 72;
        var h = size.Height / 72;
        var name = PaperName(size);
        var inches = $"{w:0.##} × {h:0.##} in";
        return name is null ? inches : $"{name} · {inches}";
    }

    internal static string? PaperName(PageSize size)
    {
        (string Name, double W, double H)[] papers =
        [
            ("Letter", 612, 792), ("Legal", 612, 1008), ("Tabloid", 792, 1224),
            ("A3", 842, 1191), ("A4", 595, 842), ("A5", 420, 595),
        ];
        foreach (var (name, w, h) in papers)
        {
            if (Math.Abs(size.Width - w) < 2 && Math.Abs(size.Height - h) < 2) return name;
            if (Math.Abs(size.Width - h) < 2 && Math.Abs(size.Height - w) < 2) return $"{name} landscape";
        }
        return null;
    }

    internal static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    // ---- Layout, zoom and scrolling -------------------------------------------------------------------------

    private void Relayout()
    {
        foreach (var (page, i) in Pages.Select((p, i) => (p, i)))
        {
            page.DisplayNumber = i + 1;
            page.UpdateSizes(Zoom);
        }
        RowSpacing = ReadingMode == ReadingMode.Page ? Math.Max(PageSpacing, Math.Ceiling(_viewportHeight)) : PageSpacing;
        _layout = new PageStackLayout(Pages.Select(p => p.DisplayHeight).ToList(), PagePadding, RowSpacing, ReadingMode);
        RebuildRows();
        OnPropertyChanged(nameof(ExtentHeight));
        UpdateVisiblePages();
    }

    /// <summary>Regroups pages into rows when the order or the mode changed (not on zoom, so pages keep their renders).</summary>
    private void RebuildRows()
    {
        var key = ReadingMode + ":" + string.Join(",", Pages.Select(p => p.GetHashCode()));
        if (key != _rowsKey)
        {
            _rowsKey = key;
            Rows.Clear();
            foreach (var row in _layout.Rows) Rows.Add(new PageRowViewModel(row.Select(i => Pages[i]).ToList()));
        }
        // An odd last page in book mode sits on the left, under the left-hand pages: it keeps an empty right-hand
        // slot beside it. A document of one page has no spreads, so its page is simply centred.
        foreach (var row in Rows)
            row.TrailingSpace = ReadingMode == ReadingMode.Book && row.Pages.Count == 1 && Pages.Count > 1
                ? row.Pages[0].DisplayWidth + SpreadGap : 0;
    }

    partial void OnReadingModeChanged(ReadingMode value)
    {
        var position = CurrentPageIndex;
        Relayout();
        if (FitMode != FitMode.None) ApplyFit();
        GoToPage(position);
    }

    /// <summary>
    /// Mouse wheel in page mode: scrolls within a tall page, then turns the page once scrolled past its edge.
    /// Returns false outside page mode, leaving the viewer to scroll normally.
    /// </summary>
    public bool WheelInPageMode(double notchesDown)
    {
        if (ReadingMode != ReadingMode.Page || Pages.Count == 0) return false;
        if (_turner.Scroll(_layout, CurrentPageIndex, ScrollOffsetY, Math.Max(1, _viewportHeight), notchesDown, DateTime.UtcNow)
            is { } step)
            RequestScroll(step.Offset, animate: step.Turned);
        return true;
    }

    partial void OnZoomChanging(double value) => _zoomAnchor = _layout.AnchorAt(ScrollOffsetY);

    partial void OnZoomChanged(double value)
    {
        Relayout();
        if (_zoomAnchor is { } anchor) RequestScroll(_layout.OffsetFor(anchor.Index, anchor.Fraction));
        _zoomAnchor = null;
    }

    public void SetZoom(double zoom, FitMode mode = FitMode.None)
    {
        FitMode = mode;
        Zoom = ZoomMath.Clamp(zoom);
    }

    public void ZoomIn() => SetZoom(ZoomMath.StepIn(Zoom));
    public void ZoomOut() => SetZoom(ZoomMath.StepOut(Zoom));
    public void ActualSize() => SetZoom(1.0);

    public void FitWidth()
    {
        FitMode = FitMode.Width;
        ApplyFit();
    }

    public void FitPage()
    {
        FitMode = FitMode.Page;
        ApplyFit();
    }

    private void ApplyFit()
    {
        var page = CurrentPage ?? Pages.FirstOrDefault();
        if (page is null || _viewportWidth <= 0) return;
        var size = page.DisplaySizePoints;
        // A book spread is two pages wide (the gap between them is screen space, so it comes off the viewport).
        var spread = ReadingMode == ReadingMode.Book;
        var width = spread ? size.Width * 2 : size.Width;
        var viewportWidth = spread ? _viewportWidth - SpreadGap : _viewportWidth;
        Zoom = FitMode switch
        {
            FitMode.Width => ZoomMath.FitWidth(width, viewportWidth, PagePadding),
            FitMode.Page => ZoomMath.FitPage(width, size.Height, viewportWidth, _viewportHeight, PagePadding),
            _ => Zoom,
        };
    }

    /// <summary>The viewer's visible area changed size.</summary>
    public void SetViewport(double width, double height)
    {
        if (Math.Abs(width - _viewportWidth) < 0.5 && Math.Abs(height - _viewportHeight) < 0.5) return;
        var heightChanged = Math.Abs(height - _viewportHeight) >= 0.5;
        _viewportWidth = width;
        _viewportHeight = height;
        if (FitMode != FitMode.None) ApplyFit();
        if (ReadingMode == ReadingMode.Page && heightChanged)
        {
            // The gap between pages follows the window height; keep the current page in view.
            var position = CurrentPageIndex;
            Relayout();
            if (Pages.Count > 0) RequestScroll(_layout.CenteredOffset(position, _viewportHeight));
        }
        UpdateVisiblePages();
    }

    /// <summary>The viewer scrolled.</summary>
    public void UpdateScroll(double offsetY)
    {
        ScrollOffsetY = offsetY;
        if (Pages.Count > 0) CurrentPageIndex = _layout.CurrentPage(offsetY, Math.Max(1, _viewportHeight));
        UpdateVisiblePages();
    }

    private void UpdateVisiblePages()
    {
        var (first, last) = _layout.VisibleRange(ScrollOffsetY, Math.Max(1, _viewportHeight), extraPages: 1);
        for (var i = 0; i < Pages.Count; i++) Pages[i].IsInView = i >= first && i <= last;
    }

    partial void OnCurrentPageIndexChanged(int value)
    {
        UpdatePageRows();
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(PageSizeText));
    }

    public void GoToPage(int position) => GoToPage(position, animate: false);

    private void GoToPage(int position, bool animate)
    {
        if (Pages.Count == 0) return;
        position = Math.Clamp(position, 0, Pages.Count - 1);
        CurrentPageIndex = _layout.Rows.Count > 0 ? _layout.Rows[_layout.RowOf(position)][0] : position;
        RequestScroll(ReadingMode == ReadingMode.Page ? _layout.CenteredOffset(position, Math.Max(1, _viewportHeight))
            : _layout.OffsetFor(position), animate);
    }

    /// <summary>Goes to where page <paramref name="sourceIndex"/> of the file now sits, if it is still there.</summary>
    public bool GoToSourcePage(int sourceIndex)
    {
        var position = PositionOfSource(sourceIndex);
        if (position < 0) return false;
        GoToPage(position);
        return true;
    }

    /// <summary>The next page, or the next spread in book mode.</summary>
    public void NextPage() => GoToPage(_layout.StepRow(CurrentPageIndex, 1));
    public void PreviousPage() => GoToPage(_layout.StepRow(CurrentPageIndex, -1));
    public void FirstPage() => GoToPage(0);
    public void LastPage() => GoToPage(Pages.Count - 1);

    // ---- Text selection -----------------------------------------------------------------------------------------

    /// <summary>One selected run of text: from an anchor to a focus, each a (page position, character) pair.</summary>
    private sealed record TextRange((int Position, int Char) Anchor, (int Position, int Char) Focus);

    private readonly List<TextRange> _textRanges = [];
    private Dictionary<int, PageTextLayout> _layouts = [];
    private IPdfDocument? _layoutsOf;

    public bool HasTextSelection => SelectedSpans().Any(s => !s.IsEmpty);

    /// <summary>The page's characters and boxes (cached per working copy).</summary>
    public PageTextLayout LayoutFor(int position)
    {
        if (position < 0 || position >= Pages.Count) return PageTextLayout.Empty;
        if (!ReferenceEquals(_layoutsOf, _pdf))
        {
            _layouts = [];
            _layoutsOf = _pdf;
        }
        var source = Pages[position].SourceIndex;
        if (_layouts.TryGetValue(source, out var layout)) return layout;
        try { layout = _pdf.GetTextLayout(source); }
        catch (Exception e) when (e is ObjectDisposedException or ArgumentOutOfRangeException) { layout = PageTextLayout.Empty; }
        _layouts[source] = layout;
        return layout;
    }

    /// <summary>
    /// Starts, adds or extends a text selection at a point on a page (displayed-page points).
    /// <paramref name="add"/> (Ctrl) starts another range and keeps the others; <paramref name="extend"/> (Shift)
    /// moves the end of the latest range here, across pages if need be. Returns false where there's no text.
    /// </summary>
    public bool BeginTextSelection(int position, double x, double y, bool add, bool extend)
    {
        var hit = CharAtPoint(position, x, y);
        if (extend && _textRanges.Count > 0)
        {
            if (hit < 0) return false;
            _textRanges[^1] = _textRanges[^1] with { Focus = (position, hit) };
            UpdateTextSelection();
            return true;
        }
        if (!add) _textRanges.Clear();
        if (hit < 0)
        {
            UpdateTextSelection();
            return false;
        }
        _textRanges.Add(new TextRange((position, hit), (position, hit)));
        UpdateTextSelection();
        return true;
    }

    /// <summary>Drags the end of the latest range to a point.</summary>
    public void ExtendTextSelection(int position, double x, double y)
    {
        if (_textRanges.Count == 0) return;
        var hit = CharAtPoint(position, x, y);
        if (hit < 0) return;
        _textRanges[^1] = _textRanges[^1] with { Focus = (position, hit) };
        UpdateTextSelection();
    }

    /// <summary>Selects the word (double-click) or paragraph (triple-click) at a point; Ctrl keeps the others.</summary>
    public bool SelectUnitAt(int position, double x, double y, bool paragraph, bool add)
    {
        var hit = CharAtPoint(position, x, y, nearest: false);
        if (hit < 0) return false;
        var layout = LayoutFor(position);
        var (start, end) = paragraph ? layout.ParagraphAt(hit) : layout.WordAt(hit);
        if (end <= start) return false;
        if (!add) _textRanges.Clear();
        else if (_textRanges.Count > 0 && _textRanges[^1].Anchor.Position == position &&
                 Math.Abs(_textRanges[^1].Anchor.Char - hit) <= 1 && _textRanges[^1].Anchor == _textRanges[^1].Focus)
            _textRanges.RemoveAt(_textRanges.Count - 1); // the click that began this double-click
        _textRanges.Add(new TextRange((position, start), (position, end - 1)));
        UpdateTextSelection();
        return true;
    }

    public void ClearTextSelection()
    {
        if (_textRanges.Count == 0) return;
        _textRanges.Clear();
        UpdateTextSelection();
    }

    private int CharAtPoint(int position, double x, double y, bool nearest = true)
    {
        if (position < 0 || position >= Pages.Count) return -1;
        var page = Pages[position];
        // Displayed points → the unturned page the text layout is in.
        var point = new PageRect(x, y, 0, 0).Unrotated(page.DisplaySizePoints, page.QuarterTurns);
        return LayoutFor(position).CharAt(point.X, point.Y, nearest);
    }

    /// <summary>The selection as spans, in the order the ranges were made; each range in reading order.</summary>
    public IReadOnlyList<(int Position, TextSpan Span)> SelectedSpanPositions()
    {
        var spans = new List<(int, TextSpan)>();
        foreach (var range in _textRanges)
        {
            var (a, b) = range.Anchor.CompareTo(range.Focus) <= 0 ? (range.Anchor, range.Focus) : (range.Focus, range.Anchor);
            for (var p = a.Position; p <= b.Position && p < Pages.Count; p++)
            {
                var layout = LayoutFor(p);
                var start = p == a.Position ? a.Char : 0;
                var end = p == b.Position ? b.Char + 1 : layout.Length;
                if (end > start) spans.Add((p, new TextSpan(Pages[p].SourceIndex, start, end)));
            }
        }
        return spans;
    }

    public IReadOnlyList<TextSpan> SelectedSpans() => SelectedSpanPositions().Select(s => s.Span).ToList();

    /// <summary>The selected text, one paragraph per range (in the order they were selected).</summary>
    public string SelectedText()
    {
        var parts = new List<string>();
        foreach (var range in _textRanges)
        {
            var (a, b) = range.Anchor.CompareTo(range.Focus) <= 0 ? (range.Anchor, range.Focus) : (range.Focus, range.Anchor);
            var text = string.Join(" ", Enumerable.Range(a.Position, Math.Max(0, Math.Min(b.Position, Pages.Count - 1) - a.Position + 1)).Select(p =>
            {
                var layout = LayoutFor(p);
                return layout.TextFor(p == a.Position ? a.Char : 0, p == b.Position ? b.Char + 1 : layout.Length);
            }).Where(t => t.Length > 0));
            if (text.Length > 0) parts.Add(text);
        }
        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    /// <summary>The selection as readable passages, each with the page it starts on.</summary>
    public IReadOnlyList<(int Position, string Text)> SelectedPassages()
    {
        var passages = new List<(int, string)>();
        foreach (var (position, span) in SelectedSpanPositions())
        {
            var text = LayoutFor(position).TextFor(span.Start, span.End);
            if (text.Length > 0) passages.Add((position, text));
        }
        return passages;
    }

    private void UpdateTextSelection()
    {
        var byPosition = SelectedSpanPositions().ToLookup(s => s.Position, s => s.Span);
        for (var p = 0; p < Pages.Count; p++)
        {
            var page = Pages[p];
            if (!byPosition.Contains(p))
            {
                if (page.SelectionRects.Count > 0) page.SelectionRects = [];
                continue;
            }
            var layout = LayoutFor(p);
            page.SelectionRects = byPosition[p]
                .SelectMany(span => layout.RectsFor(span.Start, span.End))
                .Select(r => r.Rotated(page.BaseSize, page.QuarterTurns)).ToList();
        }
        OnPropertyChanged(nameof(HasTextSelection));
    }

    /// <summary>Scrolls just enough to show a rectangle of a page (displayed-page points) if it's out of view.</summary>
    public void Reveal(int position, PageRect rect)
    {
        if (position < 0 || position >= Pages.Count) return;
        var page = Pages[position];
        var scale = page.DisplayHeight / Math.Max(1, page.DisplaySizePoints.Height);
        var top = _layout.TopOf(position) + rect.Y * scale;
        var bottom = top + rect.Height * scale;
        if (position != CurrentPageIndex) CurrentPageIndex = position;
        // Keep clear of the bottom, where the reading bar floats.
        if (top >= ScrollOffsetY + 8 && bottom <= ScrollOffsetY + _viewportHeight - 96) return;
        RequestScroll(ClampToPageInPageMode(position, Math.Max(0, top - _viewportHeight / 3)), animate: true);
    }

    /// <summary>Marks the passage being read aloud (null clears it).</summary>
    public void ShowReading(int position, TextSpan? span)
    {
        foreach (var page in Pages) if (page.ReadingRects.Count > 0) page.ReadingRects = [];
        if (span is not { } s || position < 0 || position >= Pages.Count) return;
        var target = Pages[position];
        target.ReadingRects = LayoutFor(position).RectsFor(s.Start, s.End).Select(r => r.Rotated(target.BaseSize, target.QuarterTurns)).ToList();
        if (target.ReadingRects.Count > 0)
        {
            var first = target.ReadingRects[0];
            Reveal(position, first);
        }
    }

    // ---- Assistant ---------------------------------------------------------------------------------------------

    private Dictionary<int, string> _pageTexts = [];
    private IPdfDocument? _pageTextsOf;

    /// <summary>Each page's text in the current order (cached per working copy), read off the UI thread.</summary>
    public async Task<IReadOnlyList<string>> PageTextsAsync(CancellationToken cancellationToken = default)
    {
        var pdf = _pdf;
        if (!ReferenceEquals(pdf, _pageTextsOf))
        {
            _pageTexts = [];
            _pageTextsOf = pdf;
        }
        var cache = _pageTexts;
        var sources = Pages.Select(p => p.SourceIndex).ToList();
        var missing = sources.Where(i => !cache.ContainsKey(i)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var read = await Task.Run(() =>
            {
                var texts = new Dictionary<int, string>();
                foreach (var i in missing)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try { texts[i] = pdf.GetPageText(i); }
                    catch (ObjectDisposedException) { texts[i] = ""; }
                }
                return texts;
            }, cancellationToken);
            foreach (var (k, v) in read) cache[k] = v;
        }
        return sources.Select(i => cache.TryGetValue(i, out var t) ? t : "").ToList();
    }

    /// <summary>The bookmarks as indented lines with the page each one now sits on.</summary>
    public string OutlineText(int maxLines = 80)
    {
        var lines = new List<string>();
        void Walk(IEnumerable<OutlineNodeViewModel> nodes, int depth)
        {
            foreach (var node in nodes)
            {
                if (lines.Count >= maxLines || depth > 2) return;
                var position = node.SourcePageIndex >= 0 ? PositionOfSource(node.SourcePageIndex) : -1;
                lines.Add(new string(' ', depth * 2) + "- " + node.Title + (position >= 0 ? $" (p. {position + 1})" : ""));
                Walk(node.Children, depth + 1);
            }
        }
        Walk(Outline, 0);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Moves the page at <paramref name="from"/> to <paramref name="to"/> (positions, 0-based).</summary>
    public bool MovePageTo(int from, int to)
    {
        if (from < 0 || from >= Pages.Count || to < 0 || to >= Pages.Count) return false;
        if (from == to) return true;
        Pages.Move(from, to);
        SelectedPages = [];
        Relayout();
        GoToPage(to, animate: true);
        PlanChanged();
        return true;
    }

    private int PositionOfSource(int sourceIndex)
    {
        for (var i = 0; i < Pages.Count; i++)
            if (Pages[i].SourceIndex == sourceIndex) return i;
        return -1;
    }

    private void RequestScroll(double offset, bool animate = false)
    {
        ScrollOffsetY = offset;
        UpdateVisiblePages();
        ScrollRequested?.Invoke(offset, animate);
    }

    internal Task<RenderedPage> RenderAsync(PageViewModel page, int pixelWidth, int pixelHeight, CancellationToken ct)
    {
        var pdf = _pdf;
        var source = page.SourceIndex;
        var turns = page.QuarterTurns;
        return _queue.Enqueue(() => pdf.Render(source, pixelWidth, pixelHeight, turns), ct);
    }

    // ---- Organize ------------------------------------------------------------------------------------------

    public void SetSelection(IEnumerable<PageViewModel> pages)
    {
        SelectedPages = pages.ToList();
        UpdatePageRows();
    }

    private List<OutlineNodeViewModel> _outlinePicks = [];

    /// <summary>Outline entries picked in the Outline panel (Ctrl/Shift-click), in the order picked.</summary>
    public IReadOnlyList<OutlineNodeViewModel> OutlinePicks => _outlinePicks;

    public void SetOutlinePicks(IEnumerable<OutlineNodeViewModel> picks) =>
        _outlinePicks = picks.Where(p => p.SourcePageIndex >= 0).Distinct().ToList();

    /// <summary>The pages each picked outline entry covers, in the order picked, each page once.</summary>
    public IReadOnlyList<int> OutlinePickPositions()
    {
        var roots = Outline.Select(n => n.Item).ToList();
        var positions = new List<int>();
        var seen = new HashSet<int>();
        foreach (var pick in _outlinePicks)
        {
            if (OutlineSections.Range(roots, pick.Item, SourcePageCount) is not var (start, end)) continue;
            for (var p = 0; p < Pages.Count; p++)
            {
                var source = Pages[p].SourceIndex;
                if (source >= start && source < end && seen.Add(p)) positions.Add(p);
            }
        }
        return positions;
    }

    /// <summary>Positions the organize commands act on: the selection, or else the current page.</summary>
    public IReadOnlyList<int> TargetPositions()
    {
        var positions = SelectedPages.Select(p => Pages.IndexOf(p)).Where(i => i >= 0).Distinct().Order().ToList();
        if (positions.Count == 0 && CurrentPage is not null) positions.Add(CurrentPageIndex);
        return positions;
    }

    public void RotatePages(int quarterTurns) => RotatePagesAt(TargetPositions(), quarterTurns);

    /// <summary>Turns only the page being read, whatever is selected.</summary>
    public void RotateCurrentPage(int quarterTurns)
    {
        if (CurrentPage is not null) RotatePagesAt([CurrentPageIndex], quarterTurns);
    }

    private void RotatePagesAt(IReadOnlyList<int> positions, int quarterTurns)
    {
        if (positions.Count == 0) return;
        foreach (var i in positions)
        {
            var page = Pages[i];
            page.QuarterTurns = (page.QuarterTurns + quarterTurns + 4) & 3;
            ApplyHighlights(page);
        }
        Relayout();
        RequestScroll(_layout.OffsetFor(positions[0]));
        PlanChanged();
    }

    /// <summary>Removes the target pages. Returns false (and does nothing) if that would remove every page.</summary>
    public bool DeletePages()
    {
        var positions = TargetPositions();
        if (positions.Count == 0 || positions.Count >= Pages.Count) return false;
        foreach (var i in positions.OrderDescending()) Pages.RemoveAt(i);
        SelectedPages = [];
        Relayout();
        GoToPage(Math.Min(positions[0], Pages.Count - 1));
        PlanChanged();
        return true;
    }

    /// <summary>Moves the target pages one place up (-1) or down (+1) together.</summary>
    public void MovePages(int direction)
    {
        var positions = TargetPositions();
        if (positions.Count == 0) return;
        var order = PagePlan.Identity(Pages.Count).Move(positions, direction).Pages.Select(p => Pages[p.SourceIndex]).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            var from = Pages.IndexOf(order[i]);
            if (from != i) Pages.Move(from, i);
        }
        Relayout();
        var moved = PagePlan.MovedPositions(order.Count, positions, direction);
        // Glide after the moved page so the reorder is visible even when one page fills the view.
        if (moved.Count > 0) GoToPage(moved[0], animate: true);
        PlanChanged();
    }

    private void PlanChanged()
    {
        ClearTextSelection();
        UpdateModified();
        UpdatePageRows();
        OnPropertyChanged(nameof(PageSizeText));
        RebuildSearchResults();
        SortNotes();
    }

    // ---- Search --------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task SearchAsync()
    {
        _searchCts?.Cancel();
        var text = SearchText.Trim();
        if (text.Length == 0)
        {
            ClearSearch();
            return;
        }

        var cts = _searchCts = new CancellationTokenSource();
        IsSearching = true;
        SearchStatus = "Searching…";
        try
        {
            var pdf = _pdf;
            var matchCase = MatchCase;
            var hits = await Task.Run(() => pdf.Search(text, matchCase, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _disposed) return;
            _hitsBySource = hits.GroupBy(h => h.PageIndex)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<PageRect>)g.SelectMany(h => h.Rects).ToList());
            _lastHits = hits;
            _hasSearched = true;
            RebuildSearchResults();
            if (SearchResults.Count > 0) SelectedSearchResult = SearchResults[0];
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            SearchStatus = $"Search failed: {e.Message}";
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) IsSearching = false;
        }
    }

    public void ClearSearch()
    {
        _searchCts?.Cancel();
        _hitsBySource = [];
        _lastHits = [];
        _hasSearched = false;
        SearchResults.Clear();
        SelectedSearchResult = null;
        SearchStatus = "";
        foreach (var page in Pages) ApplyHighlights(page);
    }

    /// <summary>Lists matches in the document's current page order, skipping pages that were deleted.</summary>
    private void RebuildSearchResults()
    {
        SearchResults.Clear();
        SelectedSearchResult = null;
        var bySource = _lastHits.GroupBy(h => h.PageIndex).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var page in Pages)
        {
            if (!bySource.TryGetValue(page.SourceIndex, out var hits)) continue;
            var rectIndex = 0;
            foreach (var hit in hits)
            {
                SearchResults.Add(new SearchResultViewModel(hit with { PageIndex = page.DisplayNumber - 1 }, rectIndex));
                rectIndex += hit.Rects.Count;
            }
        }
        foreach (var page in Pages) ApplyHighlights(page);

        if (!_hasSearched) return;
        SearchStatus = (_lastHits.Count, SearchResults.Count) switch
        {
            (0, _) => "No matches.",
            (_, 0) => "No matches on the remaining pages.",
            (_, 1) => "1 match",
            var (_, n) => $"{n} matches",
        };
    }

    private void ApplyHighlights(PageViewModel page)
    {
        page.Highlights = _hitsBySource.TryGetValue(page.SourceIndex, out var rects)
            ? rects.Select(r => r.Rotated(page.BaseSize, page.QuarterTurns)).ToList()
            : [];
        page.ActiveHighlight = -1;
        ApplyNoteMarks(page);
    }

    partial void OnSelectedSearchResultChanged(SearchResultViewModel? value)
    {
        foreach (var page in Pages) page.ActiveHighlight = -1;
        if (value is null || value.Hit.PageIndex >= Pages.Count) return;

        var position = value.Hit.PageIndex;
        var page2 = Pages[position];
        page2.ActiveHighlight = value.MatchOnPage;
        CurrentPageIndex = position;

        // Put the match about a third of the way down the viewport.
        var scale = page2.DisplayHeight / page2.DisplaySizePoints.Height;
        var y = page2.Highlights.Count > value.MatchOnPage ? page2.Highlights[value.MatchOnPage].Y * scale : 0;
        RequestScroll(ClampToPageInPageMode(position, Math.Max(0, _layout.TopOf(position) + y - _viewportHeight / 3)));
    }

    /// <summary>In page mode, keeps an offset on page <paramref name="position"/> (never in the gap around it).</summary>
    private double ClampToPageInPageMode(int position, double offset)
    {
        if (ReadingMode != ReadingMode.Page) return offset;
        var (min, max) = _layout.RangeOf(position, Math.Max(1, _viewportHeight));
        return Math.Clamp(offset, min, max);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _searchCts?.Cancel();
        _pdf.Dispose();
        if (_ownsWorkingFile) DeleteQuietly(_pdf.FilePath);
    }
}
