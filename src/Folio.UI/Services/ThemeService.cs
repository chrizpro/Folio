using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Folio.Settings;

namespace Folio.Services;

/// <summary>Recolours the app's accent at runtime: Folio's own accent brushes and Fluent's accent palette.</summary>
public static class ThemeService
{
    public static void ApplyAccent(string hex)
    {
        if (Application.Current is not { } app) return;
        var (accent, soft, text, on) = AccentColors.Shades(hex);
        var color = Color.Parse(accent);
        var resources = app.Resources;
        resources["FolioAccentColor"] = color;
        resources["FolioAccentBrush"] = new SolidColorBrush(color);
        resources["FolioAccentSoftBrush"] = new SolidColorBrush(Color.Parse(soft));
        resources["FolioAccentTextBrush"] = new SolidColorBrush(Color.Parse(text));
        resources["FolioOnAccentBrush"] = new SolidColorBrush(Color.Parse(on));
        resources["FolioActiveMatchBrush"] = new SolidColorBrush(Color.FromArgb(0x99, color.R, color.G, color.B));

        Controls.PageView.SetAccent(color);
        foreach (var style in app.Styles)
        {
            if (style is FluentTheme fluent && fluent.Palettes.TryGetValue(ThemeVariant.Dark, out var palette))
                palette.Accent = color;
        }
    }
}
