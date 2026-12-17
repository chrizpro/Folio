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

    /// <summary>Writes notes into PDFs as standard annotations.</summary>
    public Documents.INoteWriter Notes { get; init; } = new Pdf.Pdfium.PdfiumNoteWriter();

    /// <summary>Finds and adds empty signature fields.</summary>
    public ISignatureFields SignatureFields { get; init; } = new PdfSharpSignatureFields();

#pragma warning disable CA1416 // CreateForPlatform checks the OS itself and falls back off Windows.
    /// <summary>Prints documents through the system's printers.</summary>
    public Printing.IPrintService Printer { get; init; } = WindowsPrintService.CreateForPlatform();

    public static FolioServices CreateDefault() => new(
        new PdfiumEngine(), new PdfSharpWriter(), new PdfSharpComposer(), new PdfSharpSigner(), new SystemCertificateStore(),
        new CodexCliAssistant(), SapiSpeechEngine.CreateForPlatform());
#pragma warning restore CA1416
}
