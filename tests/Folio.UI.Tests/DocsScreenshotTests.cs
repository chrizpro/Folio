using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.Assistant;
using Folio.Documents;
using Folio.Pdf.Signing;
using Folio.PdfTests;
using Folio.Printing;
using Folio.Services;
using Folio.Settings;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

/// <summary>
/// Renders the screenshots used by the user guide (docs/public/screenshots) from the bundled sample PDF.
/// Runs only when FOLIO_DOCS_SHOTS names the output folder:
/// <code>$env:FOLIO_DOCS_SHOTS = "$PWD/docs/public/screenshots"; dotnet test tests/Folio.UI.Tests --filter FullyQualifiedName~DocsScreenshot</code>
/// </summary>
public sealed class DocsScreenshotTests
{
    private static string? OutDir => Environment.GetEnvironmentVariable("FOLIO_DOCS_SHOTS");

    private static string SamplePdf()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Folio.slnx")))
                return Path.Combine(dir.FullName, "samples", "Q3 Board Report.pdf");
        throw new FileNotFoundException("Could not find the repository root (Folio.slnx).");
    }

    private static async Task Shot(Window window, string name)
    {
        for (var i = 0; i < 60; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.UpdateLayout();
            await Task.Delay(15);
        }
        window.CaptureRenderedFrame()?.Save(Path.Combine(OutDir!, name));
    }

    [AvaloniaFact]
    public async Task Capture_guide_screenshots()
    {
        if (string.IsNullOrEmpty(OutDir)) return;
        Directory.CreateDirectory(OutDir);
        using var temp = new TempDir();
        // Show a neutral location (not the developer's own folders) in the inspector and Recent list.
        var shownDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "Folio guide");
        Directory.CreateDirectory(shownDir);
        var pdf = Path.Combine(shownDir, "Q3 Board Report.pdf");
        File.Copy(SamplePdf(), pdf, overwrite: true);
        try { await Capture(temp, pdf); }
        finally { try { Directory.Delete(shownDir, recursive: true); } catch (IOException) { } }
    }

    private static async Task Capture(TempDir temp, string pdf)
    {

        var certificates = new FakeCertificates();
        certificates.Available.Add(SystemCertificateStore.Describe(TestAssets.Certificate("DOE.JANE.A.1234567890")) with { IsSmartCard = true });
        var assistant = new GuideAssistant(
            "Revenue grew 18% quarter over quarter, to $4.2M, on a 91% renewal rate in the enterprise tier (p. 2, p. 4). " +
            "Cash on hand is $11.6M, about 26 months of runway (p. 5). The board is asked to approve a revised hiring plan " +
            "that adds six roles in Q4 (p. 6). The main risks are customer concentration and currency (p. 7).");
        var speech = new FakeSpeech();
        var dialogs = new FakeDialogs();
        var settings = new SettingsStore(temp.File("settings.json"));
        using var vm = new MainWindowViewModel(FolioServices.CreateDefault() with
        {
            Certificates = certificates, Assistant = assistant, Speech = speech, Settings = settings,
        }, dialogs);
        var window = new MainWindow { DataContext = vm, Width = 1360, Height = 860 };
        window.Show();

        // Start screen, with a few recent files.
        foreach (var name in new[] { "Lease agreement.pdf", "Travel voucher.pdf", "Q3 Board Report.pdf" })
            vm.RememberRecent(Path.Combine(Path.GetDirectoryName(pdf)!, name));
        await Shot(window, "start.png");

        await vm.OpenFilesAsync([pdf]);
        var d = vm.ActiveDocument!;
        d.FitWidth();
        await Shot(window, "overview.png");

        // Search.
        d.SearchText = "revenue";
        await d.SearchCommand.ExecuteAsync(null);
        vm.IsSearchPanel = true;
        await Shot(window, "search.png");

        // Outline.
        vm.IsOutlinePanel = true;
        d.FitPage();
        d.GoToPage(3);
        await Shot(window, "outline.png");
        d.ClearSearch();

        // Create.
        vm.IsCreateTab = true;
        vm.WatermarkText = "DRAFT";
        await Shot(window, "create.png");

        // Selecting text from two places, then reading aloud.
        vm.IsHomeTab = true;
        d.SetZoom(1.0);
        d.GoToPage(1);
        var layout = d.LayoutFor(1);
        (double, double) At(int i) => (layout.Boxes[i].X + 1, layout.Boxes[i].Y + 2);
        void Select(string start, bool add)
        {
            var (x, y) = At(layout.Text.IndexOf(start, StringComparison.Ordinal) + 2);
            d.SelectUnitAt(1, x, y, paragraph: true, add: add);
        }
        Select("Revenue grew", add: false);
        Select("Operating costs", add: true);
        await Shot(window, "selection.png");
        speech.Gate = new TaskCompletionSource();
        var reading = vm.ReadAloudCommand.ExecuteAsync(null);
        await Shot(window, "read-aloud.png");
        vm.StopReadingCommand.Execute(null);
        await reading;
        d.ClearTextSelection();

        // Notes and highlights.
        Select("Net revenue retention", add: false);
        var nrr = d.HighlightSelection()[0];
        nrr.Text = "Ask: how is NRR calculated? Compare with last year's report.";
        Select("Two large new-logo", add: false);
        d.HighlightSelection()[0].SetColorCommand.Execute(PdfNote.Colors[2]);
        var pinned = d.AddPageNote(1, 470, 80)!;
        pinned.Text = "Follow up with sales on Q4 pipeline.";
        pinned.SetColorCommand.Execute(PdfNote.Colors[3]);
        d.ClearTextSelection();
        vm.ShowNote(nrr);
        await Shot(window, "notes.png");

        // Reading modes.
        vm.IsViewTab = true;
        vm.IsPagesPanel = true;
        vm.SetReadingModeCommand.Execute("Book");
        d.FitPage();
        d.GoToPage(3);
        await Shot(window, "book.png");
        vm.SetReadingModeCommand.Execute("Page");
        d.FitPage();
        d.GoToPage(4);
        await Shot(window, "page-mode.png");
        vm.SetReadingModeCommand.Execute("Continuous");

        // Assistant.
        vm.IsHomeTab = true;
        vm.IsAssistantOpen = true;
        d.FitWidth();
        d.GoToPage(0);
        vm.ChatInput = "Summarize this PDF for me.";
        await vm.AskAssistantCommand.ExecuteAsync(null);
        await Shot(window, "assistant.png");
        vm.IsAssistantOpen = false;

        // Settings.
        var settingsButton = window.FindControl<Avalonia.Controls.Button>("SettingsButton")!;
        settingsButton.Flyout!.ShowAt(settingsButton);
        await Shot(window, "settings.png");
        settingsButton.Flyout!.Hide();

        // Sign tab, then a signature field waiting to be signed.
        vm.IsSignTab = true;
        d.FitPage();
        d.GoToPage(5);
        await Shot(window, "sign.png");
        dialogs.PromptAnswers.Enqueue("Chair of the board");
        vm.AddSignatureFieldCommand.Execute(null);
        await vm.SignAtAsync(d.Pages[5], new PageRect(330, 600, 220, 72));
        for (var i = 0; i < 200 && !d.HasEmptySignatureFields; i++) await Task.Delay(20);
        d.FitPage();
        d.GoToPage(5);
        vm.IsSignaturesPanel = true;
        await Shot(window, "signature-field.png");

        // A signed copy, checked in the Signatures panel.
        dialogs.SaveAnswers.Enqueue(Path.Combine(Path.GetDirectoryName(pdf)!, "Q3 Board Report (signed).pdf"));
        var page = vm.ActiveDocument!.Pages[0];
        var size = page.DisplaySizePoints;
        await vm.SignAtAsync(page, new PageRect(size.Width - 290, size.Height - 130, 230, 72));
        vm.ActiveDocument!.FitPage();
        vm.ActiveDocument!.GoToPage(0);
        for (var i = 0; i < 200 && vm.ActiveDocument!.IsCheckingSignatures; i++) await Task.Delay(20);
        vm.IsSignaturesPanel = true;
        await Shot(window, "signed.png");

        // Light theme.
        vm.SetThemeCommand.Execute("Light");
        vm.IsHomeTab = true;
        vm.IsPagesPanel = true;
        vm.ActiveDocument!.FitWidth();
        await Shot(window, "light.png");
        vm.SetThemeCommand.Execute("Dark");

        // Organize: a page turned, zoom menu open.
        vm.IsOrganizeTab = true;
        vm.IsPagesPanel = true;
        vm.ActiveDocument!.GoToPage(2);
        vm.RotateThisPageRightCommand.Execute(null);
        vm.ActiveDocument!.FitPage();
        await Shot(window, "organize.png");
        vm.RotateThisPageLeftCommand.Execute(null);
        var zoomMenu = window.FindControl<Avalonia.Controls.Button>("ZoomMenuButton")!;
        zoomMenu.Flyout!.ShowAt(zoomMenu);
        await Shot(window, "zoom-menu.png");
        zoomMenu.Flyout!.Hide();

        // Print dialog.
        var printContext = new PrintDialogContext(
            "Q3 Board Report.pdf",
            PageCount: 7,
            CurrentPageIndex: 1,
            SelectedPositions: [1, 2],
            Printers:
            [
                new("Office LaserJet", IsDefault: true, SupportsDuplex: true, IsOffline: false, Status: "Ready"),
                new("Microsoft Print to PDF", IsDefault: false, SupportsDuplex: false, IsOffline: false, Status: "Ready"),
            ]);
        var printDialog = new PrintDialog(new PrintDialogViewModel(printContext));
        printDialog.Show();
        await Shot(printDialog, "print.png");
        printDialog.Close();

        window.Close();
    }

    /// <summary>Answers with a canned reply, under the name the real backend shows.</summary>
    private sealed class GuideAssistant(string reply) : IAssistantBackend
    {
        public string Name => "Codex CLI";
        public Task<string> AskAsync(string prompt, IProgress<string>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(reply);
    }
}
