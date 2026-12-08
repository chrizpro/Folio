namespace Folio.Viewing;

/// <summary>
/// Mouse-wheel behaviour for <see cref="ReadingMode.Page"/>: a page taller than the view scrolls within itself; once
/// at its edge, scrolling on by <see cref="Threshold"/> notches turns to the next (or previous) page. A short
/// <see cref="Cooldown"/> after a turn swallows a touchpad's leftover momentum so one flick turns one page.
/// </summary>
public sealed class PageTurner
{
    private double _overscroll;
    private DateTime _lastTurn = DateTime.MinValue;

    public double Threshold { get; init; } = 1.0;
    public double PixelsPerNotch { get; init; } = 60;
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromMilliseconds(350);

    /// <summary>
    /// Where to scroll for <paramref name="notches"/> of wheel (positive = down/forward), or null to stay put.
    /// <c>Turned</c> is true when that moves to another page.
    /// </summary>
    public (double Offset, bool Turned)? Scroll(PageStackLayout layout, int current, double offset, double viewportHeight,
        double notches, DateTime now)
    {
        if (layout.Count == 0 || notches == 0) return null;
        if (now - _lastTurn < Cooldown)
        {
            _overscroll = 0;
            return null;
        }
        var (min, max) = layout.RangeOf(current, viewportHeight);
        var forward = notches > 0;
        // Out of place (after a scrollbar drag or a resize): settle onto the current page first.
        if (offset < min - 1 || offset > max + 1) return (Math.Clamp(offset, min, max), false);

        if (forward ? offset < max - 0.5 : offset > min + 0.5)
        {
            _overscroll = 0;
            return (Math.Clamp(offset + notches * PixelsPerNotch, min, max), false);
        }

        _overscroll += Math.Abs(notches);
        if (_overscroll < Threshold - 1e-9) return null;
        _overscroll = 0;
        var target = layout.StepRow(current, forward ? 1 : -1);
        if (layout.RowOf(target) == layout.RowOf(current)) return null; // first or last page
        _lastTurn = now;
        var range = layout.RangeOf(target, viewportHeight);
        return (forward ? range.Min : range.Max, true);
    }
}
