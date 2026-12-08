using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Folio.Organize;
using Folio.Signing;

namespace Folio.Pdf.Signing;

/// <summary>
/// Reads signing certificates from the current user's personal store. On Windows, inserting a CAC or PIV card
/// propagates its certificates there (Smart Card service or ActivClient), each pointing at a key on the card.
/// </summary>
public sealed class SystemCertificateStore : ICertificateStore
{
    public IReadOnlyList<SigningCertificate> FindSigningCertificates()
    {
        var now = DateTime.Now;
        var found = new List<SigningCertificate>();
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        try
        {
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        }
        catch (CryptographicException)
        {
            return found;
        }

        foreach (var certificate in store.Certificates)
        {
            if (!certificate.HasPrivateKey || certificate.NotBefore > now || certificate.NotAfter < now || !CanSign(certificate))
            {
                certificate.Dispose();
                continue;
            }
            found.Add(Describe(certificate));
        }
        // Smart card first (that's usually the one wanted), then the longest-lived.
        return found.OrderByDescending(c => c.IsSmartCard).ThenByDescending(c => c.NotAfter).ToList();
    }

    public SigningCertificate LoadFromFile(string path, string password)
    {
        X509Certificate2Collection collection;
        try
        {
            collection = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException e)
        {
            throw new PdfWriteException($"Couldn't open \"{Path.GetFileName(path)}\". Check the password. ({e.Message})", e);
        }
        catch (IOException e)
        {
            throw new PdfWriteException($"Couldn't read \"{Path.GetFileName(path)}\": {e.Message}", e);
        }

        var withKey = collection.FirstOrDefault(c => c.HasPrivateKey && CanSign(c)) ?? collection.FirstOrDefault(c => c.HasPrivateKey);
        if (withKey is null) throw new PdfWriteException($"\"{Path.GetFileName(path)}\" doesn't contain a private key to sign with.");
        foreach (var other in collection)
            if (!ReferenceEquals(other, withKey)) other.Dispose();
        return Describe(withKey);
    }

    public static SigningCertificate Describe(X509Certificate2 certificate) => new(
        certificate,
        CertificateNames.CommonName(certificate),
        CertificateNames.IssuerName(certificate),
        new DateTimeOffset(certificate.NotAfter),
        IsOnSmartCard(certificate));

    /// <summary>Allowed to sign documents: digital signature or non-repudiation usage, or no usage restriction.</summary>
    internal static bool CanSign(X509Certificate2 certificate)
    {
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
        if (usage is not null &&
            (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0)
            return false;

        var extended = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (extended is null || extended.EnhancedKeyUsages.Count == 0) return true;
        // Exclude certificates restricted to unrelated purposes, such as TLS server or code signing only.
        string[] documentUses =
        [
            "1.3.6.1.5.5.7.3.4",      // Secure email (CAC email signing)
            "1.3.6.1.5.5.7.3.2",      // Client authentication (CAC identity)
            "1.3.6.1.4.1.311.10.3.12", // Document signing (Microsoft)
            "1.3.6.1.5.5.7.3.36",     // Document signing (RFC 9336)
            "1.2.840.113583.1.1.5",   // Adobe Authentic Documents Trust
            "1.3.6.1.4.1.311.20.2.2", // Smart card logon
            "2.5.29.37.0",            // Any purpose
        ];
        return extended.EnhancedKeyUsages.Cast<Oid>().Any(o => documentUses.Contains(o.Value));
    }

    /// <summary>
    /// Whether the key is on a smart card, read from the certificate's key provider name without touching the
    /// key itself (which could prompt for the card or the PIN).
    /// </summary>
    internal static bool IsOnSmartCard(X509Certificate2 certificate)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var provider = KeyProviderName(certificate);
        if (provider is null) return false;
        string[] hardware = ["Smart Card", "SmartCard", "ActivClient", "IDPrime", "Gemalto", "eToken", "YubiKey", "PIV", "Base Smart"];
        return hardware.Any(h => provider.Contains(h, StringComparison.OrdinalIgnoreCase));
    }

    private static string? KeyProviderName(X509Certificate2 certificate)
    {
        const uint keyProvInfoPropId = 2; // CERT_KEY_PROV_INFO_PROP_ID
        uint size = 0;
        if (!CertGetCertificateContextProperty(certificate.Handle, keyProvInfoPropId, IntPtr.Zero, ref size) || size == 0)
            return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!CertGetCertificateContextProperty(certificate.Handle, keyProvInfoPropId, buffer, ref size)) return null;
            // CRYPT_KEY_PROV_INFO { LPWSTR pwszContainerName; LPWSTR pwszProvName; ... }
            var namePointer = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return namePointer == IntPtr.Zero ? null : Marshal.PtrToStringUni(namePointer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertGetCertificateContextProperty(IntPtr context, uint propId, IntPtr data, ref uint size);
}
