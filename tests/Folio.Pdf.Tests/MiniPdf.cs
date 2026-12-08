using System.Globalization;
using System.Text;

namespace Folio.PdfTests;

/// <summary>
/// Writes tiny, valid PDFs by hand: one line of Helvetica text per page (a standard font, so nothing is embedded),
/// an Info dictionary and an optional outline. Deterministic and needs no font files.
/// </summary>
public static class MiniPdf
{
    public sealed record Page(string Text, double Width = 612, double Height = 792);

    public static string Write(string path, IReadOnlyList<Page> pages, string title = "Test document",
        string author = "Folio tests", IReadOnlyList<(string Title, int PageIndex)>? outline = null)
    {
        File.WriteAllBytes(path, Build(pages, title, author, outline));
        return path;
    }

    public static string Write(string path, params string[] pageTexts) =>
        Write(path, pageTexts.Select(t => new Page(t)).ToList());

    public static byte[] Build(IReadOnlyList<Page> pages, string title, string author,
        IReadOnlyList<(string Title, int PageIndex)>? outline)
    {
        // Object numbers: 1 catalog, 2 pages, 3 font, 4 info, 5.. page/content pairs, then the outline.
        var objects = new List<string>();
        var pageObj = Enumerable.Range(0, pages.Count).Select(i => 5 + i * 2).ToArray();
        var outlineRoot = 5 + pages.Count * 2;
        var hasOutline = outline is { Count: > 0 };

        objects.Add($"<< /Type /Catalog /Pages 2 0 R{(hasOutline ? $" /Outlines {outlineRoot} 0 R /PageMode /UseOutlines" : "")} >>");
        objects.Add($"<< /Type /Pages /Kids [{string.Join(' ', pageObj.Select(n => $"{n} 0 R"))}] /Count {pages.Count} >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        objects.Add($"<< /Title ({Escape(title)}) /Author ({Escape(author)}) /Creator (MiniPdf) /CreationDate (D:20261206143000Z) >>");

        for (var i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            objects.Add(F($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {p.Width} {p.Height}] /Resources << /Font << /F1 3 0 R >> >> /Contents {pageObj[i] + 1} 0 R >>"));
            var content = F($"BT /F1 24 Tf 72 {p.Height - 100} Td ({Escape(p.Text)}) Tj ET");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        if (hasOutline)
        {
            var first = outlineRoot + 1;
            var last = outlineRoot + outline!.Count;
            objects.Add($"<< /Type /Outlines /First {first} 0 R /Last {last} 0 R /Count {outline.Count} >>");
            for (var i = 0; i < outline.Count; i++)
            {
                var n = first + i;
                var (t, pageIndex) = outline[i];
                var links = (i > 0 ? $" /Prev {n - 1} 0 R" : "") + (i < outline.Count - 1 ? $" /Next {n + 1} 0 R" : "");
                objects.Add(F($"<< /Title ({Escape(t)}) /Parent {outlineRoot} 0 R /Dest [{pageObj[pageIndex]} 0 R /XYZ 0 {pages[pageIndex].Height} 0]{links} >>"));
            }
        }

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info 4 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A temporary folder deleted at the end of a test.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "folio-tests", Guid.NewGuid().ToString("N"));

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}
