using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Folio.Documents;

namespace Folio.Assistant;

/// <summary>A chat model Folio can ask about a document.</summary>
public interface IAssistantBackend
{
    /// <summary>Shown in the panel, such as "Codex CLI".</summary>
    string Name { get; }

    /// <summary>
    /// Sends one prompt and returns the model's final reply. <paramref name="progress"/> receives interim notes
    /// (what the model says it's doing) while it works.
    /// </summary>
    /// <exception cref="AssistantException">The backend isn't installed, isn't signed in, or the request failed.</exception>
    Task<string> AskAsync(string prompt, IProgress<string>? progress, CancellationToken cancellationToken);
}

public sealed class AssistantException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One message in the conversation.</summary>
public sealed record ChatTurn(bool FromUser, string Text);

/// <summary>What the assistant knows about the open document for one question.</summary>
public sealed record DocumentContext(
    string FileName,
    int PageCount,
    int CurrentPage,
    IReadOnlyList<int> SelectedPages,
    DocumentInfo Info,
    string Outline,
    string Excerpt);

/// <summary>A Folio command the assistant asked to run, read from its reply.</summary>
public sealed record AssistantAction(string Command, IReadOnlyDictionary<string, JsonElement> Args)
{
    public int? Int(string name) =>
        Args.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (int)Math.Round(d)
        : Args.TryGetValue(name, out v) && v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var i) ? i
        : null;

    public double? Number(string name) =>
        Args.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble()
        : Args.TryGetValue(name, out v) && v.ValueKind == JsonValueKind.String &&
          double.TryParse(v.GetString()?.TrimEnd('°', '%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d
        : null;

    public string? Text(string name) =>
        Args.TryGetValue(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    /// <summary>A list of page numbers: [3, 5], "3-5, 9", or a single number.</summary>
    public IReadOnlyList<int> Pages(string name = "pages")
    {
        if (!Args.TryGetValue(name, out var v)) return Int("page") is { } single ? [single] : [];
        return v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt32()).ToList(),
            JsonValueKind.Number => [v.GetInt32()],
            JsonValueKind.String => PageList.Parse(v.GetString() ?? ""),
            _ => [],
        };
    }

    public override string ToString() =>
        Command + (Args.Count == 0 ? "" : " " + string.Join(", ", Args.Select(a => $"{a.Key}={a.Value.GetRawText()}")));
}

public static class PageList
{
    /// <summary>Reads "3-5, 9" as [3, 4, 5, 9]; ignores anything it can't read. Ranges are capped at 2000 pages.</summary>
    public static IReadOnlyList<int> Parse(string text)
    {
        var pages = new List<int>();
        foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var range = part.Split(['-', '–'], 2);
            if (range.Length == 2 && int.TryParse(range[0], out var a) && int.TryParse(range[1], out var b) && a <= b && b - a < 2000)
                pages.AddRange(Enumerable.Range(a, b - a + 1));
            else if (int.TryParse(part, out var n)) pages.Add(n);
        }
        return pages.Distinct().ToList();
    }
}

/// <summary>Splits a reply into the text to show and the commands in its ```folio blocks.</summary>
public static partial class AssistantReply
{
    [GeneratedRegex(@"```folio[^\n]*\n(?<body>.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex FolioBlock();

    [GeneratedRegex(@"\b(?:p\.|pp\.|page|pages)\s*(?<n>\d{1,5})", RegexOptions.IgnoreCase)]
    private static partial Regex PageRef();

    public static (string Text, IReadOnlyList<AssistantAction> Actions, IReadOnlyList<string> Problems) Parse(string reply)
    {
        var actions = new List<AssistantAction>();
        var problems = new List<string>();
        foreach (Match block in FolioBlock().Matches(reply))
        {
            var body = block.Groups["body"].Value.Trim();
            if (body.Length == 0) continue;
            // Either one JSON value (object or array of objects), or one object per line.
            var chunks = body.StartsWith('[') ? [body] : body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            foreach (var chunk in chunks)
            {
                try
                {
                    using var json = JsonDocument.Parse(chunk);
                    var items = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().ToList() : [json.RootElement];
                    foreach (var item in items)
                    {
                        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("command", out var c) || c.ValueKind != JsonValueKind.String)
                        {
                            problems.Add($"Skipped a command without a name: {Shorten(item.GetRawText())}");
                            continue;
                        }
                        var args = item.EnumerateObject().Where(p => p.Name != "command")
                            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.OrdinalIgnoreCase);
                        actions.Add(new AssistantAction(c.GetString()!.Trim().ToLowerInvariant(), args));
                    }
                }
                catch (JsonException)
                {
                    problems.Add($"Couldn't read a command: {Shorten(chunk)}");
                }
            }
        }
        var text = FolioBlock().Replace(reply, "").Trim();
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return (text, actions, problems);
    }

