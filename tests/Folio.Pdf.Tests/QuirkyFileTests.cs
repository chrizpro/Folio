using System.Text;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Signing;
using Folio.Pdf.Writing;
using Folio.Signing;

namespace Folio.PdfTests;

/// <summary>Files PDFsharp can't parse but viewers (and PDFium) can: Folio must still edit them.</summary>
public sealed class QuirkyFileTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    /// <summary>A MiniPdf with a stray '#' in the page dictionary, which PDFsharp rejects.</summary>
    private string Quirky()
    {
        var path = MiniPdf.Write(_dir.File("quirky.pdf"), "Alpha", "Beta");
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        text = text.Replace("/Type /Page /Parent", "/Type /Page # /Parent");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(text));
        return path;
    }

    [Fact]
    public void A_file_pdfsharp_rejects_is_still_written_through_pdfium()
    {
        var source = Quirky();
        Assert.ThrowsAny<Exception>(() => PdfSharp.Pdf.IO.PdfReader.Open(source, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import));
        var before = File.ReadAllBytes(source);

        var output = _dir.File("out.pdf");
        new PdfSharpWriter().Write(source, [new PlannedPage(1, 0), new PlannedPage(0, 0)], output);

        using var doc = new PdfiumEngine().Open(output);
        Assert.Equal(2, doc.PageCount);
        Assert.NotEmpty(doc.Search("Beta", false, default).Where(h => h.PageIndex == 0));
        Assert.Equal(before, File.ReadAllBytes(source)); // the original is only read
    }

    /// <summary>
    /// A MiniPdf whose pages point at an object the file doesn't contain (seen in real files). PDFsharp opens it
    /// but its page import throws KeyNotFoundException on the dangling reference.
    /// </summary>
    private string Dangling()
    {
        var path = MiniPdf.Write(_dir.File("dangling.pdf"), "Alpha", "Beta");
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        text = text.Replace("/Font << /F1 3 0 R >>", "/Font << /F1 3 0 R >> /XObject << /Im9 1134 0 R >>");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(text));
        return path;
    }

    [Fact]
    public void Pages_pointing_at_missing_objects_are_still_written()
    {
        var source = Dangling();
        var output = _dir.File("out.pdf");
        new PdfSharpWriter().Write(source, [new PlannedPage(1, 0), new PlannedPage(0, 1)], output);

        using var doc = new PdfiumEngine().Open(output);
        Assert.Equal(2, doc.PageCount);
        Assert.Contains(doc.Search("Beta", false, default), h => h.PageIndex == 0);
    }

    [Fact]
    public void Pages_pointing_at_missing_objects_can_be_signed_visibly()
    {
        var output = _dir.File("signed.pdf");
        new PdfSharpSigner().Sign(Dangling(), [new PlannedPage(0, 0)], output,
            new SignatureRequest(TestAssets.Certificate(), Placement: new SignaturePlacement(0, new PageRect(300, 600, 220, 70))));

        using var doc = new PdfiumEngine().Open(output);
        Assert.Equal(SignatureStatus.ValidUntrusted, Assert.Single(doc.GetSignatures()).Status);
    }
}
