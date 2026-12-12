using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.PdfTests;
using Folio.Services;
using Folio.Settings;
using Folio.Speech;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

/// <summary>Records what it is asked to say; can hold until released to test pausing and stopping.</summary>
public sealed class FakeSpeech : ISpeechEngine
{
    public List<string> Spoken { get; } = [];
    public List<(string? Voice, int Rate)> Settings { get; } = [];
    public TaskCompletionSource? Gate { get; set; }
    public int Pauses { get; private set; }
    public int Resumes { get; private set; }
    public bool IsAvailable => true;
    public string UnavailableReason => "";
    public IReadOnlyList<string> Voices { get; } = ["Voice A", "Voice B"];

    public async Task SpeakAsync(string text, string? voice, int rate, CancellationToken cancellationToken)
    {
        Spoken.Add(text);
        Settings.Add((voice, rate));
        if (Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void Pause() => Pauses++;
    public void Resume() => Resumes++;
    public void Dispose() { }
}

public sealed class ReadoutTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeSpeech _speech = new();
    private readonly SettingsStore _settings;
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public ReadoutTests()
    {
        _settings = new SettingsStore(_dir.File("settings.json"));
        _vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Speech = _speech, Settings = _settings }, _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private async Task Settle()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            await Task.Delay(10);
        }
    }

    private async Task<DocumentViewModel> OpenAsync(params string[] pages)
    {
        await _vm.OpenFilesAsync([MiniPdf.Write(_dir.File("doc.pdf"), pages)]);
        await Settle();
        return _vm.ActiveDocument!;
    }

    /// <summary>A point inside character <paramref name="index"/> of a page, in displayed points.</summary>
    private static (double X, double Y) At(DocumentViewModel d, int position, int index)
    {
        var box = d.LayoutFor(position).Boxes[index];
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    [AvaloniaFact]
    public async Task Dragging_selects_text_and_draws_it()
    {
        var d = await OpenAsync("Alpha beta gamma");
        var (x0, y0) = At(d, 0, 6);
        var (x1, y1) = At(d, 0, 9);
        Assert.True(d.BeginTextSelection(0, x0, y0, add: false, extend: false));
        d.ExtendTextSelection(0, x1, y1);
        Assert.Equal("beta", d.SelectedText());
        Assert.True(d.HasTextSelection);
        Assert.Single(d.Pages[0].SelectionRects);
    }

    [AvaloniaFact]
    public async Task Ctrl_gathers_passages_from_different_pages_and_shift_extends()
    {
        var d = await OpenAsync("First page words", "Second page words");
        var (ax, ay) = At(d, 0, 0);
        d.BeginTextSelection(0, ax, ay, false, false);
        var (bx, by) = At(d, 0, 4);
        d.ExtendTextSelection(0, bx, by);                 // "First"
        var (cx, cy) = At(d, 1, 12);
        d.BeginTextSelection(1, cx, cy, add: true, extend: false);
        var (ex, ey) = At(d, 1, 16);
        d.BeginTextSelection(1, ex, ey, add: false, extend: true); // Shift-click: "words"
        Assert.Equal("First" + Environment.NewLine + Environment.NewLine + "words", d.SelectedText());
        Assert.NotEmpty(d.Pages[0].SelectionRects);
        Assert.NotEmpty(d.Pages[1].SelectionRects);

        // A plain click elsewhere starts over.
        d.BeginTextSelection(0, ax, ay, false, false);
        Assert.Equal("F", d.SelectedText());
        Assert.Empty(d.Pages[1].SelectionRects);
    }

    [AvaloniaFact]
    public async Task Double_click_selects_a_word_and_triple_click_the_paragraph()
    {
        var d = await OpenAsync("Alpha beta gamma");
        var (x, y) = At(d, 0, 7);
        Assert.True(d.SelectUnitAt(0, x, y, paragraph: false, add: false));
        Assert.Equal("beta", d.SelectedText());
        Assert.True(d.SelectUnitAt(0, x, y, paragraph: true, add: false));
        Assert.Equal("Alpha beta gamma", d.SelectedText());
    }

    [AvaloniaFact]
    public async Task Outline_sections_picked_in_the_outline_panel_are_read()
    {
        var d = await OpenAsync("Intro text.", "Chapter one text.", "More of one.", "Chapter two text.", "Appendix text.");
        var one = new Documents.OutlineItem("One", 1, []);
        var two = new Documents.OutlineItem("Two", 3, []);
        d.Outline.Add(new OutlineNodeViewModel(new Documents.OutlineItem("Intro", 0, [])));
        d.Outline.Add(new OutlineNodeViewModel(one));
        d.Outline.Add(new OutlineNodeViewModel(two));
        d.Outline.Add(new OutlineNodeViewModel(new Documents.OutlineItem("Appendix", 4, [])));
        _vm.IsOutlinePanel = true;
        await Settle();

        d.SetOutlinePicks([d.Outline[2], d.Outline[1]]);   // Ctrl-clicked Two, then One
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["Chapter two text.", "Chapter one text.", "More of one."], _speech.Spoken);
        Assert.Contains("2 outline sections", _vm.StatusMessage);

        // With the outline panel closed, picks don't apply and reading runs from the current page.
        _speech.Spoken.Clear();
        _vm.IsPagesPanel = true;
        d.SetOutlinePicks([d.Outline[2]]);
        Assert.DoesNotContain("Two", _vm.PlanReading(d).What);
    }

    [AvaloniaFact]
    public async Task Selection_is_read_in_the_order_it_was_made()
    {
        var d = await OpenAsync("Page one text.", "Page two text.");
        var (x, y) = At(d, 1, 6);
        d.SelectUnitAt(1, x, y, paragraph: true, add: false);
        (x, y) = At(d, 0, 6);
        d.SelectUnitAt(0, x, y, paragraph: true, add: true);
        _vm.SelectedVoice = "Voice B";
        _vm.SpeechRate = 2;
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["Page two text.", "Page one text."], _speech.Spoken);
        Assert.All(_speech.Settings, s => Assert.Equal(("Voice B", 2), s));
        Assert.False(_vm.IsReading);
        Assert.Contains("2 selected passages", _vm.StatusMessage);
        Assert.All(d.Pages, p => Assert.Empty(p.ReadingRects));
    }

    [AvaloniaFact]
    public async Task Without_a_selection_it_reads_from_the_current_page_by_sentence()
    {
        var d = await OpenAsync("Skip me.", "One. Two.", "Three.");
        d.GoToPage(1);
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["One.", "Two.", "Three."], _speech.Spoken);
    }

    [AvaloniaFact]
    public async Task Selected_pages_are_read()
    {
        var d = await OpenAsync("A.", "B.", "C.");
        d.SetSelection([d.Pages[0], d.Pages[2]]);
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["A.", "C."], _speech.Spoken);
    }

    private void Choose(ReadScope scope) => _vm.SelectedReadScope = _vm.ReadScopes.First(o => o.Scope == scope);

    [AvaloniaFact]
    public async Task Choosing_selected_pages_reads_them_even_one_and_ignores_the_text_selection()
    {
        var d = await OpenAsync("A.", "B.", "C.");
        var (x, y) = At(d, 0, 0);
        d.SelectUnitAt(0, x, y, paragraph: true, add: false);
        d.SetSelection([d.Pages[1]]);
        Choose(ReadScope.Pages);
        Assert.True(_vm.IsPagesPanel);
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["B."], _speech.Spoken);
        Assert.Contains("page 2", _vm.StatusMessage);
        Assert.Equal("Pages", _settings.Load().ReadScope);
    }

    [AvaloniaFact]
    public async Task Choosing_outline_sections_reads_picks_with_any_panel_open_and_asks_when_none_are_picked()
    {
        var d = await OpenAsync("Intro.", "Chapter one.", "Chapter two.");
        d.Outline.Add(new OutlineNodeViewModel(new Documents.OutlineItem("Intro", 0, [])));
        d.Outline.Add(new OutlineNodeViewModel(new Documents.OutlineItem("One", 1, [])));
        d.Outline.Add(new OutlineNodeViewModel(new Documents.OutlineItem("Two", 2, [])));

        Choose(ReadScope.Sections);
        Assert.True(_vm.IsOutlinePanel);
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Empty(_speech.Spoken);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("Pick outline sections"));

        _vm.IsPagesPanel = true;
        d.SetOutlinePicks([d.Outline[2]]);
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["Chapter two."], _speech.Spoken);
    }

    [AvaloniaFact]
    public async Task Choosing_from_this_page_ignores_selections_and_the_choice_is_remembered()
    {
        var d = await OpenAsync("A.", "B.", "C.");
        d.SetSelection([d.Pages[0], d.Pages[2]]);
        d.GoToPage(1);
        Choose(ReadScope.FromHere);
        await _vm.ReadAloudCommand.ExecuteAsync(null);
        Assert.Equal(["B.", "C."], _speech.Spoken);

        using var vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Speech = _speech, Settings = _settings }, _dialogs);
        Assert.Equal(ReadScope.FromHere, vm.ReadScope);
    }

    [AvaloniaFact]
    public async Task Status_bar_buttons_switch_the_reading_mode()
    {
        await OpenAsync("A.", "B.", "C.");
        var book = _window.FindControl<Avalonia.Controls.Button>("StatusBook")!;
        Assert.True(_window.FindControl<Avalonia.Controls.Border>("StatusModeGroup")!.IsEffectivelyVisible);
        Assert.Contains("selected", _window.FindControl<Avalonia.Controls.Button>("StatusContinuous")!.Classes);
        book.Command!.Execute(book.CommandParameter);
        await Settle();
        Assert.Equal(Viewing.ReadingMode.Book, _vm.ReadingMode);
        Assert.Contains("selected", book.Classes);
        Assert.DoesNotContain("selected", _window.FindControl<Avalonia.Controls.Button>("StatusContinuous")!.Classes);
    }

    [AvaloniaFact]
    public async Task Reading_highlights_the_sentence_and_can_pause_and_stop()
    {
        var d = await OpenAsync("First sentence. Second sentence.");
        _speech.Gate = new TaskCompletionSource();
        var reading = _vm.ReadAloudCommand.ExecuteAsync(null);
        await Settle();
        Assert.True(_vm.IsReading);
        Assert.NotEmpty(d.Pages[0].ReadingRects);
        Assert.Contains("page 1", _vm.ReadingStatus);

        _vm.PauseReadingCommand.Execute(null);
        Assert.True(_vm.IsReadingPaused);
        Assert.Equal("Resume", _vm.PauseLabel);
        _vm.PauseReadingCommand.Execute(null);
        Assert.Equal((1, 1), (_speech.Pauses, _speech.Resumes));

        _vm.StopReadingCommand.Execute(null);
        await reading;
        Assert.False(_vm.IsReading);
        Assert.Single(_speech.Spoken);
        Assert.Empty(d.Pages[0].ReadingRects);
    }

    [AvaloniaFact]
    public async Task Organizing_clears_the_selection()
    {
        var d = await OpenAsync("Alpha", "Beta");
        var (x, y) = At(d, 0, 1);
        d.SelectUnitAt(0, x, y, false, false);
        d.GoToPage(0);
        d.MovePages(1);
        Assert.False(d.HasTextSelection);
    }

    [AvaloniaFact]
    public async Task Light_theme_switches_the_palette_and_is_saved()
    {
        try
        {
            _vm.SetThemeCommand.Execute("Light");
            await Settle();
            Assert.True(_vm.IsLightTheme);
            Assert.Equal(Avalonia.Styling.ThemeVariant.Light, _window.ActualThemeVariant);
            Assert.True(Avalonia.Controls.ResourceNodeExtensions.TryFindResource(_window, "FolioWindowBrush", _window.ActualThemeVariant, out var brush));
            Assert.Equal(Avalonia.Media.Color.Parse("#F4F5F7"), ((Avalonia.Media.ISolidColorBrush)brush!).Color);
            Assert.True(Avalonia.Controls.ResourceNodeExtensions.TryFindResource(_window, "FolioAccentSoftBrush", _window.ActualThemeVariant, out var soft));
            Assert.True(((Avalonia.Media.ISolidColorBrush)soft!).Color.R > 0xC0);
            Assert.Equal("Light", _settings.Load().Theme);

            _vm.SetThemeCommand.Execute("Dark");
            await Settle();
            Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, _window.ActualThemeVariant);
            Assert.True(Avalonia.Controls.ResourceNodeExtensions.TryFindResource(_window, "FolioAccentSoftBrush", _window.ActualThemeVariant, out soft));
            Assert.True(((Avalonia.Media.ISolidColorBrush)soft!).Color.R < 0x40);
        }
        finally
        {
            Services.ThemeService.ApplyTheme("Dark");
        }
    }

    [AvaloniaFact]
    public async Task Settings_are_saved_as_they_change()
    {
        _vm.SetAccentCommand.Execute("#4F8DFF");
        _vm.SpeechRate = -3;
        _vm.SelectedVoice = "Voice B";
        _vm.AssistantModel = "gpt-x";
        _vm.CodexUseUserConfig = true;
        var saved = _settings.Load();
        Assert.Equal(("#4F8DFF", -3, "Voice B", "gpt-x", true),
            (saved.AccentColor, saved.SpeechRate, saved.Voice, saved.CodexModel, saved.CodexUseUserConfig));
        Assert.Equal(Avalonia.Media.Color.Parse("#4F8DFF"),
            ((Avalonia.Media.SolidColorBrush)Avalonia.Application.Current!.Resources["FolioAccentBrush"]!).Color);

        // Bad custom colours are ignored until they're valid.
        _vm.AccentColor = "#zzz";
        Assert.Equal("#4F8DFF", _settings.Load().AccentColor);
        _vm.AccentColor = FolioSettings.DefaultAccent;
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public void Settings_load_on_start()
    {
        _settings.Save(new FolioSettings { Voice = "Voice B", SpeechRate = 4, CodexModel = "abc" });
        using var vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Speech = _speech, Settings = _settings }, _dialogs);
        Assert.Equal(("Voice B", 4, "abc"), (vm.SelectedVoice, vm.SpeechRate, vm.AssistantModel));
    }
}
