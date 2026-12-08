using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Folio.ViewModels;

namespace Folio.Controls;

/// <summary>
/// Draws one page: renders it through PDFium at the control's real pixel size when it is on screen, keeps the
/// last bitmap (scaled) while a sharper one is on its way, and paints search matches on top.
/// </summary>
public sealed class PageView : Control
{
    /// <summary>Upper bound on a single page bitmap, so very high zoom doesn't exhaust memory (≈ 96 MB).</summary>
    private const long MaxPixels = 24_000_000;

    public static readonly StyledProperty<PageViewModel?> PageProperty =
        AvaloniaProperty.Register<PageView, PageViewModel?>(nameof(Page));

    /// <summary>Thumbnails render whenever they are attached; the main view only renders pages in view.</summary>
    public static readonly StyledProperty<bool> IsThumbnailProperty =
        AvaloniaProperty.Register<PageView, bool>(nameof(IsThumbnail));

    private static readonly IBrush Paper = Brushes.White;
    private static readonly IBrush MatchBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xD8, 0x4D));
    private static IBrush ActiveMatchBrush = null!;
    private static IPen ActiveMatchPen = null!;
    private static IBrush PlacementBrush = null!;
    private static IPen PlacementPen = null!;
    private static IBrush SelectionBrush = null!;
    private static readonly IBrush ReadingBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xD8, 0x4D));

    /// <summary>Recolours what pages draw in the accent colour (active match, signature box, text selection).</summary>
    public static void SetAccent(Color accent)
    {
        var dark = Color.FromRgb((byte)(accent.R * 0.65), (byte)(accent.G * 0.65), (byte)(accent.B * 0.65));
        ActiveMatchBrush = new SolidColorBrush(Color.FromArgb(0x88, accent.R, accent.G, accent.B));
        ActiveMatchPen = new Pen(new SolidColorBrush(dark), 1.5);
        PlacementBrush = new SolidColorBrush(Color.FromArgb(0x2A, accent.R, accent.G, accent.B));
        PlacementPen = new Pen(new SolidColorBrush(dark), 1.5, new DashStyle([4, 3], 0));
        SelectionBrush = new SolidColorBrush(Color.FromArgb(0x55, accent.R, accent.G, accent.B));
    }

    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private PageViewModel? _subscribed;
    private WriteableBitmap? _bitmap;
    private int _bitmapVersion = -1;
    private PixelSize _pendingSize;
    private CancellationTokenSource? _cts;

    static PageView()
    {
        ClipToBoundsProperty.OverrideDefaultValue<PageView>(true);
        SetAccent(Color.FromRgb(0x29, 0xD3, 0xEB));
    }

    public PageView()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            StartRender();
        };
    }

    public PageViewModel? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    public bool IsThumbnail
    {
        get => GetValue(IsThumbnailProperty);
        set => SetValue(IsThumbnailProperty, value);
    }

    /// <summary>True once a bitmap for the current page and version is showing (used by tests).</summary>
    internal bool HasCurrentRender => _bitmap is not null && Page is { } p && _bitmapVersion == p.RenderVersion;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PageProperty)
        {
            if (_subscribed is not null) _subscribed.PropertyChanged -= OnPagePropertyChanged;
            _subscribed = Page;
            if (_subscribed is not null && IsAttached) _subscribed.PropertyChanged += OnPagePropertyChanged;
            Release();
            Schedule();
        }
        else if (change.Property == BoundsProperty || change.Property == IsThumbnailProperty)
        {
            Schedule();
        }
    }

    private bool IsAttached => VisualRoot is not null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnPagePropertyChanged;
            _subscribed.PropertyChanged += OnPagePropertyChanged;
        }
        Schedule();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_subscribed is not null) _subscribed.PropertyChanged -= OnPagePropertyChanged;
        Release();
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PageViewModel.IsInView):
            case nameof(PageViewModel.RenderVersion):
                Schedule();
                break;
            case nameof(PageViewModel.Highlights):
            case nameof(PageViewModel.ActiveHighlight):
            case nameof(PageViewModel.PlacementRect):
            case nameof(PageViewModel.SelectionRects):
            case nameof(PageViewModel.ReadingRects):
            case nameof(PageViewModel.NoteMarks):
                InvalidateVisual();
                break;
        }
    }

    private bool ShouldRender => Page is not null && IsAttached && (IsThumbnail || Page.IsInView)
                                 && Bounds.Width >= 1 && Bounds.Height >= 1;

    private void Schedule()
    {
        if (!ShouldRender)
        {
            // Pages scrolled well away give their memory back; they'll render again when they return.
            if (!IsThumbnail && Page is { IsInView: false }) Release();
            return;
        }

        var size = TargetPixelSize();
        if (_bitmap is not null && _bitmapVersion == Page!.RenderVersion && _bitmap.PixelSize == size) return;
        if (_cts is not null && _pendingSize == size) return; // already rendering this

        _debounce.Stop();
        // First paint immediately; zoom/resize changes wait for the gesture to settle.
        if (_bitmap is null || _bitmapVersion != Page!.RenderVersion) StartRender();
        else _debounce.Start();
    }

    private PixelSize TargetPixelSize()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        double w = Math.Max(1, Math.Ceiling(Bounds.Width * scaling));
        double h = Math.Max(1, Math.Ceiling(Bounds.Height * scaling));
        if (w * h > MaxPixels)
        {
            var f = Math.Sqrt(MaxPixels / (w * h));
            w = Math.Max(1, Math.Floor(w * f));
            h = Math.Max(1, Math.Floor(h * f));
        }
        return new PixelSize((int)w, (int)h);
    }

    private async void StartRender()
    {
        if (!ShouldRender) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var page = Page!;
        var version = page.RenderVersion;
        var size = _pendingSize = TargetPixelSize();
        try
        {
            var rendered = await page.RenderAsync(size.Width, size.Height, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(page, Page) || version != page.RenderVersion) return;

            var bitmap = new WriteableBitmap(new PixelSize(rendered.Width, rendered.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var buffer = bitmap.Lock())
            {
                if (buffer.RowBytes == rendered.Stride)
                {
                    Marshal.Copy(rendered.Pixels, 0, buffer.Address, rendered.Stride * rendered.Height);
                }
                else
                {
                    var row = Math.Min(buffer.RowBytes, rendered.Stride);
                    for (var y = 0; y < rendered.Height; y++)
                        Marshal.Copy(rendered.Pixels, y * rendered.Stride, buffer.Address + y * buffer.RowBytes, row);
                }
            }

            var old = _bitmap;
            _bitmap = bitmap;
            _bitmapVersion = version;
            old?.Dispose();
            InvalidateVisual();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
            // The document closed while this page was queued.
        }
        catch (Exception)
        {
            // A broken page stays blank paper rather than taking the viewer down.
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
        }
    }

    private void Release()
    {
        _debounce.Stop();
        _cts?.Cancel();
        _cts = null;
        if (_bitmap is null) return;
        _bitmap.Dispose();
        _bitmap = null;
        _bitmapVersion = -1;
        InvalidateVisual();
    }

    private static readonly IPen NoteIconPen = new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0x20, 0x22, 0x26)), 1.3, lineCap: PenLineCap.Round);

    /// <summary>
    /// Highlights are a translucent wash in the note's colour; a highlight with a comment gets a small dot at its
    /// start; page notes are a coloured square with lines. The active note is outlined.
    /// </summary>
    private static void DrawNotes(DrawingContext context, PageViewModel page, double sx, double sy)
    {
        foreach (var mark in page.NoteMarks)
        {
            var r = mark.Rect;
            var rect = new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy);
            var strong = new SolidColorBrush(mark.Color);
            var outline = mark.IsActive ? new Pen(new SolidColorBrush(Darken(mark.Color)), 1.6) : null;
            if (mark.IsComment)
            {
                var icon = new Rect(rect.Center.X - 10, rect.Center.Y - 10, 20, 20);
                context.DrawRectangle(strong, outline ?? new Pen(new SolidColorBrush(Darken(mark.Color)), 1), icon, 4, 4);
                for (var line = 0; line < 3; line++)
                {
                    var y = icon.Y + 6 + line * 4;
                    context.DrawLine(NoteIconPen, new Point(icon.X + 5, y), new Point(icon.Right - (line == 2 ? 9 : 5), y));
                }
                continue;
            }
            var wash = new SolidColorBrush(Color.FromArgb(0x70, mark.Color.R, mark.Color.G, mark.Color.B));
            var area = rect.Inflate(new Thickness(0.5, 1));
            context.FillRectangle(wash, area);
            if (outline is not null) context.DrawRectangle(outline, area);
            if (mark.HasText)
                context.DrawEllipse(new SolidColorBrush(Darken(mark.Color)), null, new Point(area.X - 3, area.Y + 1), 3.5, 3.5);
        }
    }

    private static Color Darken(Color c) => Color.FromRgb((byte)(c.R * 0.6), (byte)(c.G * 0.6), (byte)(c.B * 0.6));

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Paper, bounds);
        if (_bitmap is not null)
            context.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height), bounds);

        if (Page is not { } page) return;
        var points = page.DisplaySizePoints;
        var sx = bounds.Width / points.Width;
        var sy = bounds.Height / points.Height;
        DrawNotes(context, page, sx, sy);
        if (page.PlacementRect is { } box)
            context.DrawRectangle(PlacementBrush, PlacementPen, new Rect(box.X * sx, box.Y * sy, box.Width * sx, box.Height * sy));
        foreach (var r in page.SelectionRects)
            context.FillRectangle(SelectionBrush, new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy).Inflate(new Thickness(0.5, 1)));
        foreach (var r in page.ReadingRects)
            context.FillRectangle(ReadingBrush, new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy).Inflate(new Thickness(0.5, 1)));
        for (var i = 0; i < page.Highlights.Count; i++)
        {
            var r = page.Highlights[i];
            var rect = new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy).Inflate(1);
            if (i == page.ActiveHighlight) context.DrawRectangle(ActiveMatchBrush, ActiveMatchPen, rect);
            else context.FillRectangle(MatchBrush, rect);
        }
    }
}
