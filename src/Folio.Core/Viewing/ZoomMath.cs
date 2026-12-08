namespace Folio.Viewing;

/// <summary>Zoom levels and fit calculations. A zoom of 1.0 shows a page at its printed size.</summary>
public static class ZoomMath
{
    /// <summary>Device-independent pixels per PDF point (96 DIP per inch, 72 pt per inch).</summary>
    public const double DipsPerPoint = 96.0 / 72.0;

    public const double Min = 0.1;
    public const double Max = 8.0;

    public static IReadOnlyList<double> Presets { get; } =
        [0.1, 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0, 6.0, 8.0];

    public static double Clamp(double zoom) => Math.Clamp(double.IsFinite(zoom) ? zoom : 1.0, Min, Max);

    /// <summary>The next preset above <paramref name="zoom"/>.</summary>
    public static double StepIn(double zoom) => Presets.FirstOrDefault(p => p > zoom + 1e-6, Max);

    /// <summary>The next preset below <paramref name="zoom"/>.</summary>
    public static double StepOut(double zoom) => Presets.LastOrDefault(p => p < zoom - 1e-6, Min);

    /// <summary>The zoom at which a page <paramref name="pageWidthPt"/> wide fills the viewport less margins.</summary>
    public static double FitWidth(double pageWidthPt, double viewportWidth, double horizontalMargin) =>
        pageWidthPt <= 0 || viewportWidth <= 0
            ? 1.0
            : Clamp((viewportWidth - 2 * horizontalMargin) / (pageWidthPt * DipsPerPoint));

    /// <summary>The zoom at which a whole page fits inside the viewport less margins.</summary>
    public static double FitPage(double pageWidthPt, double pageHeightPt, double viewportWidth, double viewportHeight,
        double margin)
    {
        if (pageWidthPt <= 0 || pageHeightPt <= 0 || viewportWidth <= 0 || viewportHeight <= 0) return 1.0;
        var byWidth = (viewportWidth - 2 * margin) / (pageWidthPt * DipsPerPoint);
        var byHeight = (viewportHeight - 2 * margin) / (pageHeightPt * DipsPerPoint);
        return Clamp(Math.Min(byWidth, byHeight));
    }

    /// <summary>
    /// Reads a typed zoom: "150", "150%" or "1.5x". Returns false for anything else or a value outside
    /// <see cref="Min"/>–<see cref="Max"/> (which is clamped instead when it's merely out of range).
    /// </summary>
    public static bool TryParse(string? text, out double zoom)
    {
        zoom = 0;
        var t = (text ?? "").Trim().Replace(" ", "");
        if (t.Length == 0) return false;
        var factor = false;
        if (t.EndsWith('%')) t = t[..^1];
        else if (t.EndsWith('x') || t.EndsWith('X') || t.EndsWith('×')) { t = t[..^1]; factor = true; }
        if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var value)
            && !double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
            return false;
        if (!double.IsFinite(value) || value <= 0) return false;
        zoom = Clamp(factor ? value : value / 100);
        return true;
    }

    /// <summary>Reads a typed angle in degrees, -360 to 360 ("45", "45°", "-90").</summary>
    public static bool TryParseAngle(string? text, out double degrees)
    {
        degrees = 0;
        var t = (text ?? "").Trim().TrimEnd('°').Trim();
        if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var value)
            && !double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
            return false;
        if (!double.IsFinite(value) || value < -360 || value > 360) return false;
        degrees = value;
        return true;
    }

    public static string Format(double zoom) => $"{Math.Round(zoom * 100):0}%";
}
