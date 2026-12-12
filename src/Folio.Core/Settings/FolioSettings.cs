using System.Text.Json;
using System.Text.Json.Serialization;

namespace Folio.Settings;

/// <summary>Folio's few preferences. Saved as JSON; unknown or missing values fall back to these defaults.</summary>
public sealed record FolioSettings
{
    public const string DefaultAccent = "#29D3EB";

    /// <summary>Theme accent as #RRGGBB.</summary>
    public string AccentColor { get; init; } = DefaultAccent;

    /// <summary>codex executable; blank finds it on PATH or in the default install folder.</summary>
    public string CodexPath { get; init; } = "";

    /// <summary>Model for Codex (-m); blank uses Codex's default.</summary>
    public string CodexModel { get; init; } = "";

    /// <summary>Use ~/.codex/config.toml (models, MCP servers) instead of skipping it.</summary>
    public bool CodexUseUserConfig { get; init; }

    /// <summary>Dark, Light, or System (follow Windows).</summary>
    public string Theme { get; init; } = ThemeModes.Dark;

    /// <summary>Continuous, Book or Page (see Folio.Viewing.ReadingMode).</summary>
    public string ReadingMode { get; init; } = "Continuous";

    /// <summary>Read-aloud voice name; blank for the system default.</summary>
    public string Voice { get; init; } = "";

    /// <summary>Read-aloud speed, -10 (slow) to 10 (fast).</summary>
    public int SpeechRate { get; init; }

    /// <summary>What Read aloud reads: Auto, FromHere, Pages or Sections (see Folio.Speech.ReadScope).</summary>
    public string ReadScope { get; init; } = "Auto";

    /// <summary>Files opened or saved lately, newest first (see <see cref="Settings.RecentFiles"/>).</summary>
    public IReadOnlyList<string> RecentFiles { get; init; } = [];

    public static IReadOnlyList<(string Name, string Hex)> AccentPresets { get; } =
    [
        ("Teal", DefaultAccent), ("Blue", "#4F8DFF"), ("Violet", "#A78BFA"), ("Green", "#34D399"),
        ("Amber", "#F5A524"), ("Rose", "#FB7185"), ("Slate", "#94A3B8"),
    ];
}

/// <summary>The app theme choices.</summary>
public static class ThemeModes
{
    public const string Dark = "Dark", Light = "Light", System = "System";

    public static string Normalize(string? mode) =>
        string.Equals(mode, Light, StringComparison.OrdinalIgnoreCase) ? Light
        : string.Equals(mode, System, StringComparison.OrdinalIgnoreCase) ? System
        : Dark;
}

/// <summary>Loads and saves <see cref="FolioSettings"/> at a path (normally %APPDATA%\Folio\settings.json).</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string Path { get; } = path;

    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Folio", "settings.json");

    public FolioSettings Load()
    {
        try
        {
            if (!File.Exists(Path)) return new FolioSettings();
            var settings = JsonSerializer.Deserialize<FolioSettings>(File.ReadAllText(Path), Json) ?? new FolioSettings();
            return settings with
            {
                AccentColor = AccentColors.Normalize(settings.AccentColor) ?? FolioSettings.DefaultAccent,
                RecentFiles = Settings.RecentFiles.Clean(settings.RecentFiles),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new FolioSettings();
        }
    }

    /// <summary>Saves; a failure (read-only profile, disk full) is ignored — settings are a convenience.</summary>
    public bool Save(FolioSettings settings)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
            File.Move(temp, Path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Colour arithmetic for deriving the theme's accent shades from one colour.</summary>
public static class AccentColors
{
    /// <summary>"#abc", "aabbcc" or "#AABBCC" → "#AABBCC"; null if it isn't a colour.</summary>
    public static string? Normalize(string? text)
    {
        var t = (text ?? "").Trim().TrimStart('#');
        if (t.Length == 3) t = string.Concat(t.Select(c => $"{c}{c}"));
        if (t.Length != 6 || !t.All(Uri.IsHexDigit)) return null;
        return "#" + t.ToUpperInvariant();
    }

    public static (byte R, byte G, byte B) Parse(string hex)
    {
        var t = (Normalize(hex) ?? FolioSettings.DefaultAccent)[1..];
        return (Convert.ToByte(t[..2], 16), Convert.ToByte(t[2..4], 16), Convert.ToByte(t[4..], 16));
    }

    /// <summary>Linear mix: 0 is <paramref name="a"/>, 1 is <paramref name="b"/>.</summary>
    public static (byte R, byte G, byte B) Mix((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t) =>
        ((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>The shades the theme uses: soft fill (on dark panels), light text, dark text for on-accent.</summary>
    /// <summary>Every accent shade one theme variant needs.</summary>
    public sealed record AccentShades(string Accent, string Soft, string SoftHover, string Hover, string Text, string Ink, string OnAccent);

    /// <summary>
    /// Shades for the light or dark theme: soft fills tinted toward the panel colour, text and icon ("ink")
    /// shades pushed toward white on dark and toward black on light so they stay readable.
    /// </summary>
    public static AccentShades ShadesFor(string hex, bool light)
    {
        var a = Parse(hex);
        (byte, byte, byte) white = (255, 255, 255), black = (0, 0, 0);
        var on = Hex(Mix(a, black, 0.85));
        if (light)
        {
            var panel = ((byte)0xF8, (byte)0xF9, (byte)0xFB);
            return new(Hex(a), Hex(Mix(panel, a, 0.14)), Hex(Mix(panel, a, 0.22)), Hex(Mix(a, black, 0.12)),
                Hex(Mix(a, black, 0.55)), Hex(Mix(a, black, 0.35)), on);
        }
        var dark = ((byte)0x14, (byte)0x16, (byte)0x1A);
        return new(Hex(a), Hex(Mix(dark, a, 0.16)), Hex(Mix(dark, a, 0.24)), Hex(Mix(a, white, 0.30)),
            Hex(Mix(a, white, 0.55)), Hex(a), on);
    }

    public static (string Accent, string Soft, string Text, string OnAccent) Shades(string hex)
    {
        var accent = Parse(hex);
        var panel = ((byte)0x14, (byte)0x16, (byte)0x1A);
        var soft = Mix(panel, accent, 0.16);
        var text = Mix(accent, ((byte)255, (byte)255, (byte)255), 0.55);
        var on = Mix(accent, ((byte)0, (byte)0, (byte)0), 0.85);
        return (Hex(accent), Hex(soft), Hex(text), Hex(on));
    }

    public static string Hex((byte R, byte G, byte B) c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
