using System.Security.Cryptography.X509Certificates;
using Folio.Documents;
using Folio.Organize;

namespace Folio.Signing;

/// <summary>Where a visible signature goes: a page (in the output's page order) and a box on it.</summary>
/// <param name="Rect">The box in points, origin top-left of the page as displayed (rotation applied).</param>
public sealed record SignaturePlacement(int PageIndex, PageRect Rect);

/// <summary>Everything needed to sign a document.</summary>
/// <param name="Placement">Where to draw the signature, or null for an invisible signature.</param>
/// <param name="Info">Document properties to write, or null to keep the source's.</param>
/// <param name="FieldName">An empty signature field this signature fills: it's replaced by the signature, in its place.</param>
public sealed record SignatureRequest(
    X509Certificate2 Certificate,
    string Reason = "",
    string Location = "",
    string ContactInfo = "",
    SignaturePlacement? Placement = null,
    DocumentInfo? Info = null,
    string? FieldName = null);

/// <summary>An unsigned signature field: a "sign here" box someone can sign later, in Folio, Acrobat or another reader.</summary>
/// <param name="PageIndex">The page (in the document's own order).</param>
/// <param name="Rect">The box in points, origin top-left of the page as displayed (rotation applied).</param>
/// <param name="Label">Who should sign, or what the signature is for (shown under the line); may be empty.</param>
public sealed record SignatureField(string Name, int PageIndex, PageRect Rect, string Label = "");

/// <summary>Finds and adds empty signature fields.</summary>
public interface ISignatureFields
{
    /// <summary>The document's signature fields that haven't been signed yet.</summary>
    IReadOnlyList<SignatureField> FindEmpty(string path);

    /// <summary>
    /// Writes <paramref name="pages"/> of <paramref name="source"/> to <paramref name="output"/> with an empty signature
    /// field added (its page index counts in <paramref name="pages"/>' order).
    /// </summary>
    /// <exception cref="PdfWriteException">The file couldn't be written.</exception>
    void Add(string source, IReadOnlyList<PlannedPage> pages, string output, SignatureField field, DocumentInfo? info);
}

/// <summary>Writes a digitally signed copy of a document.</summary>
public interface IPdfSigner
{
    /// <summary>
    /// Writes <paramref name="pages"/> of <paramref name="source"/> to <paramref name="output"/> and signs the result
    /// with the request's certificate. With a smart card (CAC/PIV) the operating system asks for the PIN.
    /// </summary>
    /// <exception cref="PdfWriteException">The file couldn't be written or the signing was cancelled or refused.</exception>
    void Sign(string source, IReadOnlyList<PlannedPage> pages, string output, SignatureRequest request);
}

/// <summary>A certificate the user can sign with.</summary>
/// <param name="IsSmartCard">Its private key lives on a smart card (CAC, PIV) or other hardware token.</param>
public sealed record SigningCertificate(
    X509Certificate2 Certificate,
    string Name,
    string Issuer,
    DateTimeOffset NotAfter,
    bool IsSmartCard)
{
    public string Kind => IsSmartCard ? "Smart card" : "Software";
    public string Summary => $"{Issuer} · expires {NotAfter:yyyy-MM-dd}";
    public override string ToString() => Name;
}

/// <summary>Finds signing certificates: the user's personal store (where Windows puts CAC certificates) or a file.</summary>
public interface ICertificateStore
{
    /// <summary>Current certificates with a private key that are allowed to make digital signatures.</summary>
    IReadOnlyList<SigningCertificate> FindSigningCertificates();

    /// <summary>Loads a certificate and its private key from a .pfx / .p12 file.</summary>
    /// <exception cref="PdfWriteException">The file can't be read, the password is wrong, or it has no private key.</exception>
    SigningCertificate LoadFromFile(string path, string password);
}

public static class CertificateNames
{
    /// <summary>The certificate's common name (for a CAC: LAST.FIRST.MIDDLE.EDIPI), else its whole subject.</summary>
    public static string CommonName(X509Certificate2 certificate) => NameOf(certificate, forIssuer: false);

    public static string IssuerName(X509Certificate2 certificate) => NameOf(certificate, forIssuer: true);

    private static string NameOf(X509Certificate2 certificate, bool forIssuer)
    {
        var name = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return forIssuer ? certificate.Issuer : certificate.Subject;
    }
}
