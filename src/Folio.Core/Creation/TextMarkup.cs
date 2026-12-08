using System.Text;
using System.Text.RegularExpressions;

namespace Folio.Creation;

public enum MarkupKind
{
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    Bullet,
    Numbered,
    Quote,
    Code,
    Rule,

    /// <summary>A blank line: a paragraph break.</summary>
    Spacer,
}

/// <summary>One block of text to lay out. <see cref="Marker"/> is the list bullet or number ("•", "3.").</summary>
public sealed record MarkupBlock(MarkupKind Kind, string Text, string Marker = "");

/// <summary>Splits text into blocks: plain text line by line, or a practical subset of Markdown.</summary>
public static partial class TextMarkup
{
    public static IReadOnlyList<MarkupBlock> Parse(string text, TextFormat format)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return format == TextFormat.Markdown ? ParseMarkdown(lines) : ParsePlain(lines);
    }

    private static List<MarkupBlock> ParsePlain(string[] lines)
    {
        var blocks = new List<MarkupBlock>();
        foreach (var raw in lines)
        {
            var line = raw.Replace("\t", "    ").TrimEnd();
            Add(blocks, line.Length == 0 ? new MarkupBlock(MarkupKind.Spacer, "") : new MarkupBlock(MarkupKind.Paragraph, line));
        }
        return Trim(blocks);
    }

    private static List<MarkupBlock> ParseMarkdown(string[] lines)
    {
        var blocks = new List<MarkupBlock>();
        var paragraph = new StringBuilder();
        var inCode = false;

        void Flush()
        {
            if (paragraph.Length == 0) return;
            Add(blocks, new MarkupBlock(MarkupKind.Paragraph, Inline(paragraph.ToString())));
            paragraph.Clear();
        }

        foreach (var raw in lines)
        {
            var line = raw.Replace("\t", "    ").TrimEnd();
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                blocks.Add(new MarkupBlock(MarkupKind.Code, line));
                continue;
            }
            if (trimmed.Length == 0)
            {
                Flush();
                Add(blocks, new MarkupBlock(MarkupKind.Spacer, ""));
                continue;
            }
            if (RuleLine().IsMatch(trimmed))
            {
                Flush();
                blocks.Add(new MarkupBlock(MarkupKind.Rule, ""));
                continue;
            }
            if (Heading().Match(trimmed) is { Success: true } h)
            {
                Flush();
                var kind = h.Groups[1].Length switch { 1 => MarkupKind.Heading1, 2 => MarkupKind.Heading2, _ => MarkupKind.Heading3 };
                blocks.Add(new MarkupBlock(kind, Inline(h.Groups[2].Value.TrimEnd('#', ' '))));
                continue;
            }
            if (Bullet().Match(trimmed) is { Success: true } b)
            {
                Flush();
                blocks.Add(new MarkupBlock(MarkupKind.Bullet, Inline(b.Groups[1].Value), "•"));
                continue;
            }
            if (Numbered().Match(trimmed) is { Success: true } n)
            {
                Flush();
                blocks.Add(new MarkupBlock(MarkupKind.Numbered, Inline(n.Groups[2].Value), $"{n.Groups[1].Value}."));
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                Flush();
                blocks.Add(new MarkupBlock(MarkupKind.Quote, Inline(trimmed.TrimStart('>', ' '))));
                continue;
            }
            if (line.StartsWith("    ", StringComparison.Ordinal) && paragraph.Length == 0)
            {
                blocks.Add(new MarkupBlock(MarkupKind.Code, line[4..]));
                continue;
            }

            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }
        Flush();
        return Trim(blocks);
    }

    /// <summary>Drops inline Markdown punctuation the layout doesn't style: emphasis, code ticks, link targets.</summary>
    internal static string Inline(string text)
    {
        text = Link().Replace(text, "$1");
        text = Emphasis().Replace(text, "$2");
        return text.Replace("`", "");
    }

    /// <summary>Adds a block, merging runs of blank lines into one spacer.</summary>
    private static void Add(List<MarkupBlock> blocks, MarkupBlock block)
    {
        if (block.Kind == MarkupKind.Spacer && (blocks.Count == 0 || blocks[^1].Kind == MarkupKind.Spacer)) return;
        blocks.Add(block);
    }

    private static List<MarkupBlock> Trim(List<MarkupBlock> blocks)
    {
        while (blocks.Count > 0 && blocks[^1].Kind == MarkupKind.Spacer) blocks.RemoveAt(blocks.Count - 1);
        return blocks;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^[-*+]\s+(.*)$")] private static partial Regex Bullet();
    [GeneratedRegex(@"^(\d{1,4})[.)]\s+(.*)$")] private static partial Regex Numbered();
    [GeneratedRegex(@"^([-*_])(\s*\1){2,}$")] private static partial Regex RuleLine();
    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();
    [GeneratedRegex(@"(?<![\w*])(\*\*|__|\*|_)(?=\S)(.+?)(?<=\S)\1(?![\w*])")] private static partial Regex Emphasis();
}
