using System.Security.Cryptography.X509Certificates;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Signing;
using Folio.Pdf.Writing;
using Folio.Signing;

namespace Folio.PdfTests;

public sealed class SignatureFieldTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PdfiumEngine _engine = new();
    private readonly PdfSharpSignatureFields _fields = new();
    private readonly X509Certificate2 _certificate = TestAssets.Certificate();

    public void Dispose()
    {
        _certificate.Dispose();
        _dir.Dispose();
    }

    private static IReadOnlyList<PlannedPage> All(int count) => PagePlan.Identity(count).Pages;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void An_added_field_is_found_and_drawn_where_it_was_put(int quarterTurns)
    {
        var source = MiniPdf.Write(_dir.File("blank.pdf"), "");
        var size = new PageSize(612, 792).Rotated(quarterTurns);
        var box = new PageRect(size.Width - 280, size.Height - 130, 230, 72);
        var output = _dir.File("field.pdf");
        _fields.Add(source, [new PlannedPage(0, quarterTurns)], output, new SignatureField("Signature", 0, box, "Approving official"), null);

        var field = Assert.Single(_fields.FindEmpty(output));
        Assert.Equal("Signature1", field.Name);
        Assert.Equal("Approving official", field.Label);
        Assert.Equal(0, field.PageIndex);
        Assert.Equal(box.X, field.Rect.X, 1);
        Assert.Equal(box.Y, field.Rect.Y, 1);
        Assert.Equal(box.Width, field.Rect.Width, 1);

        using var doc = _engine.Open(output);
        Assert.Empty(doc.GetSignatures());
        var ink = TestAssets.InkBounds(doc, 0, TestAssets.NotWhite)!.Value;
        Assert.InRange(ink.X, box.X - 2, box.X + 3);
        Assert.InRange(ink.Y, box.Y - 2, box.Y + 3);
        // The teal edge is on the left as the page is shown, so the box reads upright.
        var bar = TestAssets.InkBounds(doc, 0, TestAssets.Teal)!.Value;
        Assert.InRange(bar.X, box.X - 2, box.X + 3);
    }

    [Fact]
    public void Fields_survive_page_edits_and_get_new_names()
    {
        var source = MiniPdf.Write(_dir.File("doc.pdf"), "One", "Two");
        var first = _dir.File("one.pdf");
        _fields.Add(source, All(2), first, new SignatureField("Signature", 1, new PageRect(72, 600, 200, 60)), null);
        var second = _dir.File("two.pdf");
        _fields.Add(first, All(2), second, new SignatureField("Signature", 0, new PageRect(72, 600, 200, 60)), null);
        Assert.Equal(["Signature2", "Signature1"], _fields.FindEmpty(second).Select(f => f.Name));

        // Reordering pages (a rebuild) keeps both fields as real fields.
        var moved = _dir.File("moved.pdf");
        new PdfSharpWriter().Write(second, [new PlannedPage(1, 0), new PlannedPage(0, 0)], moved);
        var fields = _fields.FindEmpty(moved);
        Assert.Equal([("Signature1", 0), ("Signature2", 1)], fields.Select(f => (f.Name, f.PageIndex)).OrderBy(f => f.Item1));
        using var reread = PdfFiles.OpenForImport(moved);
        Assert.Equal(2, reread.Internals.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetArray("/Fields")!.Elements.Count);
    }

    [Fact]
    public void Signing_into_a_field_fills_it()
    {
        var source = MiniPdf.Write(_dir.File("blank.pdf"), "");
        var withField = _dir.File("field.pdf");
        var box = new PageRect(300, 640, 230, 72);
        _fields.Add(source, All(1), withField, new SignatureField("Signature", 0, box, "Commander"), null);
        var also = _dir.File("two-fields.pdf");
        _fields.Add(withField, All(1), also, new SignatureField("Signature", 0, new PageRect(40, 640, 200, 60), "Witness"), null);

        var signed = _dir.File("signed.pdf");
        new PdfSharpSigner().Sign(also, All(1), signed, new SignatureRequest(_certificate, Reason: "Approved", FieldName: "Signature1"));

        using var doc = _engine.Open(signed);
        Assert.Equal(SignatureStatus.ValidUntrusted, Assert.Single(doc.GetSignatures()).Status);
        Assert.Equal("Signature2", Assert.Single(_fields.FindEmpty(signed)).Name);   // the other one still waits
        // The signature sits where the field was.
        var bars = TestAssets.InkBounds(doc, 0, TestAssets.Teal)!.Value;
        Assert.InRange(bars.X + bars.Width, box.X - 2, box.X + 230);
    }
}
