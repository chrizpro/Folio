using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Folio.Controls;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Writing;
using Folio.PdfTests;
using Folio.Pdf.Signing;
using Folio.Printing;
using Folio.Services;
using Folio.Signing;
using Folio.ViewModels;
using Folio.Views;

[assembly: AvaloniaTestApplication(typeof(Folio.UITests.TestApp))]

namespace Folio.UITests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Scripted answers for file pickers and message boxes.</summary>
public sealed class FakeDialogs : IDialogService
{
    public Queue<IReadOnlyList<string>> OpenAnswers { get; } = new();
    public Queue<string?> SaveAnswers { get; } = new();
    public Queue<string?> FolderAnswers { get; } = new();
    public bool ConfirmAnswer { get; set; } = true;
    public List<string> Messages { get; } = [];

    public Queue<string?> PromptAnswers { get; } = new();
    public Queue<PrintOptions?> PrintAnswers { get; } = new();
    public List<PrintDialogContext> PrintContexts { get; } = [];
    public List<string> OpenTitles { get; } = [];

    public Task<IReadOnlyList<string>> PickFilesAsync(string title, FileKind kind, bool allowMultiple)
    {
        OpenTitles.Add(title);
        return Task.FromResult(OpenAnswers.Count > 0 ? OpenAnswers.Dequeue() : (IReadOnlyList<string>)[]);
    }

    public Task<string?> PromptAsync(string title, string message, string initial = "", bool isPassword = false) =>
        Task.FromResult(PromptAnswers.Count > 0 ? PromptAnswers.Dequeue() : null);

    public Task<PrintOptions?> ShowPrintDialogAsync(PrintDialogContext context)
    {
        PrintContexts.Add(context);
        return Task.FromResult(PrintAnswers.Count > 0 ? PrintAnswers.Dequeue() : null);
    }

    public Task<string?> PickSaveFileAsync(string title, string suggestedName) =>
        Task.FromResult(SaveAnswers.Count > 0 ? SaveAnswers.Dequeue() : null);

    public Task<string?> PickFolderAsync(string title) =>
        Task.FromResult(FolderAnswers.Count > 0 ? FolderAnswers.Dequeue() : null);

    public Task ShowMessageAsync(string title, string message)
    {
        Messages.Add($"{title}: {message}");
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        Messages.Add($"{title}: {message}");
        return Task.FromResult(ConfirmAnswer);
    }
}

/// <summary>A certificate store holding whatever the test puts in it.</summary>
public sealed class FakeCertificates : ICertificateStore
{
    public List<SigningCertificate> Available { get; } = [];

    public IReadOnlyList<SigningCertificate> FindSigningCertificates() => Available.ToList();

    public SigningCertificate LoadFromFile(string path, string password) => new SystemCertificateStore().LoadFromFile(path, password);
}

