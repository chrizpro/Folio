using System.Security.Cryptography.X509Certificates;
using System.Text;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Signing;
using Folio.Signing;

namespace Folio.PdfTests;

public sealed class SigningTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PdfiumEngine _engine = new();
    private readonly PdfSharpSigner _signer = new();
    private readonly X509Certificate2 _certificate = TestAssets.Certificate();

    public void Dispose()
    {
        _certificate.Dispose();
        _dir.Dispose();
    }

    private string Source(params string[] pages) => MiniPdf.Write(_dir.File("source.pdf"), pages);

    private static IReadOnlyList<PlannedPage> All(int count) => PagePlan.Identity(count).Pages;

    [Fact]
    public void Invisible_signature_checks_out_but_is_untrusted_when_self_signed()
    {
        var output = _dir.File("signed.pdf");
        _signer.Sign(Source("One", "Two"), All(2), output, new SignatureRequest(_certificate, Reason: "I approve", Location: "Norfolk"));

        using var doc = _engine.Open(output);
        Assert.Equal(2, doc.PageCount);
        var signature = Assert.Single(doc.GetSignatures());
        Assert.Equal("Folio Test Signer", signature.Signer);
        Assert.Equal("I approve", signature.Reason);
        Assert.Equal(SignatureStatus.ValidUntrusted, signature.Status);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d$", signature.SignedAt);
        Assert.Equal("Test document", doc.GetInfo().Title);
    }

    [Fact]
    public void Unsigned_documents_have_no_signatures()
    {
        using var doc = _engine.Open(Source("One"));
        Assert.Empty(doc.GetSignatures());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Visible_signature_lands_upright_in_the_chosen_box(int quarterTurns)
    {
        var source = MiniPdf.Write(_dir.File("blank.pdf"), "");
        var pages = new[] { new PlannedPage(0, quarterTurns) };
        var size = new PageSize(612, 792).Rotated(quarterTurns);
        var box = new PageRect(size.Width - 260, size.Height - 120, 220, 70);
        var output = _dir.File("visible.pdf");
        _signer.Sign(source, pages, output, new SignatureRequest(_certificate, Reason: "Approved",
            Placement: new SignaturePlacement(0, box)));

        using var doc = _engine.Open(output);
        Assert.Equal(SignatureStatus.ValidUntrusted, Assert.Single(doc.GetSignatures()).Status);

        var ink = TestAssets.InkBounds(doc, 0, TestAssets.NotWhite)!.Value;
        Assert.InRange(ink.X, box.X - 2, box.X + 4);
        Assert.InRange(ink.Y, box.Y - 2, box.Y + 12);
        Assert.InRange(ink.X + ink.Width, box.X + box.Width * 0.5, box.X + box.Width + 2);
        Assert.InRange(ink.Y + ink.Height, box.Y + box.Height * 0.5, box.Y + box.Height + 2);

        // The accent bar runs down the left edge, so the block reads upright.
        var bar = TestAssets.InkBounds(doc, 0, TestAssets.Teal)!.Value;
        Assert.InRange(bar.X, box.X - 2, box.X + 3);
        Assert.True(bar.Height > bar.Width * 4, $"bar {bar} should be tall and thin");
    }

    [Fact]
    public void Changing_signed_bytes_breaks_the_signature()
    {
        var output = _dir.File("signed.pdf");
        _signer.Sign(Source("One"), All(1), output, new SignatureRequest(_certificate));
        var bytes = File.ReadAllBytes(output);
        var at = IndexOf(bytes, "Test document");
        bytes[at] = (byte)'B';
        File.WriteAllBytes(output, bytes);

        using var doc = _engine.Open(output);
        Assert.Equal(SignatureStatus.Invalid, Assert.Single(doc.GetSignatures()).Status);
    }

    [Fact]
    public void Bytes_added_after_signing_are_reported()
    {
        var output = _dir.File("signed.pdf");
        _signer.Sign(Source("One"), All(1), output, new SignatureRequest(_certificate));
        File.AppendAllText(output, "\n% added later\n% " + new string('x', 80) + "\n");

        using var doc = _engine.Open(output);
        Assert.Equal(SignatureStatus.Modified, Assert.Single(doc.GetSignatures()).Status);
    }

    [Fact]
    public void Signing_applies_page_edits_and_new_properties()
    {
        var output = _dir.File("signed.pdf");
        var plan = PagePlan.Identity(3).Delete([1]).Pages;
        _signer.Sign(Source("One", "Two", "Three"), plan, output,
            new SignatureRequest(_certificate, Info: DocumentInfo.Empty with { Title = "Signed copy" }));
        using var doc = _engine.Open(output);
        Assert.Equal(2, doc.PageCount);
        Assert.Empty(doc.Search("Two", true));
        Assert.Equal("Signed copy", doc.GetInfo().Title);
        Assert.Equal(SignatureStatus.ValidUntrusted, Assert.Single(doc.GetSignatures()).Status);
    }

    [Fact]
    public void Certificate_without_a_private_key_is_refused()
    {
        using var publicOnly = X509CertificateLoader.LoadCertificate(_certificate.RawData);
        var e = Assert.Throws<PdfWriteException>(() =>
            _signer.Sign(Source("One"), All(1), _dir.File("x.pdf"), new SignatureRequest(publicOnly)));
        Assert.Contains("private key", e.Message);
    }

    [Fact]
    public void Certificate_files_load_with_their_password()
    {
        var pfx = _dir.File("id.pfx");
        File.WriteAllBytes(pfx, _certificate.Export(X509ContentType.Pkcs12, "secret"));
        var store = new SystemCertificateStore();

        var loaded = store.LoadFromFile(pfx, "secret");
        Assert.Equal("Folio Test Signer", loaded.Name);
        Assert.True(loaded.Certificate.HasPrivateKey);
        Assert.False(loaded.IsSmartCard);

        Assert.Throws<PdfWriteException>(() => store.LoadFromFile(pfx, "wrong"));
    }

    [Fact]
    public void Encryption_only_certificates_are_not_offered_for_signing()
    {
        using var encryption = TestAssets.Certificate("Encrypt Only", X509KeyUsageFlags.KeyEncipherment);
        Assert.False(SystemCertificateStore.CanSign(encryption));
        Assert.True(SystemCertificateStore.CanSign(_certificate));
    }

    [Fact]
    public void Der_padding_is_trimmed()
    {
        byte[] der = [0x30, 0x03, 0x02, 0x01, 0x05, 0x00, 0x00, 0x00];
        Assert.Equal([0x30, 0x03, 0x02, 0x01, 0x05], SignatureVerifier.TrimDer(der));
        byte[] longForm = [0x30, 0x81, 0x01, 0x05, 0x00];
        Assert.Equal([0x30, 0x81, 0x01, 0x05], SignatureVerifier.TrimDer(longForm));
    }

    private static int IndexOf(byte[] haystack, string text)
    {
        var needle = Encoding.ASCII.GetBytes(text);
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        throw new InvalidOperationException($"\"{text}\" isn't in the file.");
    }
}
