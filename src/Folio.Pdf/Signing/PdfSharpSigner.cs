using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Fonts;
using Folio.Pdf.Writing;
using Folio.Signing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.Signatures;

namespace Folio.Pdf.Signing;

/// <summary>
/// Signs PDFs with PDFsharp's signature support and a CMS (PKCS #7) signer built on .NET's
/// <see cref="SignedCms"/>, which uses the certificate's own key provider. For a CAC or PIV card that is the
/// smart card's key storage provider, so Windows shows its own PIN prompt and the key never leaves the card.
/// </summary>
public sealed class PdfSharpSigner : IPdfSigner
{
    public void Sign(string source, IReadOnlyList<PlannedPage> pages, string output, SignatureRequest request)
    {
        if (!request.Certificate.HasPrivateKey)
            throw new PdfWriteException("This certificate has no private key on this computer, so it can't sign.");
        SystemFontResolver.EnsureInstalled();

        using var input = PdfFiles.OpenForImport(source);
        using var document = PdfSharpWriter.Build(input, Path.GetFileName(source), pages, request.Info);
        var signer = new CmsDigitalSigner(request.Certificate);
        var signedAt = DateTimeOffset.Now;
        var pageIndex = 0;
        var rectangle = new XRect(0, 0, 0, 0);
        IAnnotationAppearanceHandler? appearance = null;
        if (request.FieldName is { Length: > 0 } fieldName)
        {
            // Signing into an empty field: the signature takes its place (PDFsharp always adds a new field).
            var box = PdfSharpSignatureFields.RemoveField(document, fieldName, out var fieldPage)
                      ?? throw new PdfWriteException($"The signature field \"{fieldName}\" isn't in the document any more.");
            request = request with { Placement = new SignaturePlacement(fieldPage, box) };
        }
        if (request.Placement is { } placement)
        {
            if (placement.PageIndex < 0 || placement.PageIndex >= document.PageCount)
                throw new PdfWriteException($"Page {placement.PageIndex + 1} isn't in the document.");
            var page = document.Pages[placement.PageIndex];
            pageIndex = placement.PageIndex;
            rectangle = FieldRectangle(page, placement.Rect);
            appearance = new SignatureAppearance(
                CertificateNames.CommonName(request.Certificate), signedAt, request.Reason, request.Location,
                PdfFiles.Normalize(page.Rotate));
        }

        var options = new DigitalSignatureOptions
        {
            Reason = request.Reason,
            Location = request.Location,
            ContactInfo = request.ContactInfo,
            AppName = "Folio",
            PageIndex = pageIndex,
            Rectangle = rectangle,
            AppearanceHandler = appearance,
        };

        DigitalSignatureHandler.ForDocument(document, signer, options);
        try
        {
            PdfFiles.Save(document, output);
        }
        catch (PdfWriteException e) when (e.InnerException is CryptographicException crypto)
        {
            throw new PdfWriteException(Explain(crypto), crypto);
        }
    }

    /// <summary>
    /// Converts a box on the displayed page (points, top-left origin, rotation applied) into the signature field's
    /// rectangle: PDF user space of the unturned page, origin bottom-left.
    /// </summary>
    internal static XRect FieldRectangle(PdfPage page, PageRect displayed)
    {
        var rotate = PdfFiles.Normalize(page.Rotate);
        var display = PdfFiles.DisplaySize(page);
        var unturned = displayed.Unrotated(new PageSize(display.Width, display.Height), rotate / 90);
        var box = page.MediaBox;
        var left = Math.Min(box.X1, box.X2);
        var top = Math.Max(box.Y1, box.Y2);
        return new XRect(left + unturned.X, top - unturned.Y - unturned.Height, unturned.Width, unturned.Height);
    }

    private static string Explain(CryptographicException e)
    {
        var message = e.Message;
        if (message.Contains("cancel", StringComparison.OrdinalIgnoreCase))
            return "Signing was cancelled.";
        if (message.Contains("PIN", StringComparison.OrdinalIgnoreCase) || message.Contains("password", StringComparison.OrdinalIgnoreCase))
            return $"The card refused the PIN: {message}";
        if (message.Contains("smart card", StringComparison.OrdinalIgnoreCase) || message.Contains("keyset", StringComparison.OrdinalIgnoreCase))
            return $"Couldn't use the card. Check that your CAC is inserted and try again. ({message})";
        return $"Signing failed: {message}";
    }
}

/// <summary>Produces a detached CMS signature over the bytes PDFsharp hands it.</summary>
internal sealed class CmsDigitalSigner : IDigitalSigner
{
    private readonly X509Certificate2 _certificate;
    private readonly X509Certificate2Collection _chain;

    public CmsDigitalSigner(X509Certificate2 certificate)
    {
        _certificate = certificate;
        _chain = BuildChain(certificate);
        CertificateName = CertificateNames.CommonName(certificate);
    }

    public string CertificateName { get; }

    /// <summary>A generous upper bound: the certificates embedded plus room for the signature and attributes.</summary>
    public Task<int> GetSignatureSizeAsync()
    {
        var certificates = _certificate.RawData.Length + _chain.Sum(c => c.RawData.Length);
        return Task.FromResult(certificates + 8192);
    }