public sealed class MainWindowTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeCertificates _certificates = new();
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public MainWindowTests()
    {
        _vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Certificates = _certificates }, _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private string Sample(string name = "sample.pdf") => MiniPdf.Write(_dir.File(name),
        [new("Alpha page"), new("Beta page", 792, 612), new("Gamma page")],
        title: "Sample", outline: [("Start", 0), ("Wide", 1), ("End", 2)]);

    private async Task<DocumentViewModel> OpenSampleAsync()
    {
        await _vm.OpenFilesAsync([Sample()]);
        await Settle();
        return _vm.ActiveDocument!;
    }

    /// <summary>Runs layout and queued UI work until <paramref name="done"/> holds (or a few seconds pass).</summary>
    private async Task Settle(Func<bool>? done = null)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            if (done is null ? i >= 5 : done()) return;
            await Task.Delay(10);
        }
        Assert.Fail("Timed out waiting for the UI.");
    }

    private T Named<T>(string name) where T : Control => _window.FindControl<T>(name)!;

    [AvaloniaFact]
    public async Task Opening_a_file_shows_its_pages_tab_thumbnails_and_status()
    {
        var doc = await OpenSampleAsync();

        Assert.Equal("sample.pdf — Folio", _window.Title);
        Assert.Equal(3, Named<ItemsControl>("PageList").ItemCount);
        Assert.Equal(3, Named<ListBox>("ThumbList").ItemCount);
        Assert.Single(_vm.Documents);
        Assert.Equal("Page 1 of 3", _vm.PageStatus);
        Assert.Equal("Sample", doc.Title);
        Assert.Equal(3, doc.Outline.Count);

        // The first page really renders through PDFium into the viewer.
        await Settle(() => _window.GetVisualDescendants().OfType<PageView>().Any(p => !p.IsThumbnail && p.HasCurrentRender));
    }

    [AvaloniaFact]
    public async Task Opening_the_same_file_twice_reuses_its_tab()
    {
        await OpenSampleAsync();
        await _vm.OpenFilesAsync([_dir.File("sample.pdf")]);
        Assert.Single(_vm.Documents);
    }

    [AvaloniaFact]
    public async Task A_damaged_file_reports_instead_of_opening()
    {
        var junk = _dir.File("junk.pdf");
        File.WriteAllText(junk, "nope");
        await _vm.OpenFilesAsync([junk]);
        Assert.Empty(_vm.Documents);
        Assert.Contains(_dialogs.Messages, m => m.Contains("junk.pdf"));
    }

    [AvaloniaFact]
    public async Task Fit_width_sizes_the_page_to_the_viewer()
    {
        var doc = await OpenSampleAsync();
        doc.FitWidth();
        await Settle();
        var viewport = Named<ScrollViewer>("PageScroller").Viewport.Width;
        Assert.InRange(doc.Pages[0].DisplayWidth, viewport - 2 * DocumentViewModel.PagePadding - 2, viewport);

        var before = doc.Zoom;
        _vm.ZoomInCommand.Execute(null);
        Assert.True(doc.Zoom > before);
        Assert.Equal(FitMode.None, doc.FitMode);
    }

    [AvaloniaFact]
    public async Task Organizing_then_saving_writes_the_new_page_order()
    {
        var doc = await OpenSampleAsync();
        var path = doc.FilePath!;

        doc.GoToPage(0);
        _vm.RotateRightCommand.Execute(null);              // Alpha turned
        _vm.MoveDownCommand.Execute(null);                 // [Beta, Alpha↻, Gamma]
        Assert.Equal(1, doc.CurrentPageIndex);
        doc.GoToPage(2);
        _vm.DeletePagesCommand.Execute(null);              // [Beta, Alpha↻]
        await Settle();

        Assert.True(doc.IsModified);
        Assert.EndsWith("• — Folio", _window.Title);
        Assert.Equal([1, 0], doc.Pages.Select(p => p.SourceIndex));
        Assert.True(_vm.SaveCommand.CanExecute(null));

        await _vm.SaveCommand.ExecuteAsync(null);
        await Settle();

        Assert.False(doc.IsModified);
        Assert.Equal(2, doc.Pages.Count);
        using var saved = new PdfiumEngine().Open(path);
        Assert.Equal(2, saved.PageCount);
        Assert.Equal(0, Assert.Single(saved.Search("Beta", true)).PageIndex);
        Assert.Equal(new Documents.PageSize(792, 612), saved.GetPageSize(1)); // Alpha, turned
    }

    [AvaloniaFact]
    public async Task Deleting_every_page_is_refused()
    {
        var doc = await OpenSampleAsync();
        doc.SetSelection(doc.Pages);
        await _vm.DeletePagesCommand.ExecuteAsync(null);
        Assert.Equal(3, doc.Pages.Count);
        Assert.False(doc.IsModified);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("Can't delete every page"));
    }

    [AvaloniaFact]
    public async Task Search_lists_matches_highlights_them_and_jumps_to_the_page()
    {
        var doc = await OpenSampleAsync();
        _vm.FindCommand.Execute(null);
        Assert.True(_vm.IsSearchPanel);

        doc.SearchText = "gamma";
        await doc.SearchCommand.ExecuteAsync(null);
        await Settle();

        var result = Assert.Single(doc.SearchResults);
        Assert.Equal("Page 3", result.PageLabel);
        Assert.Same(result, doc.SelectedSearchResult);
        Assert.Equal(2, doc.CurrentPageIndex);
        Assert.Single(doc.Pages[2].Highlights);
        Assert.Equal(0, doc.Pages[2].ActiveHighlight);
        Assert.Equal("1 match", doc.SearchStatus);

        doc.SearchText = "nothing like this";
        await doc.SearchCommand.ExecuteAsync(null);
        Assert.Empty(doc.SearchResults);
        Assert.Equal("No matches.", doc.SearchStatus);
        Assert.Empty(doc.Pages[2].Highlights);
    }

    [AvaloniaFact]
    public async Task Search_results_follow_page_edits()
    {
        var doc = await OpenSampleAsync();
        doc.SearchText = "page";
        await doc.SearchCommand.ExecuteAsync(null);
        Assert.Equal(3, doc.SearchResults.Count);

        doc.GoToPage(0);
        _vm.DeletePagesCommand.Execute(null);
        await Settle();
        Assert.Equal(["Page 1", "Page 2"], doc.SearchResults.Select(r => r.PageLabel));
        Assert.Contains("Beta", doc.SearchResults[0].Snippet);
    }

    [AvaloniaFact]
    public async Task Outline_entries_navigate()
    {
        var doc = await OpenSampleAsync();
        _vm.IsOutlinePanel = true;
        await Settle();
        Named<TreeView>("OutlineTree").SelectedItem = doc.Outline[2];
        Assert.Equal(2, doc.CurrentPageIndex);
    }

    [AvaloniaFact]
    public async Task Closing_a_modified_document_asks_first()
    {
        var doc = await OpenSampleAsync();
        _vm.RotateLeftCommand.Execute(null);

        _dialogs.ConfirmAnswer = false;
        await _vm.CloseCommand.ExecuteAsync(null);
        Assert.Single(_vm.Documents);

        _dialogs.ConfirmAnswer = true;
        await _vm.CloseCommand.ExecuteAsync(doc);
        Assert.Empty(_vm.Documents);
        Assert.True(_vm.HasNoDocument);
        Assert.Equal("Folio", _window.Title);
    }

    [AvaloniaFact]
    public async Task Split_writes_files_and_rejects_bad_ranges()
    {
        await OpenSampleAsync();
        var outDir = Path.Combine(_dir.Path, "parts");
        Directory.CreateDirectory(outDir);

        _vm.SplitRanges = "2-9";
        await _vm.SplitCommand.ExecuteAsync(null);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("Check the page ranges"));
        Assert.Empty(Directory.GetFiles(outDir));

        _vm.SplitRanges = "every 2";
        _dialogs.FolderAnswers.Enqueue(outDir);
        await _vm.SplitCommand.ExecuteAsync(null);
        Assert.Equal(2, Directory.GetFiles(outDir, "*.pdf").Length);
        Assert.StartsWith("Wrote 2 files", _vm.StatusMessage);
    }

    [AvaloniaFact]
    public async Task Extract_and_combine_open_their_results()
    {
        var doc = await OpenSampleAsync();
        doc.SetSelection([doc.Pages[0], doc.Pages[2]]);
        _dialogs.SaveAnswers.Enqueue(_dir.File("extract.pdf"));
        await _vm.ExtractPagesCommand.ExecuteAsync(null);
        Assert.Equal(2, _vm.Documents.Count);
        Assert.Equal("extract.pdf", _vm.ActiveDocument!.FileName);
        Assert.Equal(2, _vm.ActiveDocument.Pages.Count);

        var other = MiniPdf.Write(_dir.File("zzz.pdf"), "Zed");
        _dialogs.OpenAnswers.Enqueue([other, _dir.File("extract.pdf")]);
        _dialogs.SaveAnswers.Enqueue(_dir.File("combined.pdf"));
        await _vm.CombineFilesCommand.ExecuteAsync(null);
        Assert.Equal("combined.pdf", _vm.ActiveDocument!.FileName);
        Assert.Equal(3, _vm.ActiveDocument.Pages.Count);
        // Combined by file name: extract.pdf's two pages come before zzz.pdf.
        Assert.Equal(2, _vm.ActiveDocument.Pages.Count(p => p.SourceIndex < 2));
    }

    [AvaloniaFact]
    public async Task Tabs_switch_documents_and_remember_each_ones_page()
    {
        var first = await OpenSampleAsync();
        first.GoToPage(2);
        await Settle();
        await _vm.OpenFilesAsync([MiniPdf.Write(_dir.File("second.pdf"), "One", "Two")]);
        await Settle();
        Assert.Equal(2, _vm.Documents.Count);
        Assert.Equal("second.pdf", _vm.ActiveDocument!.FileName);

        Named<ListBox>("DocTabs").SelectedItem = first;
        await Settle();
        Assert.Same(first, _vm.ActiveDocument);
        Assert.Equal(2, first.CurrentPageIndex);
    }
}
