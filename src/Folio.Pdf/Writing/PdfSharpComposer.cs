using Folio.Creation;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Fonts;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Folio.Pdf.Writing;

/// <summary>Composes new PDFs from existing pages, blank pages, pictures and text, with optional stamps.</summary>
public sealed class PdfSharpComposer : IPdfComposer
{
    public void Compose(IReadOnlyList<PageSource> pages, string output, ComposeOptions? options = null)
    {
        if (pages.Count == 0) throw new PdfWriteException("There are no pages to write.");
        SystemFontResolver.EnsureInstalled();
        var imports = new Dictionary<string, PdfDocument>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var result = new PdfDocument();
            PdfDocument? firstSource = null;
            foreach (var source in pages)
            {
                switch (source)
                {
                    case PdfPageSource pdf:
                        if (!imports.TryGetValue(pdf.Path, out var input))
                        {
                            input = PdfFiles.OpenForImport(pdf.Path);
                            imports[pdf.Path] = input;
                        }
                        firstSource ??= input;
                        if (pdf.IsTilted) AddTiltedPage(result, input, pdf);
                        else PdfFiles.AddPage(result, input, pdf.PageIndex, pdf.QuarterTurns, Path.GetFileName(pdf.Path));
                        break;
                    case BlankPageSource blank:
                        AddSizedPage(result, blank.Size);
                        break;
                    case ImagePageSource image:
                        AddImagePage(result, image);
                        break;
                    default:
                        throw new PdfWriteException($"Unknown page source {source.GetType().Name}.");
                }
            }

            if (options?.Info is { } info) PdfFiles.ApplyInfo(info, result);
            else if (firstSource is not null) PdfFiles.CopyInfo(firstSource, result);
            else result.Info.Creator = "Folio";

            ApplyStamps(result, options);
            PdfFiles.KeepFormFields(result, imports.Values);
            PdfFiles.Save(result, output);
        }
        finally
        {
            foreach (var input in imports.Values) input.Dispose();
        }
    }

    public int CreateFromText(string text, TextFormat format, PageSetup setup, string output, ComposeOptions? options = null)
    {
        SystemFontResolver.EnsureInstalled();
        using var result = new PdfDocument();
        new TextLayout(result, setup).Write(TextMarkup.Parse(text, format));
        if (options?.Info is { } info) PdfFiles.ApplyInfo(info, result);
        else result.Info.Creator = "Folio";
        ApplyStamps(result, options);
        var pages = result.PageCount;
        PdfFiles.Save(result, output);
        return pages;
    }

    internal static PdfPage AddSizedPage(PdfDocument document, PageSize size)
    {
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(size.Width);
        page.Height = XUnit.FromPoint(size.Height);
        return page;
    }

    /// <summary>
    /// Redraws a page tilted by an arbitrary angle onto a new page of its displayed size (quarter turns included),
    /// shrunk just enough that no corner is cut off.
    /// </summary>
    private static void AddTiltedPage(PdfDocument document, PdfDocument input, PdfPageSource source)
    {
        if (source.PageIndex < 0 || source.PageIndex >= input.PageCount)
            throw new PdfWriteException($"Page {source.PageIndex + 1} isn't in \"{Path.GetFileName(source.Path)}\".");
        var original = input.Pages[source.PageIndex];
        var turned = PdfFiles.Normalize(original.Rotate + source.QuarterTurns * 90);
        var media = PdfFiles.MediaSize(original);
        var display = turned % 180 == 0 ? media : new XSize(media.Height, media.Width);
        var page = AddSizedPage(document, new PageSize(display.Width, display.Height));

        // XPdfForm's handling of a page's own /Rotate is awkward, so draw from an unturned copy of the page and do
        // the whole rotation here: its /Rotate, the plan's turns and the tilt.
        using var unturned = new MemoryStream();
        using (var single = new PdfDocument())
        {
            var copy = single.AddPage(original);
            copy.Rotate = 0;
            single.Save(unturned, closeStream: false);
        }
        unturned.Position = 0;

        using var form = XPdfForm.FromStream(unturned);
        form.PageNumber = 1;
        var total = turned + PageTilt.Normalize(source.Degrees);
        var scale = PageTilt.FitScale(media.Width, media.Height, total, display.Width, display.Height);
        using var gfx = XGraphics.FromPdfPage(page);
        gfx.TranslateTransform(display.Width / 2, display.Height / 2);
        gfx.RotateTransform(total);
        gfx.ScaleTransform(scale);
        gfx.DrawImage(form, -media.Width / 2, -media.Height / 2, media.Width, media.Height);
    }

    private static void AddImagePage(PdfDocument document, ImagePageSource source)
    {
        XImage image;
        try
        {
            image = XImage.FromFile(source.Path);
        }
        catch (Exception e)
        {
            throw new PdfWriteException($"Couldn't read the picture \"{Path.GetFileName(source.Path)}\": {e.Message}", e);
        }

        using (image)
        {
            var natural = new XSize(Math.Max(1, image.PointWidth), Math.Max(1, image.PointHeight));
            var size = source.Setup.SizeFor(natural.Width, natural.Height);
            var page = AddSizedPage(document, size);
            var margin = Math.Min(source.Setup.Margin, Math.Min(size.Width, size.Height) / 4);
            var box = new XRect(margin, margin, size.Width - 2 * margin, size.Height - 2 * margin);
            var scale = Math.Min(box.Width / natural.Width, box.Height / natural.Height);
            var drawn = new XSize(natural.Width * scale, natural.Height * scale);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(image, box.X + (box.Width - drawn.Width) / 2, box.Y + (box.Height - drawn.Height) / 2, drawn.Width, drawn.Height);
        }
    }

    internal static void ApplyStamps(PdfDocument document, ComposeOptions? options)
    {
        if (options?.PageNumbers is null && string.IsNullOrWhiteSpace(options?.Watermark?.Text)) return;
        var count = document.PageCount;
        for (var i = 0; i < count; i++)
        {
            var page = document.Pages[i];
            using var gfx = PdfFiles.DrawUpright(page, out var size);
            if (options.Watermark is { Text: { Length: > 0 } text } watermark) DrawWatermark(gfx, size, text, watermark.Opacity);
            if (options.PageNumbers is { } numbers) DrawPageNumber(gfx, size, numbers.TextFor(i + 1, count), numbers.Position);
        }
    }

    private static void DrawWatermark(XGraphics gfx, XSize size, string text, double opacity)
    {
        var diagonal = Math.Sqrt(size.Width * size.Width + size.Height * size.Height);
        var probe = new XFont(SystemFontResolver.Sans, 100, XFontStyleEx.Bold);
        var width = gfx.MeasureString(text, probe).Width;
        var fontSize = Math.Clamp(100 * diagonal * 0.7 / Math.Max(1, width), 12, 160);
        var font = new XFont(SystemFontResolver.Sans, fontSize, XFontStyleEx.Bold);
        var alpha = (int)Math.Round(Math.Clamp(opacity, 0.02, 1) * 255);
        var brush = new XSolidBrush(XColor.FromArgb(alpha, 120, 120, 120));
        var angle = -Math.Atan2(size.Height, size.Width) * 180 / Math.PI;

        var state = gfx.Save();
        gfx.TranslateTransform(size.Width / 2, size.Height / 2);
        gfx.RotateTransform(angle);
        gfx.DrawString(text, font, brush, new XRect(-diagonal / 2, -fontSize, diagonal, fontSize * 2), XStringFormats.Center);
        gfx.Restore(state);
    }

    private static void DrawPageNumber(XGraphics gfx, XSize size, string text, StampPosition position)
    {
        var font = new XFont(SystemFontResolver.Sans, 9.5);
        var brush = new XSolidBrush(XColor.FromArgb(255, 70, 70, 70));
        const double edge = 28;
        var line = 14;
        var top = position == StampPosition.TopRight ? edge - line / 2.0 : size.Height - edge - line / 2.0;
        var rect = new XRect(edge, top, size.Width - 2 * edge, line);
        var format = position switch
        {
            StampPosition.BottomLeft => XStringFormats.CenterLeft,
            StampPosition.BottomRight or StampPosition.TopRight => XStringFormats.CenterRight,
            _ => XStringFormats.Center,
        };
        gfx.DrawString(text, font, brush, rect, format);
    }
}
