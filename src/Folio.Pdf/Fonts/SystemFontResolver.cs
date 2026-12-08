using PdfSharp.Fonts;

namespace Folio.Pdf.Fonts;

/// <summary>
/// Gives PDFsharp three font families — <see cref="Sans"/>, <see cref="Serif"/> and <see cref="Mono"/> — backed by
/// whichever common system fonts exist (Arial / Liberation / DejaVu and friends), so text and signatures render the
/// same way on Windows, Linux and macOS without shipping fonts.
/// </summary>
internal sealed class SystemFontResolver : IFontResolver
{
    public const string Sans = "Folio Sans";
    public const string Serif = "Folio Serif";
    public const string Mono = "Folio Mono";

    private static readonly Lock Gate = new();
    private static bool _installed;

    // Candidate file names per family and style: regular, bold, italic, bold italic.
    private static readonly Dictionary<string, string[][]> Candidates = new(StringComparer.OrdinalIgnoreCase)
    {
        [Sans] =
        [
            ["arial.ttf", "Arial.ttf", "LiberationSans-Regular.ttf", "DejaVuSans.ttf", "NotoSans-Regular.ttf", "Helvetica.ttc", "segoeui.ttf"],
            ["arialbd.ttf", "Arial Bold.ttf", "LiberationSans-Bold.ttf", "DejaVuSans-Bold.ttf", "NotoSans-Bold.ttf", "segoeuib.ttf"],
            ["ariali.ttf", "Arial Italic.ttf", "LiberationSans-Italic.ttf", "DejaVuSans-Oblique.ttf", "NotoSans-Italic.ttf", "segoeuii.ttf"],
            ["arialbi.ttf", "Arial Bold Italic.ttf", "LiberationSans-BoldItalic.ttf", "DejaVuSans-BoldOblique.ttf", "NotoSans-BoldItalic.ttf", "segoeuiz.ttf"],
        ],
        [Serif] =
        [
            ["times.ttf", "Times New Roman.ttf", "LiberationSerif-Regular.ttf", "DejaVuSerif.ttf", "NotoSerif-Regular.ttf", "georgia.ttf"],
            ["timesbd.ttf", "Times New Roman Bold.ttf", "LiberationSerif-Bold.ttf", "DejaVuSerif-Bold.ttf", "NotoSerif-Bold.ttf", "georgiab.ttf"],
            ["timesi.ttf", "Times New Roman Italic.ttf", "LiberationSerif-Italic.ttf", "DejaVuSerif-Italic.ttf", "NotoSerif-Italic.ttf", "georgiai.ttf"],
            ["timesbi.ttf", "Times New Roman Bold Italic.ttf", "LiberationSerif-BoldItalic.ttf", "DejaVuSerif-BoldItalic.ttf", "NotoSerif-BoldItalic.ttf", "georgiaz.ttf"],
        ],
        [Mono] =
        [
            ["consola.ttf", "cour.ttf", "Courier New.ttf", "LiberationMono-Regular.ttf", "DejaVuSansMono.ttf", "NotoSansMono-Regular.ttf"],
            ["consolab.ttf", "courbd.ttf", "Courier New Bold.ttf", "LiberationMono-Bold.ttf", "DejaVuSansMono-Bold.ttf", "NotoSansMono-Bold.ttf"],
            ["consolai.ttf", "couri.ttf", "Courier New Italic.ttf", "LiberationMono-Italic.ttf", "DejaVuSansMono-Oblique.ttf"],
            ["consolaz.ttf", "courbi.ttf", "Courier New Bold Italic.ttf", "LiberationMono-BoldItalic.ttf", "DejaVuSansMono-BoldOblique.ttf"],
        ],
    };

    private readonly Dictionary<string, string> _files;
    private readonly Dictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);

    private SystemFontResolver(Dictionary<string, string> files) => _files = files;

    /// <summary>Registers the resolver with PDFsharp once per process.</summary>
    public static void EnsureInstalled()
    {
        lock (Gate)
        {
            if (_installed) return;
            if (GlobalFontSettings.FontResolver is null) GlobalFontSettings.FontResolver = new SystemFontResolver(IndexFontFiles());
            _installed = true;
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var family = Candidates.ContainsKey(familyName) ? familyName : Sans;
        var style = (bold ? 1 : 0) + (italic ? 2 : 0);
        if (FindFile(family, style) is { } exact) return new FontResolverInfo(exact);
        // Fall back to the regular face and let PDFsharp simulate bold / italic.
        if (FindFile(family, 0) is { } regular) return new FontResolverInfo(regular, bold, italic);
        if (family != Sans) return ResolveTypeface(Sans, bold, italic);
        return null;
    }

    public byte[]? GetFont(string faceName)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(faceName, out var bytes)) return bytes;
            if (!_files.TryGetValue(faceName, out var path)) return null;
            bytes = File.ReadAllBytes(path);
            _cache[faceName] = bytes;
            return bytes;
        }
    }

    /// <summary>The first candidate file that exists for a family and style; its file name is the face name.</summary>
    private string? FindFile(string family, int style)
    {
        foreach (var name in Candidates[family][style])
            if (_files.ContainsKey(name)) return name;
        return null;
    }

    private static Dictionary<string, string> IndexFontFiles()
    {
        var wanted = new HashSet<string>(Candidates.Values.SelectMany(s => s).SelectMany(s => s), StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in FontDirectories())
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
                foreach (var path in Directory.EnumerateFiles(directory, "*.tt?", options))
                {
                    var name = Path.GetFileName(path);
                    if (wanted.Contains(name)) files.TryAdd(name, path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return files;
    }

    private static IEnumerable<string> FontDirectories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts/Supplemental";
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return Path.Combine(home, "Library", "Fonts");
        }
        else
        {
            yield return "/usr/share/fonts";
            yield return "/usr/local/share/fonts";
            yield return Path.Combine(home, ".local", "share", "fonts");
            yield return Path.Combine(home, ".fonts");
        }
    }
}