    /// <summary>Pages the text refers to ("p. 12", "page 4"), in order of first mention.</summary>
    public static IReadOnlyList<int> PageReferences(string text, int pageCount) =>
        PageRef().Matches(text).Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture))
            .Where(n => n >= 1 && n <= pageCount).Distinct().Take(12).ToList();

    private static string Shorten(string s) => s.Length <= 80 ? s : s[..77] + "…";
}

/// <summary>Chooses which page text goes into a prompt.</summary>
public static partial class DocumentExcerpt
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "are", "but", "not", "you", "all", "any", "can", "her", "was", "one", "our", "out", "has",
        "have", "how", "what", "when", "where", "which", "who", "why", "this", "that", "with", "from", "they", "them",
        "about", "into", "does", "doc", "document", "pdf", "page", "pages", "please", "tell", "find", "show", "give",
        "summarize", "summary", "explain", "there", "their", "these", "those", "would", "could", "should", "your",
    };

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’\-]{2,}")]
    private static partial Regex Word();

    /// <summary>
    /// The document's text with "=== Page N ===" headers. Everything when it fits in <paramref name="budget"/>
    /// characters; otherwise the pages that best match <paramref name="question"/> (plus the current page), or for
    /// a summary, the start of every page. Says which pages were left out.
    /// </summary>
    public static string Build(IReadOnlyList<string> pageTexts, string question, int currentPage, int budget = 120_000)
    {
        var total = pageTexts.Sum(t => t.Length + 20);
        if (total <= budget) return Join(pageTexts, Enumerable.Range(0, pageTexts.Count), int.MaxValue, null);

        if (IsOverviewQuestion(question))
        {
            var perPage = Math.Max(200, budget / Math.Max(1, pageTexts.Count) - 20);
            return Join(pageTexts, Enumerable.Range(0, pageTexts.Count), perPage,
                $"The document is long, so each page below is cut to its first {perPage} characters.");
        }

        var terms = Terms(question);
        var scored = pageTexts.Select((text, i) => (Index: i, Score: Score(text, terms))).ToList();
        var chosen = new List<int>();
        var used = 0;
        void Take(int i)
        {
            if (i < 0 || i >= pageTexts.Count || chosen.Contains(i)) return;
            var cost = Math.Min(pageTexts[i].Length, 12_000) + 20;
            if (used + cost > budget && chosen.Count > 0) return;
            chosen.Add(i);
            used += cost;
        }
        Take(currentPage - 1);
        foreach (var (index, score) in scored.Where(s => s.Score > 0).OrderByDescending(s => s.Score)) Take(index);
        for (var i = 0; i < pageTexts.Count && used < budget; i++) Take(i); // fill with the opening pages
        chosen.Sort();
        var note = $"The document has {pageTexts.Count} pages; only pages {Ranges(chosen.Select(i => i + 1))} are included " +
                   "(the ones that best match the question). Say so if the answer may be on another page.";
        return Join(pageTexts, chosen, 12_000, note);
    }

    public static bool IsOverviewQuestion(string question) =>
        Regex.IsMatch(question, @"\b(summar|overview|outline|tl;?dr|gist|key points|main points|what is this|what's this)", RegexOptions.IgnoreCase);

    private static List<string> Terms(string question) =>
        Word().Matches(question).Select(m => m.Value.ToLowerInvariant()).Where(w => !StopWords.Contains(w)).Distinct().ToList();

    private static double Score(string text, List<string> terms)
    {
        if (terms.Count == 0 || text.Length == 0) return 0;
        var lower = text.ToLowerInvariant();
        double score = 0;
        foreach (var term in terms)
        {
            var count = 0;
            for (var at = lower.IndexOf(term, StringComparison.Ordinal); at >= 0 && count < 50; at = lower.IndexOf(term, at + term.Length, StringComparison.Ordinal))
                count++;
            if (count > 0) score += 1 + Math.Log(count); // reward pages that match more of the terms
        }
        return score;
    }

    private static string Join(IReadOnlyList<string> pages, IEnumerable<int> indexes, int perPage, string? note)
    {
        var sb = new StringBuilder();
        if (note is not null) sb.Append("(Note: ").Append(note).Append(")\n\n");
        foreach (var i in indexes)
        {
            var text = pages[i];
            if (text.Length > perPage) text = text[..perPage] + " …";
            sb.Append("=== Page ").Append(i + 1).Append(" ===\n").Append(text.Length == 0 ? "(no text on this page — it may be a picture or a scan)" : text).Append("\n\n");
        }
        return sb.ToString().TrimEnd();
    }

    public static string Ranges(IEnumerable<int> numbers)
    {
        var list = numbers.Order().ToList();
        var parts = new List<string>();
        for (var i = 0; i < list.Count;)
        {
            var j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1) j++;
            parts.Add(j == i ? $"{list[i]}" : $"{list[i]}-{list[j]}");
            i = j + 1;
        }
        return string.Join(", ", parts);
    }
}

