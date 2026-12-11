namespace Folio.Settings;

/// <summary>The most-recently-used file list: newest first, no duplicates (paths compare case-insensitively), capped.</summary>
public static class RecentFiles
{
    public const int Max = 10;

    /// <summary>Moves <paramref name="path"/> (made absolute) to the front of <paramref name="list"/>.</summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string>? list, string path, int max = Max)
    {
        var full = Path.GetFullPath(path);
        return new[] { full }.Concat(Clean(list).Where(p => !Same(p, full))).Take(max).ToList();
    }

    public static IReadOnlyList<string> Remove(IReadOnlyList<string>? list, string path) =>
        Clean(list).Where(p => !Same(p, path)).ToList();

    /// <summary>Drops blanks and repeats from a list read back from settings.</summary>
    public static IReadOnlyList<string> Clean(IReadOnlyList<string>? list, int max = Max) =>
        (list ?? []).Where(p => !string.IsNullOrWhiteSpace(p))
            .DistinctBy(p => p, StringComparer.OrdinalIgnoreCase).Take(max).ToList();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
