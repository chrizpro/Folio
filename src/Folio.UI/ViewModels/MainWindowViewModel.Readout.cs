using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Documents;
using Folio.Settings;
using Folio.Speech;

namespace Folio.ViewModels;

/// <summary>
/// Read aloud: speaks the selected text (Ctrl-click to gather passages from anywhere), the selected pages, or from
/// the current page on, with an offline Windows voice. The sentence being read is highlighted and kept in view.
/// </summary>
/// <summary>A choice in the "Read" box beside Read aloud.</summary>
public sealed record ReadScopeOption(ReadScope Scope, string Name, string Hint);

public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _readCts;

    public IReadOnlyList<ReadScopeOption> ReadScopes { get; } =
    [
        new(ReadScope.Auto, "What's selected", "Selected text, else picked outline sections or pages, else from this page on"),
        new(ReadScope.FromHere, "From this page", "From the current page to the end"),
        new(ReadScope.Pages, "Selected pages", "The pages selected in the Pages panel (Ctrl- or Shift-click thumbnails)"),
        new(ReadScope.Sections, "Outline sections", "The sections picked in the Outline panel (Ctrl- or Shift-click entries)"),
    ];

    /// <summary>What Read aloud reads; saved with the settings.</summary>
    [ObservableProperty] private ReadScopeOption? _selectedReadScope;

    public ReadScope ReadScope => SelectedReadScope?.Scope ?? ReadScope.Auto;

    partial void OnSelectedReadScopeChanged(ReadScopeOption? value)
    {
        if (value is null) return;
        UpdateSettings(s => s with { ReadScope = value.Scope.ToString() });
        if (_loadingSettings) return;
        // Show the panel the choice reads from, so picking is one step away.
        if (value.Scope == ReadScope.Sections && ActiveDocument is { HasOutline: true }) ShowPanel(SidePanel.Outline);
        else if (value.Scope == ReadScope.Pages) ShowPanel(SidePanel.Pages);
    }

    public ObservableCollection<string> Voices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotReading))]
    [NotifyCanExecuteChangedFor(nameof(StopReadingCommand))]
    [NotifyCanExecuteChangedFor(nameof(PauseReadingCommand))]
    private bool _isReading;

    [ObservableProperty] private bool _isReadingPaused;
    [ObservableProperty] private string _readingStatus = "";
    [ObservableProperty] private string _selectedVoice = "";
    [ObservableProperty] private int _speechRate;

    public bool IsNotReading => !IsReading;
    public bool CanSpeak => _services.Speech.IsAvailable;
    public string SpeechUnavailableText => _services.Speech.IsAvailable ? "" : _services.Speech.UnavailableReason;
    public string PauseLabel => IsReadingPaused ? "Resume" : "Pause";

    partial void OnIsReadingPausedChanged(bool value) => OnPropertyChanged(nameof(PauseLabel));

    private void LoadSpeechSettings(FolioSettings settings)
    {
        Voices.Clear();
        foreach (var v in _services.Speech.Voices) Voices.Add(v);
        SelectedVoice = Voices.Contains(settings.Voice) ? settings.Voice : Voices.FirstOrDefault() ?? "";
        SpeechRate = Math.Clamp(settings.SpeechRate, -10, 10);
        var scope = Enum.TryParse<ReadScope>(settings.ReadScope, true, out var r) ? r : ReadScope.Auto;
        SelectedReadScope = ReadScopes.First(o => o.Scope == scope);
    }

    partial void OnSelectedVoiceChanged(string value) => UpdateSettings(s => s with { Voice = value });
    partial void OnSpeechRateChanged(int value) => UpdateSettings(s => s with { SpeechRate = value });

    /// <summary>One piece to speak: where it is (for the highlight) and its text.</summary>
    internal sealed record ReadPiece(int Position, TextSpan? Span, string Text);

    /// <summary>
    /// What "Read aloud" will read, in order, for the chosen <see cref="ReadScope"/>. "What's selected" takes the text
    /// selection if there is one, else the outline sections picked (Outline panel open), else the pages selected in
    /// the page strip (two or more), else the current page to the end.
    /// </summary>
    internal (string What, List<ReadPiece> Pieces) PlanReading(DocumentViewModel d)
    {
        var pieces = new List<ReadPiece>();
        string? what = ReadScope switch
        {
            ReadScope.FromHere => null,
            ReadScope.Pages => PlanPages(d, pieces, minimum: 1),
            ReadScope.Sections => PlanSections(d, pieces),
            _ => PlanSelectedText(d, pieces)
                 ?? (IsOutlinePanel ? PlanSections(d, pieces) : null)
                 ?? PlanPages(d, pieces, minimum: 2),
        };
        if (what is null && ReadScope != ReadScope.Sections)
        {
            for (var p = d.CurrentPageIndex; p < d.Pages.Count; p++) AddPieces(d, p, 0, int.MaxValue, pieces);
            what = d.CurrentPageIndex == 0 ? "the document" : $"from page {d.CurrentPageIndex + 1}";
        }
        return (what ?? "", pieces);
    }

    private static string? PlanSelectedText(DocumentViewModel d, List<ReadPiece> pieces)
    {
        var spans = d.SelectedSpanPositions();
        if (spans.Count == 0) return null;
        foreach (var (position, span) in spans) AddPieces(d, position, span.Start, span.End, pieces);
        var passages = d.SelectedPassages().Count;
        return passages == 1 ? "the selected text" : $"{passages} selected passages";
    }

    private static string? PlanSections(DocumentViewModel d, List<ReadPiece> pieces)
    {
        if (d.OutlinePickPositions() is not { Count: > 0 } sections) return null;
        foreach (var p in sections) AddPieces(d, p, 0, int.MaxValue, pieces);
        return d.OutlinePicks.Count == 1 ? $"“{d.OutlinePicks[0].Title}”" : $"{d.OutlinePicks.Count} outline sections";
    }

    /// <summary>The selected pages (the current page when none are and <paramref name="minimum"/> is 1).</summary>
    private static string? PlanPages(DocumentViewModel d, List<ReadPiece> pieces, int minimum)
    {
        if (d.SelectedPages.Count < minimum && minimum > 1) return null;
        var positions = d.TargetPositions();
        if (positions.Count == 0) return null;
        foreach (var p in positions) AddPieces(d, p, 0, int.MaxValue, pieces);
        return positions.Count == 1 ? $"page {positions[0] + 1}" : $"pages {Assistant.DocumentExcerpt.Ranges(positions.Select(p => p + 1))}";
    }

    private static void AddPieces(DocumentViewModel d, int position, int start, int end, List<ReadPiece> pieces)
    {
        var layout = d.LayoutFor(position);
        foreach (var (s, e) in SpeechText.Pieces(layout.Text, start, Math.Min(end, layout.Length)))
        {
            var text = layout.TextFor(s, e);
            if (text.Length > 0) pieces.Add(new ReadPiece(position, new TextSpan(d.Pages[position].SourceIndex, s, e), text));
        }
    }

    [RelayCommand]
    private async Task ReadAloudAsync()
    {
        if (IsReading) return;
        if (ActiveDocument is not { } d)
        {
            await _dialogs.ShowMessageAsync("Nothing to read", "Open a PDF first, then choose Read aloud.");
            return;
        }
        if (!_services.Speech.IsAvailable)
        {
            await _dialogs.ShowMessageAsync("Read aloud isn't available", _services.Speech.UnavailableReason);
            return;
        }
        var (what, pieces) = PlanReading(d);
        if (ReadScope == ReadScope.Sections && d.OutlinePicks.Count == 0)
        {
            if (d.HasOutline) ShowPanel(SidePanel.Outline);
            await _dialogs.ShowMessageAsync("Pick outline sections",
                d.HasOutline
                    ? "Click a section in the Outline panel (Ctrl- or Shift-click for several), then choose Read aloud again."
                    : "This document has no outline. Choose \"Selected pages\" to pick pages instead.");
            return;
        }
        if (pieces.Count == 0)
        {
            await _dialogs.ShowMessageAsync("No text to read",
                "There's no readable text there. Scanned pages are pictures of text, which Folio can't read aloud yet.");
            return;
        }

        IsReading = true;
        IsReadingPaused = false;
        _readCts = new CancellationTokenSource();
        var ct = _readCts.Token;
        try
        {
            for (var i = 0; i < pieces.Count && !ct.IsCancellationRequested; i++)
            {
                var piece = pieces[i];
                ReadingStatus = $"Reading {what} — page {piece.Position + 1}";
                d.ShowReading(piece.Position, piece.Span);
                await _services.Speech.SpeakAsync(piece.Text, SelectedVoice, SpeechRate, ct);
            }
            StatusMessage = ct.IsCancellationRequested ? "" : $"Finished reading {what}";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            await _dialogs.ShowMessageAsync("Read aloud stopped", e.Message);
        }
        finally
        {
            d.ShowReading(-1, null);
            IsReading = false;
            IsReadingPaused = false;
            ReadingStatus = "";
            _readCts?.Dispose();
            _readCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsReading))]
    private void PauseReading()
    {
        if (IsReadingPaused) _services.Speech.Resume();
        else _services.Speech.Pause();
        IsReadingPaused = !IsReadingPaused;
    }

    [RelayCommand(CanExecute = nameof(IsReading))]
    private void StopReading() => _readCts?.Cancel();

    /// <summary>Copies the selected text (Ctrl+C in the viewer); returns it, or null when nothing is selected.</summary>
    public string? SelectedTextForCopy() => ActiveDocument is { HasTextSelection: true } d ? d.SelectedText() : null;
}
