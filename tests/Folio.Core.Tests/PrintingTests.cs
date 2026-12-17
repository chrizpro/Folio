using Folio.Documents;
using Folio.Printing;

namespace Folio.Core.Tests;

public sealed class PrintingTests
{
    [Fact]
    public void ResolvePages_All_returns_every_page()
    {
        var ok = PrintLayout.TryResolvePages(PrintPageSelection.All, 5, 2, [], "", out var pages, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal([0, 1, 2, 3, 4], pages);
    }

    [Fact]
    public void ResolvePages_Current_clamps_to_valid_page()
    {
        var ok = PrintLayout.TryResolvePages(PrintPageSelection.Current, 5, 2, [], "", out var pages, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal([2], pages);
    }

    [Fact]
    public void ResolvePages_Selected_sorts_and_deduplicates()
    {
        var ok = PrintLayout.TryResolvePages(PrintPageSelection.Selected, 6, 0, [4, 1, 4, 2], "", out var pages, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal([1, 2, 4], pages);
    }

    [Fact]
    public void ResolvePages_Selected_fails_when_empty()
    {
        var ok = PrintLayout.TryResolvePages(PrintPageSelection.Selected, 6, 0, [], "", out var pages, out var error);

        Assert.False(ok);
        Assert.Empty(pages);
        Assert.NotNull(error);
    }

    [Fact]
    public void ResolvePages_Custom_parses_ranges_and_single_pages()
    {
        var ok = PrintLayout.TryResolvePages(PrintPageSelection.Custom, 10, 0, [], "1-3, 6, 9-", out var pages, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal([0, 1, 2, 5, 8, 9], pages);
    }

    [Fact]
    public void ResolvePages_Custom_rejects_out_of_range()
    {
        var ok = PrintLayout.TryResolvePages(PrintPageSelection.Custom, 4, 0, [], "1-5", out var pages, out var error);

        Assert.False(ok);
        Assert.Empty(pages);
        Assert.Contains("1–4", error);
    }

    [Fact]
    public void ExpandCopies_collated_and_uncollated()
    {
        var pages = new[] { 0, 1, 2 };

        Assert.Equal([0, 1, 2, 0, 1, 2], PrintLayout.ExpandCopies(pages, 2, collate: true));
        Assert.Equal([0, 0, 1, 1, 2, 2], PrintLayout.ExpandCopies(pages, 2, collate: false));
        Assert.Equal([0, 1, 2], PrintLayout.ExpandCopies(pages, 1, collate: true));
    }

    [Fact]
    public void IsLandscape_respects_mode_and_page_aspect()
    {
        var portrait = new PageSize(612, 792);
        var landscape = new PageSize(792, 612);

        Assert.False(PrintLayout.IsLandscape(portrait, PrintOrientation.Auto));
        Assert.True(PrintLayout.IsLandscape(landscape, PrintOrientation.Auto));
        Assert.False(PrintLayout.IsLandscape(landscape, PrintOrientation.Portrait));
        Assert.True(PrintLayout.IsLandscape(portrait, PrintOrientation.Landscape));
    }

    [Fact]
    public void ComputeDestinationRect_fit_preserves_aspect_and_centers()
    {
        // Letter page (8.5 x 11 in) into a 300 DPI printable area with 0.25 in margins on each side:
        // printable = 2400 x 3150 px.
        var rect = PrintLayout.ComputeDestinationRect(new PageSize(612, 792), 2400, 3150, 300, 300, PrintScaleMode.Fit);

        // Width-limited: 2400 / 2550 = 0.94118 -> height = 3106, centered vertically in 3150.
        Assert.Equal(2400, rect.Width);
        Assert.Equal(3106, rect.Height);
        Assert.Equal(0, rect.X);
        Assert.Equal(22, rect.Y);
    }

    [Fact]
    public void ComputeDestinationRect_shrink_keeps_small_page_at_actual_size()
    {
        // 4 x 5 in page at 300 DPI = 1200 x 1500 px inside a 2400 x 3150 printable area.
        var rect = PrintLayout.ComputeDestinationRect(new PageSize(288, 360), 2400, 3150, 300, 300, PrintScaleMode.ShrinkOversized);

        Assert.Equal(1200, rect.Width);
        Assert.Equal(1500, rect.Height);
        Assert.Equal(600, rect.X);
        Assert.Equal(825, rect.Y);
    }

    [Fact]
    public void ComputeDestinationRect_actual_size_does_not_shrink_oversized_page()
    {
        // 8.5 x 11 in page at 300 DPI = 2550 x 3300 px inside a 2400 x 3150 printable area.
        var rect = PrintLayout.ComputeDestinationRect(new PageSize(612, 792), 2400, 3150, 300, 300, PrintScaleMode.ActualSize);

        Assert.Equal(2550, rect.Width);
        Assert.Equal(3300, rect.Height);
        Assert.Equal(-75, rect.X);
        Assert.Equal(-75, rect.Y);
    }

    [Fact]
    public void ComputeRenderSize_caps_high_dpi_printers_to_max_dpi()
    {
        var capped = PrintLayout.ComputeRenderSize(4800, 6400, 600, 600, maxDpi: 300);
        Assert.Equal(new PixelSize(2400, 3200), capped);

        var uncapped = PrintLayout.ComputeRenderSize(1200, 1600, 150, 150, maxDpi: 300);
        Assert.Equal(new PixelSize(1200, 1600), uncapped);
    }

    [Fact]
    public void ConvertBgraToGrayscale_preserves_alpha_and_computes_luminance()
    {
        // Four pixels: pure red (BGRA: 0,0,255,255), pure green (0,255,0,200), white (255,255,255,255), black (0,0,0,255)
        byte[] pixels =
        [
            0, 0, 255, 255,
            0, 255, 0, 200,
            255, 255, 255, 255,
            0, 0, 0, 255,
        ];

        PrintLayout.ConvertBgraToGrayscale(pixels);

        // Red -> ~54, alpha preserved
        Assert.Equal(pixels[0], pixels[1]);
        Assert.Equal(pixels[1], pixels[2]);
        Assert.InRange(pixels[0], (byte)50, (byte)58);
        Assert.Equal(255, pixels[3]);

        // Green -> ~183, alpha preserved
        Assert.Equal(pixels[4], pixels[5]);
        Assert.Equal(pixels[5], pixels[6]);
        Assert.InRange(pixels[4], (byte)178, (byte)188);
        Assert.Equal(200, pixels[7]);

        // White stays 255, black stays 0
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, pixels[8..12]);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, pixels[12..16]);
    }
}