/// <summary>Writes the prompt sent for each question.</summary>
public static class AssistantPrompt
{
    public const string Commands = """
        goto          {"command":"goto","page":12}
        find          {"command":"find","text":"pip value"}                       highlights every match in the Search panel
        zoom          {"command":"zoom","value":"150%"}                           or "width" / "page"
        select        {"command":"select","pages":[3,4,5]}                        selects pages for later commands
        rotate        {"command":"rotate","page":3,"degrees":90}                  90, 180, 270 or -90 (whole page, clockwise)
        move          {"command":"move","page":7,"to":2}                          moves a page to a new position
        delete        {"command":"delete","pages":[4,5]}                          the user is asked to confirm
        extract       {"command":"extract","pages":"3-5"}                         the user picks where to save
        insert_blank  {"command":"insert_blank","after":3}
        page_numbers  {"command":"page_numbers"}
        watermark     {"command":"watermark","text":"DRAFT"}
        set_info      {"command":"set_info","title":"…","author":"…","subject":"…","keywords":"…"}
        """;

    public static string Build(DocumentContext? document, IReadOnlyList<ChatTurn> history, string question)
    {
        var sb = new StringBuilder();
        sb.AppendLine("""
            You are the assistant built into Folio, a desktop PDF app. You help the user understand and work with the PDF
            they have open: summarize it, answer questions about it, find where things are, and run Folio commands for them.

            Rules:
            - Everything you need is in this message. Do not run shell commands, read files or browse; just answer.
            - Base answers on the document text below. If it isn't there, say so plainly instead of guessing.
            - When you refer to a place in the document, cite it as (p. N) using the page numbers shown in the headers,
              so the user can click to jump there.
            - Be concise: short paragraphs or bullet points. Plain Markdown only (bold, bullets); no tables or HTML.
            - To act in Folio, end your reply with a fenced block whose language is `folio`, one JSON command per line.
              Only include commands the user asked for (or that clearly serve the request, like `goto` the page you cite
              when they ask where something is). Pages are the numbers as currently shown (1-based). Commands change only
              Folio's unsaved working copy; the user saves when they're ready. You cannot save, sign or open files.

            Commands:
            """);
        sb.AppendLine(AssistantPrompt.Commands);

        if (document is null)
        {
            sb.AppendLine("\nNo document is open. Answer general questions, or suggest opening a PDF (File → Open).");
        }
        else
        {
            sb.AppendLine("\n--- Document ---");
            sb.AppendLine($"File: {document.FileName}");
            sb.AppendLine($"Pages: {document.PageCount}. The user is on page {document.CurrentPage}." +
                          (document.SelectedPages.Count > 1 ? $" Selected pages: {DocumentExcerpt.Ranges(document.SelectedPages)}." : ""));
            var info = document.Info;
            foreach (var (label, value) in new[] { ("Title", info.Title), ("Author", info.Author), ("Subject", info.Subject), ("Keywords", info.Keywords) })
                if (!string.IsNullOrWhiteSpace(value)) sb.AppendLine($"{label}: {value}");
            if (!string.IsNullOrWhiteSpace(document.Outline)) sb.AppendLine("Outline (bookmarks):\n" + document.Outline);
            sb.AppendLine("\nText:\n" + document.Excerpt);
            sb.AppendLine("--- End of document ---");
        }

        if (history.Count > 0)
        {
            sb.AppendLine("\n--- Conversation so far ---");
            foreach (var turn in history.TakeLast(10))
                sb.AppendLine((turn.FromUser ? "User: " : "Assistant: ") + (turn.Text.Length > 4000 ? turn.Text[..4000] + " …" : turn.Text));
            sb.AppendLine("--- End of conversation ---");
        }

        sb.AppendLine("\nUser's new message:\n" + question);
        return sb.ToString();
    }
}
