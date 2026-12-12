using System.Text.RegularExpressions;

namespace Folio.Speech;

/// <summary>A text-to-speech voice that runs on this machine (no network, no AI).</summary>
public interface ISpeechEngine : IDisposable
{
    /// <summary>False when the platform has no speech support; <see cref="UnavailableReason"/> says why.</summary>
    bool IsAvailable { get; }

    string UnavailableReason { get; }

    /// <summary>Installed voices by name.</summary>
    IReadOnlyList<string> Voices { get; }

    /// <summary>
    /// Speaks <paramref name="text"/> and completes when it has been spoken (or cancelled, which throws
    /// <see cref="OperationCanceledException"/>). <paramref name="rate"/> runs from -10 (slow) to 10 (fast).
    /// </summary>
    Task SpeakAsync(string text, string? voice, int rate, CancellationToken cancellationToken);

    void Pause();
    void Resume();
}

public static partial class SpeechText
{
    [GeneratedRegex(@"[.!?…]+[""'”’)\]]*(?=\s)|[:;](?=\s)|\n\s*\n")]
    private static partial Regex SentenceEnd();

    /// <summary>
    /// Splits [start, end) of <paramref name="raw"/> into pieces of about a sentence, each at most
    /// <paramref name="maxLength"/> characters (long sentences break at a space), skipping empty ones.
    /// </summary>
    public static IReadOnlyList<(int Start, int End)> Pieces(string raw, int start, int end, int maxLength = 320)
    {
        start = Math.Clamp(start, 0, raw.Length);
        end = Math.Clamp(end, start, raw.Length);
        var pieces = new List<(int, int)>();
        var at = start;
        foreach (Match m in SentenceEnd().Matches(raw[..end], start))
        {
            var stop = m.Index + m.Length;
            if (stop <= at) continue;
            AddBroken(raw, at, stop, maxLength, pieces);
            at = stop;
        }
        if (at < end) AddBroken(raw, at, end, maxLength, pieces);
        return pieces;
    }

    private static void AddBroken(string raw, int start, int end, int maxLength, List<(int, int)> pieces)
    {
        while (end - start > maxLength)
        {
            var cut = raw.LastIndexOf(' ', start + maxLength, maxLength - maxLength / 3);
            if (cut <= start) cut = start + maxLength;
            Add(raw, start, cut, pieces);
            start = cut;
        }
        Add(raw, start, end, pieces);
    }

    private static void Add(string raw, int start, int end, List<(int, int)> pieces)
    {
        // Trim whitespace so the highlight hugs the words.
        while (start < end && char.IsWhiteSpace(raw[start])) start++;
        while (end > start && char.IsWhiteSpace(raw[end - 1])) end--;
        if (end > start && raw[start..end].Any(char.IsLetterOrDigit)) pieces.Add((start, end));
    }
}

/// <summary>Used where the platform has no speech (and in tests that don't care).</summary>
public sealed class NoSpeechEngine(string reason = "Read aloud needs Windows speech voices.") : ISpeechEngine
{
    public bool IsAvailable => false;
    public string UnavailableReason { get; } = reason;
    public IReadOnlyList<string> Voices => [];
    public Task SpeakAsync(string text, string? voice, int rate, CancellationToken cancellationToken) => Task.CompletedTask;
    public void Pause() { }
    public void Resume() { }
    public void Dispose() { }
}

/// <summary>What Read aloud reads.</summary>
public enum ReadScope
{
    /// <summary>Whatever is selected: text, else outline sections (Outline panel open), else 2+ pages, else from the current page.</summary>
    Auto,

    /// <summary>From the current page to the end.</summary>
    FromHere,

    /// <summary>The pages selected in the page strip (the current page if none are).</summary>
    Pages,

    /// <summary>The sections picked in the Outline panel.</summary>
    Sections,
}
