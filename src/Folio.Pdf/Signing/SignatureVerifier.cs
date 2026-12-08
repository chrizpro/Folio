using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Folio.Documents;
using Folio.Signing;

namespace Folio.Pdf.Signing;

/// <summary>Checks one PDF signature: the CMS signature over its byte ranges, coverage, and certificate trust.</summary>
internal static class SignatureVerifier
{
    /// <param name="file">The whole file.</param>
    /// <param name="byteRange">Pairs of (offset, length) the signature covers.</param>
    /// <param name="contents">The DER-encoded CMS signature (trailing zero padding is fine).</param>
    public static SignatureInfo Verify(int index, ReadOnlySpan<byte> file, IReadOnlyList<int> byteRange, byte[] contents,
        string subFilter, string reason, string pdfTime)
    {
        string Time(DateTimeOffset? cmsTime) => cmsTime is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : pdfTime;

        if (contents.Length == 0)
            return new SignatureInfo(index, "Unknown signer", "", pdfTime, reason, SignatureStatus.Unknown, "The signature is empty.");
        if (!subFilter.StartsWith("adbe.pkcs7.detached", StringComparison.OrdinalIgnoreCase) &&
            !subFilter.StartsWith("ETSI.CAdES.detached", StringComparison.OrdinalIgnoreCase))
            return new SignatureInfo(index, "Unknown signer", "", pdfTime, reason, SignatureStatus.Unknown,
                $"Folio can't check {(subFilter.Length == 0 ? "this kind of" : subFilter)} signature.");

        if (!TryCollect(file, byteRange, out var signedBytes, out var coversWholeFile))
            return new SignatureInfo(index, "Unknown signer", "", pdfTime, reason, SignatureStatus.Invalid,
                "The signature's byte range doesn't fit the file.");

        var cms = new SignedCms(new ContentInfo(signedBytes), detached: true);
        try
        {
            cms.Decode(TrimDer(contents));
        }
        catch (CryptographicException e)
        {
            return new SignatureInfo(index, "Unknown signer", "", pdfTime, reason, SignatureStatus.Invalid,
                $"The signature data is damaged: {e.Message}");
        }

        var signerInfo = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0] : null;
        var certificate = signerInfo?.Certificate;
        var signer = certificate is null ? "Unknown signer" : CertificateNames.CommonName(certificate);
        var issuer = certificate is null ? "" : CertificateNames.IssuerName(certificate);
        var signedAt = Time(SigningTime(signerInfo));

        try
        {
            cms.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException e)
        {
            return new SignatureInfo(index, signer, issuer, signedAt, reason, SignatureStatus.Invalid,
                $"The document was changed after signing, or the signature is broken. ({e.Message})");
        }

        if (!coversWholeFile)
            return new SignatureInfo(index, signer, issuer, signedAt, reason, SignatureStatus.Modified,
                "The signed version is intact, but the document has been changed since it was signed.");

        var trustProblem = "";
        if (certificate is not null && IsTrusted(certificate, cms.Certificates, out trustProblem))
            return new SignatureInfo(index, signer, issuer, signedAt, reason, SignatureStatus.Valid,
                "Signed and unchanged since. The signer's certificate is trusted on this computer.");

        return new SignatureInfo(index, signer, issuer, signedAt, reason, SignatureStatus.ValidUntrusted,
            "Unchanged since it was signed, but the signer's certificate isn't trusted on this computer" +
            (trustProblem is { Length: > 0 } ? $" ({trustProblem})." : ".") +
            " For CAC signatures, install the DoD root certificates (InstallRoot) to trust them.");
    }

    private static bool TryCollect(ReadOnlySpan<byte> file, IReadOnlyList<int> range, out byte[] bytes, out bool coversWholeFile)
    {
        bytes = [];
        coversWholeFile = false;
        if (range.Count < 2 || range.Count % 2 != 0) return false;
        long total = 0;
        long end = 0;
        for (var i = 0; i < range.Count; i += 2)
        {
            var start = range[i];
            var length = range[i + 1];
            if (start < 0 || length < 0 || (long)start + length > file.Length) return false;
            total += length;
            end = Math.Max(end, (long)start + length);
        }
        var buffer = new byte[total];
        var offset = 0;
        for (var i = 0; i < range.Count; i += 2)
        {
            file.Slice(range[i], range[i + 1]).CopyTo(buffer.AsSpan(offset));
            offset += range[i + 1];
        }
        bytes = buffer;
        // A later incremental save appends bytes past the signed range (allow a little trailing whitespace).
        coversWholeFile = end >= file.Length - 4;
        return true;
    }

    /// <summary>Cuts the zero padding after the outer DER SEQUENCE.</summary>
    internal static byte[] TrimDer(byte[] data)
    {
        if (data.Length < 2 || data[0] != 0x30) return data;
        int length;
        int header;
        if (data[1] < 0x80)
        {
            length = data[1];
            header = 2;
        }
        else
        {
            var count = data[1] & 0x7F;
            if (count is 0 or > 4 || data.Length < 2 + count) return data;
            length = 0;
            for (var i = 0; i < count; i++) length = (length << 8) | data[2 + i];
            header = 2 + count;
        }
        var total = header + length;
        return total > 0 && total < data.Length ? data[..total] : data;
    }

    private static DateTimeOffset? SigningTime(SignerInfo? signerInfo)
    {
        if (signerInfo is null) return null;
        foreach (var attribute in signerInfo.SignedAttributes)
            foreach (var value in attribute.Values)
                if (value is Pkcs9SigningTime time) return new DateTimeOffset(DateTime.SpecifyKind(time.SigningTime, DateTimeKind.Utc));
        return null;
    }

    private static bool IsTrusted(X509Certificate2 certificate, X509Certificate2Collection extra, out string problem)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        // A certificate that has since expired still made a good signature while it was valid.
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        try
        {
            if (chain.Build(certificate))
            {
                problem = "";
                return true;
            }
            problem = string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation.Trim()).Where(s => s.Length > 0).Distinct());
            return false;
        }
        catch (CryptographicException e)
        {
            problem = e.Message;
            return false;
        }
    }
}
