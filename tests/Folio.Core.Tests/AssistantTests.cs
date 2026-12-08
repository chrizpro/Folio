using Folio.Assistant;
using Folio.Documents;

namespace Folio.CoreTests;

public sealed class AssistantReplyTests
{
    [Fact]
    public void Commands_are_lifted_out_of_folio_blocks()
    {
        var reply = """
            The pip value is explained on p. 12.

            ```folio
            {"command":"goto","page":12}
            {"command":"find","text":"pip value"}
            ```
            """;
        var (text, actions, problems) = AssistantReply.Parse(reply);
        Assert.Equal("The pip value is explained on p. 12.", text);
        Assert.Equal(["goto", "find"], actions.Select(a => a.Command));
        Assert.Equal(12, actions[0].Int("page"));
        Assert.Equal("pip value", actions[1].Text("text"));
        Assert.Empty(problems);
    }

    [Fact]
    public void An_array_block_and_bad_lines_are_handled()
    {
        var (_, actions, problems) = AssistantReply.Parse("```folio\n[{\"command\":\"ROTATE\",\"page\":\"3\",\"degrees\":\"15°\"},{\"page\":2}]\n```\n```folio\nnot json\n```");
        var rotate = Assert.Single(actions);
        Assert.Equal("rotate", rotate.Command);
        Assert.Equal(3, rotate.Int("page"));
        Assert.Equal(15, rotate.Number("degrees"));
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void Other_code_blocks_stay_in_the_text()
    {
        var (text, actions, _) = AssistantReply.Parse("Use this:\n```\ncode\n```");
        Assert.Empty(actions);
        Assert.Contains("code", text);
    }

    [Fact]
    public void Page_lists_read_ranges_and_arrays()
    {
        var (_, actions, _) = AssistantReply.Parse("```folio\n{\"command\":\"delete\",\"pages\":\"3-5, 9\"}\n{\"command\":\"extract\",\"pages\":[1,2]}\n{\"command\":\"goto\",\"page\":4}\n```");
        Assert.Equal([3, 4, 5, 9], actions[0].Pages());
        Assert.Equal([1, 2], actions[1].Pages());
        Assert.Equal([4], actions[2].Pages());
    }

    [Fact]
    public void Page_references_are_found_in_order_and_in_range()
    {
        Assert.Equal([12, 3, 40], AssistantReply.PageReferences("See p. 12, page 3 and pp. 40; also p. 12 again and page 999.", 50));
    }
}

public sealed class DocumentExcerptTests
{
    [Fact]
    public void A_short_document_goes_in_whole()
    {
        var excerpt = DocumentExcerpt.Build(["Alpha text", "", "Gamma"], "anything", 1);
        Assert.Contains("=== Page 1 ===\nAlpha text", excerpt);
        Assert.Contains("=== Page 2 ===\n(no text", excerpt);
        Assert.Contains("=== Page 3 ===\nGamma", excerpt);
        Assert.DoesNotContain("Note:", excerpt);
    }

    [Fact]
    public void A_long_document_keeps_the_matching_pages()
    {
        var pages = Enumerable.Range(1, 40).Select(i => new string('x', 3000) + (i == 27 ? " the leverage ratio is 50:1 " : "")).ToList();
        var excerpt = DocumentExcerpt.Build(pages, "What leverage ratio is allowed?", currentPage: 5, budget: 20_000);
        Assert.Contains("=== Page 27 ===", excerpt);
        Assert.Contains("=== Page 5 ===", excerpt);
        Assert.Contains("only pages", excerpt);
        Assert.True(excerpt.Length < 26_000);
    }

    [Fact]
    public void A_summary_of_a_long_document_samples_every_page()
    {
        var pages = Enumerable.Range(1, 40).Select(i => $"Start{i} " + new string('y', 5000)).ToList();
        var excerpt = DocumentExcerpt.Build(pages, "Summarize this document", 1, budget: 40_000);
        Assert.Contains("Start1 ", excerpt);
        Assert.Contains("Start40 ", excerpt);
        Assert.True(excerpt.Length < 45_000);
    }

    [Fact]
    public void Ranges_collapse_runs() => Assert.Equal("1-3, 5, 7-8", DocumentExcerpt.Ranges([8, 1, 2, 3, 5, 7]));
}

public sealed class AssistantPromptTests
{
    [Fact]
    public void The_prompt_carries_the_document_history_and_commands()
    {
        var context = new DocumentContext("FX.pdf", 75, 4, [4], DocumentInfo.Empty with { Title = "FX Made EZ" }, "- Intro (p. 1)", "=== Page 4 ===\nhello");
        var prompt = AssistantPrompt.Build(context, [new ChatTurn(true, "hi"), new ChatTurn(false, "hello there")], "What's on page 4?");
        Assert.Contains("File: FX.pdf", prompt);
        Assert.Contains("Pages: 75. The user is on page 4.", prompt);
        Assert.Contains("Title: FX Made EZ", prompt);
        Assert.Contains("- Intro (p. 1)", prompt);
        Assert.Contains("=== Page 4 ===", prompt);
        Assert.Contains("Assistant: hello there", prompt);
        Assert.Contains("{\"command\":\"rotate\"", prompt);
        Assert.EndsWith("What's on page 4?\n", prompt.Replace("\r", ""));
    }

    [Fact]
    public void Without_a_document_the_prompt_says_so() =>
        Assert.Contains("No document is open", AssistantPrompt.Build(null, [], "hi"));
}

public sealed class CodexEventTests
{
    [Fact]
    public void Agent_messages_and_the_end_are_read()
    {
        Assert.Equal((CodexEvents.Kind.Message, "Hello"), CodexEvents.Read("""{"type":"item.completed","item":{"id":"item_1","type":"agent_message","text":"Hello"}}"""));
        Assert.Equal(CodexEvents.Kind.Done, CodexEvents.Read("""{"type":"turn.completed","usage":{}}""").Kind);
        Assert.Equal(CodexEvents.Kind.Other, CodexEvents.Read("""{"type":"thread.started","thread_id":"x"}""").Kind);
        Assert.Equal(CodexEvents.Kind.Other, CodexEvents.Read("not json").Kind);
    }

    [Fact]
    public void Notices_reported_as_error_items_are_not_fatal() =>
        Assert.Equal(CodexEvents.Kind.Other,
            CodexEvents.Read("""{"type":"item.completed","item":{"id":"item_0","type":"error","message":"Model metadata not found."}}""").Kind);

    [Fact]
    public void Api_errors_are_unwrapped()
    {
        var line = """{"type":"turn.failed","error":{"message":"{\"type\":\"error\",\"status\":400,\"error\":{\"type\":\"invalid_request_error\",\"message\":\"The 'x' model is not supported.\"}}"}}""";
        Assert.Equal((CodexEvents.Kind.Error, "The 'x' model is not supported."), CodexEvents.Read(line));
    }
}
