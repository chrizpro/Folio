using Folio.Assistant;
using Folio.Creation;
using Folio.Documents;
using Folio.Organize;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Signing;
using Folio.Pdf.Writing;
using Folio.Signing;

namespace Folio.Services;

/// <summary>The engines behind the window: reading, writing, composing and signing PDFs, finding certificates, and the AI assistant.</summary>
public sealed record FolioServices(
    IPdfEngine Engine,
    IPdfWriter Writer,
    IPdfComposer Composer,
    IPdfSigner Signer,
    ICertificateStore Certificates,
    IAssistantBackend Assistant,
    Speech.ISpeechEngine Speech)
{
    /// <summary>Where preferences are kept; null keeps them in memory only (tests).</summary>
    public Settings.SettingsStore? Settings { get; init; }

    public static FolioServices CreateDefault() => new(
        new PdfiumEngine(), new PdfSharpWriter(), new PdfSharpComposer(), new PdfSharpSigner(), new SystemCertificateStore(),
        new CodexCliAssistant(), SapiSpeechEngine.CreateForPlatform());
}
