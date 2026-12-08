using System.Globalization;
using System.Text;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Writing;
using Folio.Signing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace Folio.Pdf.Signing;

/// <summary>
/// Empty signature fields, written as plain PDF dictionaries (a /Sig field merged with its widget) with a drawn
/// "Sign here" appearance, so every reader shows the box and Acrobat offers to sign it.
/// </summary>
public sealed class PdfSharpSignatureFields : ISignatureFields
{
    public IReadOnlyList<SignatureField> FindEmpty(string path)
    {
        using var document = PdfFiles.OpenForImport(path);
        return FindEmpty(document);
    }

    internal static List<SignatureField> FindEmpty(PdfDocument document)
    {
        var found = new List<SignatureField>();
        for (var i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            foreach (var widget in Widgets(page))
            {
                if (FieldValue(widget, "/FT") is not PdfName { Value: "/Sig" }) continue;
                if (FieldValue(widget, "/V") is { } v && v is not PdfNull) continue;
                var name = FullName(widget);
                if (name.Length == 0) continue;
                var rect = widget.Elements.GetRectangle("/Rect");
                if (rect.Width < 1 || rect.Height < 1) continue;
                var label = (FieldValue(widget, "/TU") as PdfString)?.Value ?? "";
                found.Add(new SignatureField(name, i, DisplayRect(page, rect), label == name ? "" : label));
            }
        }
        return found;
    }

    public void Add(string source, IReadOnlyList<PlannedPage> pages, string output, SignatureField field, DocumentInfo? info)
    {
        using var input = PdfFiles.OpenForImport(source);
        using var document = PdfSharpWriter.Build(input, Path.GetFileName(source), pages, info);
        if (field.PageIndex < 0 || field.PageIndex >= document.PageCount)
            throw new PdfWriteException($"Page {field.PageIndex + 1} isn't in the document.");
        var taken = FindAllNames(document);
        var name = UniqueName(field.Name, taken);
        AddField(document, document.Pages[field.PageIndex], field with { Name = name });
        PdfFiles.Save(document, output);
    }

    /// <summary>"Signature1", "Signature2", …: the next name no field uses.</summary>
    internal static string UniqueName(string wanted, ISet<string> taken)
    {
        wanted = string.IsNullOrWhiteSpace(wanted) ? "Signature" : wanted.Trim().Replace('.', '_');
        if (!taken.Contains(wanted) && !wanted.Equals("Signature", StringComparison.Ordinal)) return wanted;
        var stem = wanted.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        for (var n = 1; ; n++)
            if (!taken.Contains(stem + n)) return stem + n;
    }

    internal static void AddField(PdfDocument document, PdfPage page, SignatureField field)
    {
        var rect = PdfSharpSigner.FieldRectangle(page, field.Rect);
        var rotate = PdfFiles.Normalize(page.Rotate);
        var widget = new PdfDictionary(document);
        widget.Elements["/Type"] = new PdfName("/Annot");
        widget.Elements["/Subtype"] = new PdfName("/Widget");
        widget.Elements["/FT"] = new PdfName("/Sig");
        widget.Elements["/T"] = new PdfString(field.Name, PdfStringEncoding.Unicode);
        if (field.Label.Length > 0) widget.Elements["/TU"] = new PdfString(field.Label, PdfStringEncoding.Unicode);
        widget.Elements["/F"] = new PdfInteger(4);                        // Print
        widget.Elements["/Rect"] = new PdfRectangle(new PdfSharp.Drawing.XRect(rect.X, rect.Y, rect.Width, rect.Height));
        if (rotate != 0)
        {
            var mk = new PdfDictionary(document);
            mk.Elements["/R"] = new PdfInteger(rotate);
            widget.Elements["/MK"] = mk;
        }
        document.Internals.AddObject(widget);
        widget.Elements["/P"] = page.Reference!;

        var appearance = Appearance(document, rect.Width, rect.Height, rotate, field.Label);
        var ap = new PdfDictionary(document);
        ap.Elements["/N"] = appearance.Reference!;
        widget.Elements["/AP"] = ap;

        Annots(page).Elements.Add(widget.Reference!);
        FieldList(document).Elements.Add(widget.Reference!);
    }

