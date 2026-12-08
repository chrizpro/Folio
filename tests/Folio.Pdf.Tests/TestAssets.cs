using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Folio.Documents;

namespace Folio.PdfTests;

/// <summary>Pictures, certificates and pixel checks for the creation and signing tests.</summary>
public static class TestAssets
{
    /// <summary>Writes a solid-colour RGB PNG of the given pixel size.</summary>
    public static string Png(string path, int width, int height, byte r = 200, byte g = 40, byte b = 40)
    {
        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 2; // RGB
        Chunk(file, "IHDR", header);

        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + width * 3];
            for (var x = 0; x < width; x++)
            {
                row[1 + x * 3] = r;
                row[2 + x * 3] = g;
                row[3 + x * 3] = b;
            }
            for (var y = 0; y < height; y++) z.Write(row);
        }
        Chunk(file, "IDAT", raw.ToArray());
        Chunk(file, "IEND", []);
        return path;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        s.Write(length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = Crc32([.. typeBytes, .. data]);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        s.Write(crcBytes);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>A self-signed RSA certificate with a private key, like a software signing ID.</summary>
    public static X509Certificate2 Certificate(string name = "Folio Test Signer",
        X509KeyUsageFlags usage = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}, O=Folio Tests", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        using var created = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
        // Round-trip through PKCS #12 so the key behaves like one loaded from a .pfx.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12, "pw"), "pw", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
    }

    /// <summary>
    /// Renders a page at 1 pixel per point and returns the box (in displayed points) of pixels matching
    /// <paramref name="isInk"/>, or null when there are none.
    /// </summary>
    public static PageRect? InkBounds(IPdfDocument doc, int page, Func<byte, byte, byte, bool> isInk)
    {
        var size = doc.GetPageSize(page);
        var w = (int)Math.Round(size.Width);
        var h = (int)Math.Round(size.Height);
        var rendered = doc.Render(page, w, h);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * rendered.Stride + x * 4;
                if (!isInk(rendered.Pixels[i + 2], rendered.Pixels[i + 1], rendered.Pixels[i])) continue;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }
        return maxX < 0 ? null : new PageRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    public static bool Dark(byte r, byte g, byte b) => r < 160 && g < 160 && b < 160;
    public static bool NotWhite(byte r, byte g, byte b) => r < 248 || g < 248 || b < 248;

    /// <summary>The signature's teal accent bar.</summary>
    public static bool Teal(byte r, byte g, byte b) => r < 80 && g > 100 && b > 120 && g < 180;
}

