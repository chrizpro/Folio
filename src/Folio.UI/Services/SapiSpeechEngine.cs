using System.Runtime.Versioning;
using System.Speech.Synthesis;
using Folio.Speech;

namespace Folio.Services;

/// <summary>
/// Windows' built-in text-to-speech (SAPI): the voices installed on this PC, spoken entirely offline. More voices
/// can be added in Windows Settings → Time &amp; language → Speech.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SapiSpeechEngine : ISpeechEngine
{
    private readonly Lazy<SpeechSynthesizer?> _synth = new(() =>
    {
        try
        {
            var s = new SpeechSynthesizer();
            s.SetOutputToDefaultAudioDevice();
            return s;
        }
        catch (Exception e) when (e is PlatformNotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    });

    private IReadOnlyList<string>? _voices;

    public static ISpeechEngine CreateForPlatform() =>
        OperatingSystem.IsWindows() ? new SapiSpeechEngine() : new NoSpeechEngine("Read aloud uses Windows speech voices; it isn't available on this system yet.");

    public bool IsAvailable => _synth.Value is not null && Voices.Count > 0;

    public string UnavailableReason => _synth.Value is null
        ? "Windows speech isn't available on this PC."
        : "No speech voices are installed. Add one in Windows Settings → Time & language → Speech.";

    public IReadOnlyList<string> Voices => _voices ??= _synth.Value?.GetInstalledVoices().Where(v => v.Enabled)
        .Select(v => v.VoiceInfo.Name).ToList() ?? [];

    public Task SpeakAsync(string text, string? voice, int rate, CancellationToken cancellationToken)
    {
        if (_synth.Value is not { } synth || string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(voice) && Voices.Contains(voice))
        {
            try { synth.SelectVoice(voice); }
            catch (ArgumentException) { }
        }
        synth.Rate = Math.Clamp(rate, -10, 10);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Prompt? prompt = null;
        void OnCompleted(object? sender, SpeakCompletedEventArgs e)
        {
            if (!ReferenceEquals(e.Prompt, prompt)) return;
            synth.SpeakCompleted -= OnCompleted;
            if (e.Cancelled) done.TrySetCanceled(cancellationToken);
            else if (e.Error is not null) done.TrySetException(e.Error);
            else done.TrySetResult();
        }
        synth.SpeakCompleted += OnCompleted;
        prompt = synth.SpeakAsync(text);
        var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (synth.State == SynthesizerState.Paused) synth.Resume();
                synth.SpeakAsyncCancel(prompt);
            }
            catch (InvalidOperationException) { }
            done.TrySetCanceled(cancellationToken);
        });
        return done.Task.ContinueWith(t => { registration.Dispose(); return t; }, TaskScheduler.Default).Unwrap();
    }

    public void Pause()
    {
        if (_synth.Value is { State: SynthesizerState.Speaking } s) s.Pause();
    }

    public void Resume()
    {
        if (_synth.Value is { State: SynthesizerState.Paused } s) s.Resume();
    }

    public void Dispose()
    {
        if (!_synth.IsValueCreated || _synth.Value is not { } s) return;
        try
        {
            if (s.State == SynthesizerState.Paused) s.Resume();
            s.SpeakAsyncCancelAll();
        }
        catch (InvalidOperationException) { }
        s.Dispose();
    }
}