    /// <summary>Takes an empty signature field out (it's about to be replaced by a signature); its box, or null.</summary>
    internal static PageRect? RemoveField(PdfDocument document, string name, out int pageIndex)
    {
        pageIndex = -1;
        for (var i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            var annots = page.Elements.GetArray("/Annots");
            if (annots is null) continue;
            for (var a = 0; a < annots.Elements.Count; a++)
            {
                if (annots.Elements[a] is not PdfReference { Value: PdfDictionary widget } reference) continue;
                if (!IsWidget(widget) || FullName(widget) != name) continue;
                var box = DisplayRect(page, widget.Elements.GetRectangle("/Rect"));
                annots.Elements.RemoveAt(a);
                RemoveFromFields(document, reference);
                pageIndex = i;
                return box;
            }
        }
        return null;
    }

    // ---- Reading ---------------------------------------------------------------------------------------------

    internal static IEnumerable<PdfDictionary> Widgets(PdfPage page)
    {
        var annots = page.Elements.GetArray("/Annots");
        if (annots is null) yield break;
        foreach (var item in annots.Elements)
            if ((item as PdfReference)?.Value is PdfDictionary d && IsWidget(d)) yield return d;
    }

    private static bool IsWidget(PdfDictionary d) => d.Elements.GetName("/Subtype") == "/Widget";

    /// <summary>A field value, looked up through /Parent (where inheritable values often live).</summary>
    private static PdfItem? FieldValue(PdfDictionary field, string key)
    {
        for (var d = field; d is not null; d = Parent(d))
        {
            var item = d.Elements[key];
            if (item is PdfReference r) item = r.Value;
            if (item is not null) return item;
        }
        return null;
    }

    private static PdfDictionary? Parent(PdfDictionary d) => d.Elements["/Parent"] switch
    {
        PdfReference { Value: PdfDictionary p } => p,
        PdfDictionary p => p,
        _ => null,
    };

    /// <summary>The field's full name: its own /T and its parents', joined with dots.</summary>
    private static string FullName(PdfDictionary widget)
    {
        var parts = new List<string>();
        for (var d = widget; d is not null; d = Parent(d))
            if (d.Elements["/T"] is PdfString { Value: { Length: > 0 } t }) parts.Insert(0, t);
        return string.Join('.', parts);
    }

