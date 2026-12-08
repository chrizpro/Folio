using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.Documents;
using Folio.Pdf.Signing;
using Folio.PdfTests;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

/// <summary>
/// Saves PNGs of the main window for design review. Runs only when FOLIO_SCREENSHOT_DIR is set
/// (and FOLIO_SCREENSHOT_PDF names the file to show).
/// </summary>
public sealed class ScreenshotTests
{
    [AvaloniaFact]
    public async Task Capture_main_window()
    {
        var outDir = Environment.GetEnvironmentVariable("FOLIO_SCREENSHOT_DIR");
        var pdf = Environment.GetEnvironmentVariable("FOLIO_SCREENSHOT_PDF");
        if (string.IsNullOrEmpty(outDir) || string.IsNullOrEmpty(pdf)) return;
        Directory.CreateDirectory(outDir);

        var certificates = new FakeCertificates();
        certificates.Available.Add(SystemCertificateStore.Describe(TestAssets.Certificate("DOE.JANE.A.1234567890")) with { IsSmartCard = true });
        var dialogs = new FakeDialogs();
        using var vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Certificates = certificates }, dialogs);
        var window = new MainWindow { DataContext = vm, Width = 1360, Height = 880 };
        window.Show();
        await vm.OpenFilesAsync([pdf]);

        async Task Shot(string name)
        {
            for (var i = 0; i < 60; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.UpdateLayout();
                await Task.Delay(15);
            }
            window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, name));
        }

        await Shot("1-home.png");

        vm.IsOrganizeTab = true;
        var doc = vm.ActiveDocument!;
        doc.SearchText = "revenue";
        await doc.SearchCommand.ExecuteAsync(null);
        vm.IsSearchPanel = true;
        await Shot("2-organize-search.png");

        vm.IsCreateTab = true;
        vm.IsPagesPanel = true;
        await Shot("3-create.png");

        vm.IsSignTab = true;
        await Shot("4-sign.png");
        dialogs.SaveAnswers.Enqueue(Path.Combine(outDir, "signed.pdf"));
        await vm.ActiveDocument!.LoadSignaturesAsync();
        var page = vm.ActiveDocument!.Pages[0];
        var size = page.DisplaySizePoints;
        await vm.SignAtAsync(page, new PageRect(size.Width - 290, size.Height - 130, 230, 72));
        vm.ActiveDocument!.FitPage();
        vm.ActiveDocument!.GoToPage(0);
        for (var i = 0; i < 200 && vm.ActiveDocument!.IsCheckingSignatures; i++) await Task.Delay(20);
        await Shot("5-signed.png");

        window.Close();
    }

    [AvaloniaFact]
    public async Task Capture_assistant_and_page_tools()
    {
        var outDir = Environment.GetEnvironmentVariable("FOLIO_SCREENSHOT_DIR");
        var pdf = Environment.GetEnvironmentVariable("FOLIO_SCREENSHOT_PDF");
        if (string.IsNullOrEmpty(outDir) || string.IsNullOrEmpty(pdf)) return;
        Directory.CreateDirectory(outDir);

        var assistant = new FakeAssistant();
        assistant.Replies.Enqueue(() => """
            The book explains pips and how their value depends on trade size on (p. 26). Lot sizes are covered just before, on p. 25.

            ```folio
            {"command":"goto","page":26}
            ```
            """);
        var speech = new FakeSpeech();
        using var vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Assistant = assistant, Speech = speech }, new FakeDialogs());
        var window = new MainWindow { DataContext = vm, Width = 1500, Height = 900 };
        window.Show();
        await vm.OpenFilesAsync([pdf]);

        async Task Shot(string name)
        {
            for (var i = 0; i < 60; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.UpdateLayout();
                await Task.Delay(15);
            }
            window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, name));
        }

        vm.IsAssistantOpen = true;
        await Shot("6-assistant-empty.png");
        vm.ChatInput = "Where does it explain what a pip is? Take me there.";
        await vm.AskAssistantCommand.ExecuteAsync(null);
        vm.ActiveDocument!.FitWidth();
        await Shot("7-assistant-answer.png");

        // Text selection gathered from two places with Ctrl, then read aloud (speech held so the bar shows).
        vm.IsAssistantOpen = false;
        var d = vm.ActiveDocument!;
        d.SetZoom(1.0);
        d.GoToPage(25);
        var layout = d.LayoutFor(25);
        (double, double) At(int i) => (layout.Boxes[i].X + 1, layout.Boxes[i].Y + 2);
        var p1 = layout.Text.IndexOf("A pip is", StringComparison.Ordinal);
        var (x, y) = At(p1 + 2);
        d.SelectUnitAt(25, x, y, paragraph: true, add: false);
        var p2 = layout.Text.IndexOf("If you are trading", StringComparison.Ordinal);
        (x, y) = At(p2 + 2);
        d.SelectUnitAt(25, x, y, paragraph: true, add: true);
        await Shot("8-selection.png");
        speech.Gate = new TaskCompletionSource();
        var reading = vm.ReadAloudCommand.ExecuteAsync(null);
        await Shot("9-reading.png");
        vm.StopReadingCommand.Execute(null);
        await reading;
        d.ClearTextSelection();

        window.FindControl<Avalonia.Controls.Button>("SettingsButton")!.Flyout!.ShowAt(window.FindControl<Avalonia.Controls.Button>("SettingsButton")!);
        await Shot("10-settings.png");
        window.FindControl<Avalonia.Controls.Button>("SettingsButton")!.Flyout!.Hide();

        vm.IsOrganizeTab = true;
        vm.RotateThisPageRightCommand.Execute(null);
        vm.ActiveDocument!.FitPage();
        vm.ZoomEntry = "60%";
        vm.ApplyZoomEntryCommand.Execute(null);
        await Shot("11-organize-turned.png");
        var zoomMenu = window.FindControl<Avalonia.Controls.Button>("ZoomMenuButton")!;
        zoomMenu.Flyout!.ShowAt(zoomMenu);
        await Shot("15-zoom-menu.png");
        zoomMenu.Flyout!.Hide();

        // Reading modes.
        vm.IsViewTab = true;
        vm.SetReadingModeCommand.Execute("Book");
        vm.ActiveDocument!.FitPage();
        vm.ActiveDocument!.GoToPage(3);
        await Shot("16-book.png");
        vm.SetReadingModeCommand.Execute("Page");
        vm.ActiveDocument!.FitPage();
        vm.ActiveDocument!.GoToPage(4);
        await Shot("17-page.png");
        vm.SetReadingModeCommand.Execute("Continuous");

        // View tab (voice and speed slider) with outline sections picked for reading.
        vm.IsViewTab = true;
        vm.SpeechRate = 3;
        vm.IsOutlinePanel = true;
        var tree = window.FindControl<Avalonia.Controls.TreeView>("OutlineTree")!;
        foreach (var node in vm.ActiveDocument!.Outline.Skip(1).Take(2)) tree.SelectedItems.Add(node);
        await Shot("12-view-outline-picks.png");

        // The light theme, with the assistant and a selection showing.
        vm.SetThemeCommand.Execute("Light");
        vm.IsHomeTab = true;
        vm.IsPagesPanel = true;
        vm.IsAssistantOpen = true;
        d.GoToPage(25);
        (x, y) = At(p1 + 2);
        d.SelectUnitAt(25, x, y, paragraph: true, add: false);
        await Shot("13-light.png");
        window.FindControl<Avalonia.Controls.Button>("SettingsButton")!.Flyout!.ShowAt(window.FindControl<Avalonia.Controls.Button>("SettingsButton")!);
        await Shot("14-light-settings.png");
        window.FindControl<Avalonia.Controls.Button>("SettingsButton")!.Flyout!.Hide();
        Services.ThemeService.ApplyTheme("Dark");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Capture_notes()
    {
        var outDir = Environment.GetEnvironmentVariable("FOLIO_SCREENSHOT_DIR");
        var pdf = Environment.GetEnvironmentVariable("FOLIO_SCREENSHOT_PDF");
        if (string.IsNullOrEmpty(outDir) || string.IsNullOrEmpty(pdf)) return;
        Directory.CreateDirectory(outDir);
        var dialogs = new FakeDialogs();
        using var vm = new MainWindowViewModel(FolioServices.CreateDefault(), dialogs);
        var window = new MainWindow { DataContext = vm, Width = 1500, Height = 900 };
        window.Show();
        await vm.OpenFilesAsync([pdf]);

        async Task Shot(string name)
        {
            for (var i = 0; i < 60; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.UpdateLayout();
                await Task.Delay(15);
            }
            window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, name));
        }

        var d = vm.ActiveDocument!;
        d.SetZoom(1.0);
        d.GoToPage(25);
        var layout = d.LayoutFor(25);
        (double, double) At(int i) => (layout.Boxes[i].X + 1, layout.Boxes[i].Y + 2);
        void Paragraph(string start)
        {
            var (x, y) = At(layout.Text.IndexOf(start, StringComparison.Ordinal) + 2);
            d.SelectUnitAt(25, x, y, paragraph: true, add: false);
        }
        Paragraph("A pip is");
        var pip = d.HighlightSelection()[0];
        pip.Text = "Key definition: a pip is the smallest standard price move.";
        Paragraph("Before I finish");
        var units = d.HighlightSelection()[0];
        units.SetColorCommand.Execute(PdfNote.Colors[2]);
        var page = d.AddPageNote(25, 560, 90)!;
        page.Text = "Compare with the lot-size table on p. 25.";
        page.SetColorCommand.Execute(PdfNote.Colors[3]);
        d.ClearTextSelection();
        vm.ShowNote(pip);
        await Shot("12-notes.png");

        vm.SetReadingModeCommand.Execute("Book");
        d.FitPage();
        await Shot("13-book-notes.png");

        // An empty signature field, listed in the Signatures panel.
        vm.SetReadingModeCommand.Execute("Continuous");
        dialogs.PromptAnswers.Enqueue("Approving official");
        vm.AddSignatureFieldCommand.Execute(null);
        await vm.SignAtAsync(d.Pages[74], new PageRect(330, 640, 220, 72));
        for (var i = 0; i < 200 && !d.HasEmptySignatureFields; i++) await Task.Delay(20);
        d.FitPage();
        d.GoToPage(74);
        vm.IsSignaturesPanel = true;
        vm.IsSignTab = true;
        await Shot("14-signature-field.png");
        window.Close();
    }
}
