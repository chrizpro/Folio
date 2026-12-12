using Folio.Documents;
using Folio.Organize;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Folio.Pdf.Writing;

/// <summary>Reading, saving and drawing helpers shared by the writer, composer and signer.</summary>
internal static class PdfFiles
{
    /// <summary>
    /// Opens a PDF for copying pages out of it. PDFsharp is strict about syntax that viewers shrug off, so when it
    /// refuses a file, PDFium (which shows it fine) writes a clean copy in memory and that is read instead. The file
    /// on disk is only ever read.
    /// </summary>
    public static PdfDocument OpenForImport(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new PdfWriteException($"Couldn't read \"{Path.GetFileName(path)}\": {e.Message}", e);
        }

        try
        {
            return DropDanglingReferences(PdfReader.Open(new MemoryStream(bytes, writable: false), PdfDocumentOpenMode.Import));
        }
        catch (Exception first) when (first is not PdfWriteException)
        {
            var repaired = Pdfium.PdfiumRewriter.Rewrite(bytes);
            if (repaired is not null)
            {
                try
                {
                    return DropDanglingReferences(PdfReader.Open(new MemoryStream(repaired, writable: false), PdfDocumentOpenMode.Import));
                }
                catch (Exception)
                {
                    // Fall through and report the original problem.
                }
            }
            throw new PdfWriteException($"Couldn't read \"{Path.GetFileName(path)}\" for editing: {first.Message}", first);
        }
    }

    /// <summary>
    /// Removes references to objects the file doesn't contain ("1134 0 R" with no object 1134). Viewers read them
    /// as null, as the PDF spec says, but PDFsharp's page import throws on them — so treat them as null here too.
    /// </summary>
    internal static PdfDocument DropDanglingReferences(PdfDocument document)
    {
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var obj in document.Internals.GetAllObjects()) Clean(obj);
        Clean(document.Internals.Catalog);
        return document;

        void Clean(PdfItem? item)
        {
            if (item is PdfReference { Value: var target }) item = target;
            if (item is not PdfObject obj || !seen.Add(obj)) return;
            if (obj is PdfDictionary dictionary)
            {
                foreach (var key in dictionary.Elements.Keys.ToList())
                {
                    if (Dangling(dictionary.Elements[key])) dictionary.Elements.Remove(key);
                    else Clean(dictionary.Elements[key]);
                }
            }
            else if (obj is PdfArray array)
            {
                for (var i = 0; i < array.Elements.Count; i++)
                {
                    if (Dangling(array.Elements[i])) array.Elements[i] = PdfNull.Value;
                    else Clean(array.Elements[i]);
                }
            }
        }

        bool Dangling(PdfItem? item) =>
            item is PdfReference reference && (reference.Value is null || document.Internals.GetObject(reference.ObjectID) is null);
    }

    public static void CopyInfo(PdfDocument from, PdfDocument to)
    {
        to.Info.Title = from.Info.Title;
        to.Info.Author = from.Info.Author;
        to.Info.Subject = from.Info.Subject;
        to.Info.Keywords = from.Info.Keywords;
        to.Info.Creator = string.IsNullOrEmpty(from.Info.Creator) ? "Folio" : from.Info.Creator;
    }

    public static void ApplyInfo(DocumentInfo info, PdfDocument to)
    {
        to.Info.Title = info.Title;
        to.Info.Author = info.Author;
        to.Info.Subject = info.Subject;
        to.Info.Keywords = info.Keywords;
        to.Info.Creator = string.IsNullOrEmpty(info.Creator) ? "Folio" : info.Creator;
    }

    /// <summary>Adds a copy of a page, turned <paramref name="quarterTurns"/> × 90° clockwise on top of its own /Rotate.</summary>
    public static PdfPage AddPage(PdfDocument to, PdfDocument from, int index, int quarterTurns, string sourceName)
    {
        if (index < 0 || index >= from.PageCount)
            throw new PdfWriteException($"Page {index + 1} isn't in \"{sourceName}\".");
        var page = to.AddPage(from.Pages[index]);
        if (quarterTurns != 0) page.Rotate = Normalize(page.Rotate + quarterTurns * 90);
        return page;
    }

    /// <summary>
    /// Copying pages brings their form widgets but not the document's field list, so the fields stop being fields.
    /// This lists the copied fields again (and keeps the source form's default appearance settings).
    /// </summary>
    public static void KeepFormFields(PdfDocument result, IEnumerable<PdfDocument> sources)
    {
        var roots = new List<PdfDictionary>();
        for (var i = 0; i < result.PageCount; i++)
        {
            var annots = result.Pages[i].Elements.GetArray("/Annots");
            if (annots is null) continue;
            foreach (var item in annots.Elements)
            {
                if ((item as PdfSharp.Pdf.Advanced.PdfReference)?.Value is not PdfDictionary widget) continue;
                if (widget.Elements.GetName("/Subtype") != "/Widget") continue;
                var root = widget;
                while (root.Elements["/Parent"] is PdfSharp.Pdf.Advanced.PdfReference { Value: PdfDictionary parent }) root = parent;
                if (root.Elements["/FT"] is null && root.Elements["/T"] is null) continue;   // a button that isn't a field
                if (!roots.Any(r => ReferenceEquals(r, root))) roots.Add(root);
            }
        }
        if (roots.Count == 0) return;
        var catalog = result.Internals.Catalog;
        var form = new PdfDictionary(result);
        result.Internals.AddObject(form);
        var fields = new PdfArray(result);
        foreach (var root in roots)
        {
            if (root.Reference is null) result.Internals.AddObject(root);
            fields.Elements.Add(root.Reference!);
        }
        form.Elements["/Fields"] = fields;
        foreach (var source in sources)
        {
            if (source.Internals.Catalog.Elements.GetDictionary("/AcroForm") is not { } old) continue;
            if (old.Elements["/DA"] is PdfString da) form.Elements["/DA"] = new PdfString(da.Value);
            if (old.Elements["/NeedAppearances"] is PdfBoolean need) form.Elements["/NeedAppearances"] = new PdfBoolean(need.Value);
            break;
        }
        catalog.Elements["/AcroForm"] = form.Reference;
    }

    public static int Normalize(int degrees) => ((degrees % 360) + 360) % 360;

    /// <summary>Saves next to the target, then swaps it in, so a failed save never leaves half a file.</summary>
    public static void Save(PdfDocument document, string output)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            document.Save(temp);
            File.Move(temp, output, overwrite: true);
        }
        catch (Exception e)
        {
            try { File.Delete(temp); } catch (IOException) { }
            if (e is PdfWriteException) throw;
            throw new PdfWriteException($"Couldn't save \"{Path.GetFileName(output)}\": {e.Message}", e);
        }
    }

    /// <summary>The page's media box size, before its /Rotate.</summary>
    public static XSize MediaSize(PdfPage page)
    {
        var box = page.MediaBox;
        return new XSize(Math.Abs(box.Width), Math.Abs(box.Height));
    }

    /// <summary>The page as displayed: its /Rotate applied.</summary>
    public static XSize DisplaySize(PdfPage page)
    {
        var size = MediaSize(page);
        return Normalize(page.Rotate) % 180 == 0 ? size : new XSize(size.Height, size.Width);
    }

    /// <summary>
    /// Maps coordinates of the page as displayed (origin top-left, its /Rotate applied) onto the unturned page
    /// of <paramref name="unturned"/> size, origin top-left. Prepend it to draw upright on a turned page.
    /// </summary>
    public static XMatrix DisplayToUnturned(XSize unturned, int rotateDegrees)
    {
        var w = unturned.Width;
        var h = unturned.Height;
        return Normalize(rotateDegrees) switch
        {
            90 => new XMatrix(0, -1, 1, 0, 0, h),
            180 => new XMatrix(-1, 0, 0, -1, w, h),
            270 => new XMatrix(0, 1, -1, 0, w, 0),
            _ => XMatrix.Identity,
        };
    }

    /// <summary>Opens a page for drawing on top of its content, in displayed coordinates.</summary>
    public static XGraphics DrawUpright(PdfPage page, out XSize displaySize)
    {
        var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        var rotate = Normalize(page.Rotate);
        displaySize = DisplaySize(page);
        // XGraphics already turns landscape-marked pages itself; only add what it leaves out.
        var applied = UprightCorrection(page);
        if (applied != 0) gfx.MultiplyTransform(DisplayToUnturned(new XSize(gfx.PageSize.Width, gfx.PageSize.Height), applied));
        _ = rotate;
        return gfx;
    }

    /// <summary>The rotation, in degrees, that drawing code must still undo for a page's /Rotate.</summary>
    internal static Func<PdfPage, int> UprightCorrection { get; set; } = page => Normalize(page.Rotate);
}
