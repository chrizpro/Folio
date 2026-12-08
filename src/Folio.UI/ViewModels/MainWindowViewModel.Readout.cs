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
public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _readCts;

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
    }

    partial void OnSelectedVoiceChanged(string value) => UpdateSettings(s => s with { Voice = value });
    partial void OnSpeechRateChanged(int value) => UpdateSettings(s => s with { SpeechRate = value });

    /// <summary>One piece to speak: where it is (for the highlight) and its text.</summary>
    internal sealed record ReadPiece(int Position, TextSpan? Span, string Text);

    /// <summary>
    /// What "Read aloud" will read, in order: the text selection if there is one, else the pages selected in the
    /// page strip (two or more), else the current page to the end.
    /// </summary>
    internal (string What, List<ReadPiece> Pieces) PlanReading(DocumentViewModel d)
    {
        var pieces = new List<ReadPiece>();
        string what;
        var spans = d.SelectedSpanPositions();
        if (spans.Count > 0)
        {
            foreach (var (position, span) in spans) AddPieces(d, position, span.Start, span.End, pieces);
            var passages = d.SelectedPassages().Count;
            what = passages == 1 ? "the selected text" : $"{passages} selected passages";
        }
        else if (IsOutlinePanel && d.OutlinePickPositions() is { Count: > 0 } sections)
        {
            foreach (var p in sections) AddPieces(d, p, 0, int.MaxValue, pieces);
            what = d.OutlinePicks.Count == 1 ? $"“{d.OutlinePicks[0].Title}”" : $"{d.OutlinePicks.Count} outline sections";
        }
        else if (d.SelectedPages.Count > 1)
        {
            var positions = d.TargetPositions();
            foreach (var p in positions) AddPieces(d, p, 0, int.MaxValue, pieces);
            what = $"pages {Assistant.DocumentExcerpt.Ranges(positions.Select(p => p + 1))}";
        }
        else
        {
            for (var p = d.CurrentPageIndex; p < d.Pages.Count; p++) AddPieces(d, p, 0, int.MaxValue, pieces);
            what = d.CurrentPageIndex == 0 ? "the document" : $"from page {d.CurrentPageIndex + 1}";
        }
        return (what, pieces);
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
