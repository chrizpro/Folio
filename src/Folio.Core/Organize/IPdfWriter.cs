namespace Folio.Organize;

/// <summary>Writes new PDF files from existing ones. Every method writes its output atomically.</summary>
public interface IPdfWriter
{
    /// <summary>Writes <paramref name="pages"/> of <paramref name="source"/>, in that order, to <paramref name="output"/>.</summary>
    /// <remarks><paramref name="output"/> may be <paramref name="source"/> itself.</remarks>
    /// <param name="info">Document properties to write; null keeps the source's.</param>
    void Write(string source, IReadOnlyList<PlannedPage> pages, string output, Documents.DocumentInfo? info = null);

    /// <summary>Appends every page of each source, in order, into one file.</summary>
    void Merge(IReadOnlyList<string> sources, string output);

    /// <summary>Writes one file per range into <paramref name="outputDirectory"/>; returns their paths.</summary>
    IReadOnlyList<string> Split(string source, IReadOnlyList<PageRange> ranges, string outputDirectory);
}

/// <summary>A source file could not be read or the output could not be written.</summary>
public sealed class PdfWriteException(string message, Exception? inner = null) : Exception(message, inner);