    private static HashSet<string> FindAllNames(PdfDocument document)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < document.PageCount; i++)
            foreach (var widget in Widgets(document.Pages[i]))
                names.Add(FullName(widget));
        return names;
    }

    /// <summary>A /Rect (unturned page space, bottom-left origin) as a box on the displayed page.</summary>
    private static PageRect DisplayRect(PdfPage page, PdfRectangle rect)
    {
        var media = page.MediaBox;
        var left = Math.Min(media.X1, media.X2);
        var top = Math.Max(media.Y1, media.Y2);
        var x = Math.Min(rect.X1, rect.X2);
        var yTop = Math.Max(rect.Y1, rect.Y2);
        var unturned = new PageRect(x - left, top - yTop, Math.Abs(rect.X2 - rect.X1), Math.Abs(rect.Y2 - rect.Y1));
        var mediaSize = PdfFiles.MediaSize(page);
        return unturned.Rotated(new PageSize(mediaSize.Width, mediaSize.Height), PdfFiles.Normalize(page.Rotate) / 90);
    }

    // ---- Writing ---------------------------------------------------------------------------------------------

    private static PdfArray Annots(PdfPage page)
    {
        if (page.Elements.GetArray("/Annots") is { } existing) return existing;
        var annots = new PdfArray(page.Owner);
        page.Elements["/Annots"] = annots;
        return annots;
    }

    private static PdfDictionary AcroForm(PdfDocument document)
    {
        var catalog = document.Internals.Catalog;
        if (catalog.Elements["/AcroForm"] is PdfReference { Value: PdfDictionary byRef }) return byRef;
        if (catalog.Elements["/AcroForm"] is PdfDictionary direct) return direct;
        var form = new PdfDictionary(document);
        document.Internals.AddObject(form);
        catalog.Elements["/AcroForm"] = form.Reference;
        return form;
    }

    private static PdfArray FieldList(PdfDocument document)
    {
        var form = AcroForm(document);
        if (form.Elements.GetArray("/Fields") is { } fields) return fields;
        var created = new PdfArray(document);
        form.Elements["/Fields"] = created;
        return created;
    }

    private static void RemoveFromFields(PdfDocument document, PdfReference widget)
    {
        if (document.Internals.Catalog.Elements["/AcroForm"] is null) return;
        var fields = FieldList(document);
        for (var i = fields.Elements.Count - 1; i >= 0; i--)
            if (ReferenceEquals((fields.Elements[i] as PdfReference)?.Value, widget.Value)) fields.Elements.RemoveAt(i);
        // Also a kid of a parent field.
        if (Parent((PdfDictionary)widget.Value) is { } parent && parent.Elements.GetArray("/Kids") is { } kids)
            for (var i = kids.Elements.Count - 1; i >= 0; i--)
                if (ReferenceEquals((kids.Elements[i] as PdfReference)?.Value, widget.Value)) kids.Elements.RemoveAt(i);
    }

    /// <summary>
    /// The "Sign here" box: a pale wash, a teal edge, a signing line with an ×, and the label under it. Drawn
    /// upright on the displayed page (turned against the page's /Rotate).
    /// </summary>
    private static PdfDictionary Appearance(PdfDocument document, double width, double height, int rotate, string label)
    {
        // Size as displayed.
        double w = rotate % 180 == 0 ? width : height, h = rotate % 180 == 0 ? height : width;
        var c = CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.###", c);
        var s = new StringBuilder();
        // Display space → the form's (unturned) space.
        switch (rotate)
        {
            case 90: s.Append($"0 1 -1 0 {F(width)} 0 cm\n"); break;
            case 180: s.Append($"-1 0 0 -1 {F(width)} {F(height)} cm\n"); break;
            case 270: s.Append($"0 -1 1 0 0 {F(height)} cm\n"); break;
        }
        s.Append($"0.93 0.97 0.975 rg 0 0 {F(w)} {F(h)} re f\n");
        s.Append($"0.071 0.518 0.588 rg 0 0 {F(Math.Min(3, w * 0.02))} {F(h)} re f\n");
        var pad = Math.Min(10, w * 0.06);
        var lineY = h * 0.34;
        var size = Math.Clamp(h * 0.2, 5, 12);
        s.Append($"0.35 0.38 0.41 RG 0.75 w {F(pad)} {F(lineY)} m {F(w - pad)} {F(lineY)} l S\n");
        s.Append($"BT /Helv {F(size)} Tf 0.071 0.518 0.588 rg {F(pad)} {F(lineY + size * 0.45)} Td ({Escape("× Sign here")}) Tj ET\n");
        if (label.Length > 0)
        {
            var small = Math.Clamp(h * 0.13, 4, 8);
            // Helvetica averages about half an em per character: cut the label to the box.
            var fit = Math.Max(1, (int)((w - 2 * pad) / (small * 0.5)));
            var text = label.Length > fit ? label[..Math.Max(1, fit - 1)] + "…" : label;
            s.Append($"BT /Helv {F(small)} Tf 0.35 0.38 0.41 rg {F(pad)} {F(Math.Max(1.5, lineY - small * 1.3))} Td ({Escape(text)}) Tj ET\n");
        }

        var font = new PdfDictionary(document);
        font.Elements["/Type"] = new PdfName("/Font");
        font.Elements["/Subtype"] = new PdfName("/Type1");
        font.Elements["/BaseFont"] = new PdfName("/Helvetica");
        font.Elements["/Encoding"] = new PdfName("/WinAnsiEncoding");
        var fonts = new PdfDictionary(document);
        fonts.Elements["/Helv"] = font;
        var resources = new PdfDictionary(document);
        resources.Elements["/Font"] = fonts;

        var form = new PdfDictionary(document);
        form.Elements["/Type"] = new PdfName("/XObject");
        form.Elements["/Subtype"] = new PdfName("/Form");
        form.Elements["/BBox"] = new PdfRectangle(new PdfSharp.Drawing.XRect(0, 0, width, height));
        form.Elements["/Resources"] = resources;
        form.CreateStream(Encoding.Latin1.GetBytes(s.ToString()));
        document.Internals.AddObject(form);
        return form;
    }

    /// <summary>A PDF literal string in WinAnsi: brackets and backslashes escaped, other characters approximated.</summary>
    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var mapped = ch switch
            {
                '…' => "\\205",
                '×' => "\\327",
                '\u2013' => "\\226",
                '\u2014' => "\\227",
                '\u2018' or '\u2019' => "'",
                '\u201C' or '\u201D' => "\"",
                '(' or ')' or '\\' => "\\" + ch,
                _ when ch < 32 => " ",
                _ when ch > 255 => "?",
                _ => ch.ToString(),
            };
            sb.Append(mapped);
        }
        return sb.ToString();
    }
}
