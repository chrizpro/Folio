using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Folio.Settings;

namespace Folio.Services;

/// <summary>Switches light/dark and recolours the accent at runtime: Folio's own brushes and Fluent's palettes.</summary>
public static class ThemeService
{
    public static void ApplyTheme(string? mode)
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = ThemeModes.Normalize(mode) switch
        {
            ThemeModes.Light => ThemeVariant.Light,
            ThemeModes.System => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
    }

    public static void ApplyAccent(string hex)
    {
        if (Application.Current is not { } app) return;
        var color = Color.Parse(AccentColors.Hex(AccentColors.Parse(hex)));
        var resources = app.Resources;
        resources["FolioAccentColor"] = color;
        resources["FolioAccentBrush"] = new SolidColorBrush(color);
        resources["FolioActiveMatchBrush"] = new SolidColorBrush(Color.FromArgb(0x99, color.R, color.G, color.B));
        SetShades(resources, ThemeVariant.Dark, AccentColors.ShadesFor(hex, light: false));
        SetShades(resources, ThemeVariant.Light, AccentColors.ShadesFor(hex, light: true));

        Controls.PageView.SetAccent(color);
        foreach (var style in app.Styles)
        {
            if (style is not FluentTheme fluent) continue;
            foreach (var palette in fluent.Palettes.Values) palette.Accent = color;
        }
    }

    /// <summary>The variant-specific accent shades live in the app's own theme dictionaries, which win over Palette.axaml's.</summary>
    private static void SetShades(IResourceDictionary resources, ThemeVariant variant, AccentColors.AccentShades s)
    {
        if (!resources.ThemeDictionaries.TryGetValue(variant, out var provider) || provider is not IResourceDictionary dict)
        {
            var created = new ResourceDictionary();
            resources.ThemeDictionaries[variant] = created;
            dict = created;
        }
        static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
        dict["FolioAccentSoftBrush"] = Brush(s.Soft);
        dict["FolioAccentSoftHoverBrush"] = Brush(s.SoftHover);
        dict["FolioAccentHoverBrush"] = Brush(s.Hover);
        dict["FolioAccentTextBrush"] = Brush(s.Text);
        dict["FolioAccentInkBrush"] = Brush(s.Ink);
        dict["FolioOnAccentBrush"] = Brush(s.OnAccent);
    }
}
