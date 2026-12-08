using Folio.Documents;
using Folio.Organize;
using PdfSharp.Pdf;

namespace Folio.Pdf.Writing;

/// <summary>Builds new PDFs from pages of existing ones with PDFsharp.</summary>
/// <remarks>
/// Pages are imported whole (content, resources and annotations). The source's outline is not carried over yet.
/// </remarks>
public sealed class PdfSharpWriter : IPdfWriter
{
    public void Write(string source, IReadOnlyList<PlannedPage> pages, string output, DocumentInfo? info = null)
    {
        if (pages.Count == 0) throw new PdfWriteException("There are no pages to write.");
        using var input = PdfFiles.OpenForImport(source);
        using var result = Build(input, Path.GetFileName(source), pages, info);
        PdfFiles.Save(result, output);
    }

    /// <summary>Builds (without saving) a document of <paramref name="pages"/> of <paramref name="input"/>.</summary>
    /// <remarks>Keep <paramref name="input"/> open until the result is saved.</remarks>
    internal static PdfDocument Build(PdfDocument input, string sourceName, IReadOnlyList<PlannedPage> pages, DocumentInfo? info)
    {
        if (pages.Count == 0) throw new PdfWriteException("There are no pages to write.");
        var result = new PdfDocument();
        try
        {
            if (info is not null) PdfFiles.ApplyInfo(info, result);
            else PdfFiles.CopyInfo(input, result);
            foreach (var planned in pages)
                PdfFiles.AddPage(result, input, planned.SourceIndex, planned.QuarterTurns, sourceName);
            PdfFiles.KeepFormFields(result, [input]);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public void Merge(IReadOnlyList<string> sources, string output)
    {
        if (sources.Count == 0) throw new PdfWriteException("Choose at least one file to merge.");
        using var result = new PdfDocument();
        var inputs = new List<PdfDocument>();
        try
        {
            for (var s = 0; s < sources.Count; s++)
            {
                var input = PdfFiles.OpenForImport(sources[s]);
                inputs.Add(input);
                if (s == 0) PdfFiles.CopyInfo(input, result);
                for (var i = 0; i < input.PageCount; i++) result.AddPage(input.Pages[i]);
            }
            PdfFiles.KeepFormFields(result, inputs);
            PdfFiles.Save(result, output);
        }
        finally
        {
            foreach (var input in inputs) input.Dispose();
        }
    }

    public IReadOnlyList<string> Split(string source, IReadOnlyList<PageRange> ranges, string outputDirectory)
    {
        if (ranges.Count == 0) throw new PdfWriteException("Enter at least one page range.");
        Directory.CreateDirectory(outputDirectory);
        var baseName = Path.GetFileNameWithoutExtension(source);
        var written = new List<string>();
        using var input = PdfFiles.OpenForImport(source);
        foreach (var range in ranges)
        {
            if (range.Start < 0 || range.End >= input.PageCount || range.End < range.Start)
                throw new PdfWriteException($"Pages {range} aren't all in \"{Path.GetFileName(source)}\".");
            using var part = new PdfDocument();
            PdfFiles.CopyInfo(input, part);
            for (var i = range.Start; i <= range.End; i++) part.AddPage(input.Pages[i]);
            PdfFiles.KeepFormFields(part, [input]);
            var path = UniquePath(Path.Combine(outputDirectory, $"{baseName} (pages {range}).pdf"));
            PdfFiles.Save(part, path);
            written.Add(path);
        }
        return written;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        for (var n = 2; ; n++)
        {
            var candidate = Path.Combine(dir, $"{name} {n}.pdf");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