    public Task<byte[]> GetSignatureAsync(Stream stream)
    {
        // PDFsharp's ranged stream can't seek but must be rewound; read it by hand rather than with CopyTo.
        stream.Position = 0;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0) buffer.Write(chunk, 0, read);
        var content = new ContentInfo(buffer.ToArray());
        var cms = new SignedCms(content, detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, _certificate)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), // SHA-256
            IncludeOption = X509IncludeOption.EndCertOnly,
        };
        signer.Certificates.AddRange(_chain);
        signer.SignedAttributes.Add(new Pkcs9SigningTime(DateTime.UtcNow));
        // silent: false lets the key provider show its UI: the smart card PIN prompt.
        cms.ComputeSignature(signer, silent: false);
        return Task.FromResult(cms.Encode());
    }

    /// <summary>The intermediate certificates (not the signer's, not the root), so verifiers can build the chain.</summary>
    private static X509Certificate2Collection BuildChain(X509Certificate2 certificate)
    {
        var result = new X509Certificate2Collection();
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllFlags;
        try
        {
            chain.Build(certificate);
        }
        catch (CryptographicException)
        {
            return result;
        }
        foreach (var element in chain.ChainElements)
        {
            var c = element.Certificate;
            if (c.Thumbprint == certificate.Thumbprint || c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData)) continue;
            result.Add(c);
        }
        return result;
    }
}

/// <summary>Draws the visible signature: the signer's name, "Digitally signed", the date and the reason.</summary>
internal sealed class SignatureAppearance(string name, DateTimeOffset signedAt, string reason, string location, int pageRotation)
    : IAnnotationAppearanceHandler
{
    private static readonly XColor Accent = XColor.FromArgb(255, 18, 132, 150);
    private static readonly XColor Ink = XColor.FromArgb(255, 30, 32, 36);
    private static readonly XColor Muted = XColor.FromArgb(255, 90, 96, 104);

    public void DrawAppearance(XGraphics gfx, XRect rect)
    {
        // PDFsharp passes the field's place on the page, but draws into a form whose origin is the field's corner.
        var size = new XSize(rect.Width, rect.Height);
        // The field is drawn on the unturned page; turn the drawing so it reads upright on screen.
        if (pageRotation != 0)
        {
            gfx.MultiplyTransform(PdfFiles.DisplayToUnturned(size, pageRotation));
            if (pageRotation % 180 != 0) size = new XSize(size.Height, size.Width);
        }
        rect = new XRect(0, 0, size.Width, size.Height);

        var bar = Math.Max(2, Math.Min(4, size.Width * 0.015));
        gfx.DrawRectangle(new XSolidBrush(Accent), rect.X, rect.Y, bar, size.Height);

        var pad = Math.Min(8, size.Height * 0.08);
        var x = rect.X + bar + pad;
        var width = size.Width - bar - 2 * pad;
        if (width <= 4) return;

        var details = new List<string> { $"Digitally signed {signedAt:yyyy-MM-dd HH:mm zzz}" };
        if (!string.IsNullOrWhiteSpace(reason)) details.Add($"Reason: {reason}");
        if (!string.IsNullOrWhiteSpace(location)) details.Add($"Location: {location}");

        // Name takes about 40% of the height; details share the rest. Shrink to fit the width.
        var nameSize = FitSize(gfx, name, XFontStyleEx.Bold, width, size.Height * 0.36);
        var detailSize = Math.Min(nameSize * 0.62, (size.Height - 2 * pad - nameSize * 1.2) / Math.Max(1, details.Count) / 1.2);
        detailSize = details.Max(d => FitSize(gfx, d, XFontStyleEx.Regular, width, detailSize));
        detailSize = details.Min(d => FitSize(gfx, d, XFontStyleEx.Regular, width, detailSize));

        var y = rect.Y + pad;
        var nameFont = new XFont(SystemFontResolver.Sans, nameSize, XFontStyleEx.Bold);
        gfx.DrawString(name, nameFont, new XSolidBrush(Ink), new XRect(x, y, width, nameSize * 1.2), XStringFormats.TopLeft);
        y += nameSize * 1.25;
        if (detailSize < 3) return;
        var detailFont = new XFont(SystemFontResolver.Sans, detailSize);
        foreach (var line in details)
        {
            if (y + detailSize * 1.2 > rect.Y + size.Height) break;
            gfx.DrawString(line, detailFont, new XSolidBrush(Muted), new XRect(x, y, width, detailSize * 1.2), XStringFormats.TopLeft);
            y += detailSize * 1.2;
        }
    }

    private static double FitSize(XGraphics gfx, string text, XFontStyleEx style, double width, double maxSize)
    {
        if (maxSize <= 1 || text.Length == 0) return Math.Max(1, maxSize);
        var probe = new XFont(SystemFontResolver.Sans, 10, style);
        var measured = gfx.MeasureString(text, probe).Width;
        return measured <= 0 ? maxSize : Math.Min(maxSize, 10 * width / measured);
    }
}
