using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Creation;
using Folio.Documents;
using Folio.Viewing;

namespace Folio.ViewModels;

/// <summary>One page as shown in the viewer and the thumbnail strip.</summary>
public sealed partial class PageViewModel : ObservableObject
{
    public const double ThumbnailWidth = 112;

    private readonly DocumentViewModel _owner;

    public PageViewModel(DocumentViewModel owner, int sourceIndex, PageSize baseSize)
    {
        _owner = owner;
        SourceIndex = sourceIndex;
        BaseSize = baseSize;
        UpdateSizes(1.0);
    }

    /// <summary>Zero-based page index in the file on disk.</summary>
    public int SourceIndex { get; }

    /// <summary>Size in points as stored in the file (its own /Rotate applied).</summary>
    public PageSize BaseSize { get; }

    /// <summary>Size in points as shown, after Folio's own rotation.</summary>
    public PageSize DisplaySizePoints => BaseSize.Rotated(QuarterTurns);

    /// <summary>Extra clockwise rotation applied in Folio, in 90° steps (saved with the document).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplaySizePoints))]
    private int _quarterTurns;

    /// <summary>Angle Folio has already drawn into this page's content (tilts, saved turns), degrees clockwise.</summary>
    public double BakedAngle { get; set; }

    /// <summary>A single-page copy of this page from before Folio redrew it, so new angles start from the original.</summary>
    public string? OriginPath { get; set; }

    /// <summary>The angle <see cref="OriginPath"/>'s page already has.</summary>
    public double OriginAngle { get; set; }

    /// <summary>How far Folio has turned this page in all, in [0, 360).</summary>
    public double TotalRotation => PageTilt.Normalize(BakedAngle + QuarterTurns * 90);

    /// <summary>One-based position in the document as currently ordered.</summary>
    [ObservableProperty] private int _displayNumber;

    [ObservableProperty] private double _displayWidth;
    [ObservableProperty] private double _displayHeight;
    [ObservableProperty] private double _thumbHeight;

    /// <summary>Within the viewer's viewport (plus a page either side), so worth rendering.</summary>
    [ObservableProperty] private bool _isInView;

    /// <summary>Search matches in display points (rotation applied).</summary>
    [ObservableProperty] private IReadOnlyList<PageRect> _highlights = [];

    /// <summary>The match the reader picked, drawn stronger; -1 for none.</summary>
    [ObservableProperty] private int _activeHighlight = -1;

    /// <summary>The signature box being drawn on this page, in display points; null when none.</summary>
    [ObservableProperty] private PageRect? _placementRect;

    /// <summary>Selected text on this page, one rectangle per line, in displayed-page points.</summary>
    [ObservableProperty] private IReadOnlyList<PageRect> _selectionRects = [];

    /// <summary>The part being read aloud, in displayed-page points.</summary>
    [ObservableProperty] private IReadOnlyList<PageRect> _readingRects = [];

    /// <summary>Bumped whenever existing renders of this page become stale (rotation, file replaced).</summary>
    [ObservableProperty] private int _renderVersion;

    public double ThumbWidth => ThumbnailWidth;

    internal void UpdateSizes(double zoom)
    {
        var size = DisplaySizePoints;
        DisplayWidth = Math.Max(1, Math.Round(size.Width * zoom * ZoomMath.DipsPerPoint));
        DisplayHeight = Math.Max(1, Math.Round(size.Height * zoom * ZoomMath.DipsPerPoint));
        ThumbHeight = Math.Round(ThumbnailWidth * size.Height / size.Width);
    }

    partial void OnQuarterTurnsChanged(int value) => RenderVersion++;

    public Task<RenderedPage> RenderAsync(int pixelWidth, int pixelHeight, CancellationToken cancellationToken) =>
        _owner.RenderAsync(this, pixelWidth, pixelHeight, cancellationToken);
}
