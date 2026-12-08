using System.Globalization;
using System.Text.RegularExpressions;

namespace Folio.Organize;

/// <summary>A run of pages, zero-based and inclusive.</summary>
public readonly record struct PageRange(int Start, int End)
{
    public int Count => End - Start + 1;

    /// <summary>The range as a person writes it: one-based, "4" or "5-12".</summary>
    public override string ToString() => Start == End ? $"{Start + 1}" : $"{Start + 1}-{End + 1}";
}

/// <summary>
/// Parses the page ranges people type: <c>"1-4, 5-12, 13-"</c>, <c>"3"</c>, <c>"-4"</c> (from the start),
/// <c>"10-"</c> (to the end), or <c>"every 2"</c> (consecutive runs of two pages). Page numbers are one-based.
/// </summary>
public static partial class PageRangeParser
{
    /// <exception cref="FormatException">The text is empty or names a page outside 1–<paramref name="pageCount"/>.</exception>
    public static IReadOnlyList<PageRange> Parse(string text, int pageCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageCount, 1);
        var trimmed = text.Trim();
        if (trimmed.Length == 0) throw new FormatException("Enter page ranges such as 1-4, 5-12, 13- or \"every 2\".");

        var every = EveryPattern().Match(trimmed);
        if (every.Success)
        {
            var n = ParseNumber(every.Groups[1].Value, trimmed);
            if (n < 1) throw new FormatException("\"every\" needs a page count of 1 or more.");
            var runs = new List<PageRange>();
            for (var start = 0; start < pageCount; start += n)
                runs.Add(new PageRange(start, Math.Min(start + n, pageCount) - 1));
            return runs;
        }

        var ranges = new List<PageRange>();
        foreach (var raw in trimmed.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = raw.Replace('–', '-').Replace('—', '-');
            int start, end;
            var dash = part.IndexOf('-');
            if (dash < 0)
            {
                start = end = ParseNumber(part, raw);
            }
            else
            {
                var left = part[..dash].Trim();
                var right = part[(dash + 1)..].Trim();
                start = left.Length == 0 ? 1 : ParseNumber(left, raw);
                end = right.Length == 0 ? pageCount : ParseNumber(right, raw);
            }

            if (start < 1 || end < 1 || start > pageCount || end > pageCount)
                throw new FormatException($"\"{raw}\" is outside this document's pages (1–{pageCount}).");
            if (end < start)
                throw new FormatException($"\"{raw}\" runs backwards; write the lower page first.");
            ranges.Add(new PageRange(start - 1, end - 1));
        }

        if (ranges.Count == 0) throw new FormatException("Enter at least one page range.");
        return ranges;
    }

    public static bool TryParse(string text, int pageCount, out IReadOnlyList<PageRange> ranges, out string? error)
    {
        try
        {
            ranges = Parse(text, pageCount);
            error = null;
            return true;
        }
        catch (FormatException e)
        {
            ranges = [];
            error = e.Message;
            return false;
        }
    }

    private static int ParseNumber(string s, string context) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw new FormatException($"\"{context}\" isn't a page number or range.");

    [GeneratedRegex(@"^every\s+(\d+)(\s+pages?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex EveryPattern();
}
