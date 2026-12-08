using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.Assistant;
using Folio.PdfTests;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

/// <summary>Answers with whatever the test queues, and keeps the prompts it was sent.</summary>
public sealed class FakeAssistant : IAssistantBackend
{
    public string Name => "Fake";
    public Queue<Func<string>> Replies { get; } = new();
    public List<string> Prompts { get; } = [];

    public Task<string> AskAsync(string prompt, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        Prompts.Add(prompt);
        return Task.FromResult(Replies.Count > 0 ? Replies.Dequeue()() : "ok");
    }
}

public sealed class AssistantTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeAssistant _assistant = new();
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public AssistantTests()
    {
        _vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Assistant = _assistant }, _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private async Task Settle()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            await Task.Delay(10);
        }
    }

    private async Task<DocumentViewModel> OpenAsync(params string[] pages)
    {
        await _vm.OpenFilesAsync([MiniPdf.Write(_dir.File("doc.pdf"), pages)]);
        await Settle();
        return _vm.ActiveDocument!;
    }

    private async Task<ChatMessageViewModel> AskAsync(string question, string reply)
    {
        _assistant.Replies.Enqueue(() => reply);
        _vm.ChatInput = question;
        await _vm.AskAssistantCommand.ExecuteAsync(null);
        await Settle();
        return _vm.ChatMessages[^1];
    }

    [AvaloniaFact]
    public async Task The_document_text_goes_into_the_prompt_and_the_answer_comes_back()
    {
        await OpenAsync("Leverage is fifty to one", "Margin calls happen");
        var answer = await AskAsync("What does it say about margin?", "Margin calls are covered on p. 2.");
        var prompt = Assert.Single(_assistant.Prompts);
        Assert.Contains("=== Page 2 ===\nMargin calls happen", prompt.Replace("\r", ""));
        Assert.Contains("What does it say about margin?", prompt);
        Assert.Equal(2, _vm.ChatMessages.Count);
        Assert.True(_vm.ChatMessages[0].IsUser);
        Assert.Equal("Margin calls are covered on p. 2.", answer.Text);
        Assert.False(answer.IsPending);
        Assert.Equal([2], answer.PageLinks.Select(l => l.Page));
        Assert.True(_vm.IsAssistantOpen);
        Assert.Equal("", _vm.ChatInput);

        answer.PageLinks[0].GoCommand.Execute(null);
        Assert.Equal(1, _vm.ActiveDocument!.CurrentPageIndex);
    }

    [AvaloniaFact]
    public async Task Follow_ups_carry_the_conversation()
    {
        await OpenAsync("One");
        await AskAsync("First question", "First answer");
        await AskAsync("And then?", "Second answer");
        Assert.Contains("User: First question", _assistant.Prompts[1]);
        Assert.Contains("Assistant: First answer", _assistant.Prompts[1]);
    }

    [AvaloniaFact]
    public async Task Commands_in_the_reply_run_in_folio()
    {
        var d = await OpenAsync("One", "Two", "Three", "Four");
        var answer = await AskAsync("Put page 4 first, turn page 2, and go to page 3", """
            Done.
            ```folio
            {"command":"move","page":4,"to":1}
            {"command":"rotate","page":2,"degrees":90}
            {"command":"goto","page":3}
            {"command":"set_info","title":"Renamed"}
            {"command":"explode"}
            ```
            """);
        Assert.Equal([3, 0, 1, 2], d.Pages.Select(p => p.SourceIndex));
        Assert.Equal(1, d.Pages[1].QuarterTurns);
        Assert.Equal(2, d.CurrentPageIndex);
        Assert.Equal("Renamed", d.Title);
        Assert.True(d.IsModified);
        Assert.Equal(5, answer.Outcomes.Count);
        Assert.All(answer.Outcomes.Take(4), o => Assert.StartsWith("✓", o));
        Assert.StartsWith("✗", answer.Outcomes[4]);
        Assert.Equal("Done.", answer.Text);
    }

    [AvaloniaFact]
    public async Task Find_fills_the_search_panel()
    {
        var d = await OpenAsync("apple pie", "banana", "apple tart");
        var answer = await AskAsync("where are apples?", "```folio\n{\"command\":\"find\",\"text\":\"apple\"}\n```");
        Assert.True(_vm.IsSearchPanel);
        Assert.Equal(2, d.SearchResults.Count);
        Assert.StartsWith("✓", answer.Outcomes[0]);
    }

    [AvaloniaFact]
    public async Task Deleting_asks_first_and_respects_no()
    {
        var d = await OpenAsync("One", "Two", "Three");
        _dialogs.ConfirmAnswer = false;
        var answer = await AskAsync("delete page 2", "```folio\n{\"command\":\"delete\",\"pages\":[2]}\n```");
        Assert.Equal(3, d.Pages.Count);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("Delete pages?"));
        Assert.StartsWith("–", answer.Outcomes[0]);

        _dialogs.ConfirmAnswer = true;
        await AskAsync("delete page 2", "```folio\n{\"command\":\"delete\",\"pages\":[2]}\n```");
        Assert.Equal([0, 2], d.Pages.Select(p => p.SourceIndex));
    }

    [AvaloniaFact]
    public async Task Bad_page_numbers_are_reported_not_run()
    {
        var d = await OpenAsync("One", "Two");
        var answer = await AskAsync("go", "```folio\n{\"command\":\"goto\",\"page\":9}\n```");
        Assert.Equal(0, d.CurrentPageIndex);
        Assert.Contains("no page 9", answer.Outcomes[0]);
    }

    [AvaloniaFact]
    public async Task Backend_errors_show_in_the_chat()
    {
        await OpenAsync("One");
        _assistant.Replies.Enqueue(() => throw new AssistantException("Run \"codex login\" first."));
        _vm.ChatInput = "hi";
        await _vm.AskAssistantCommand.ExecuteAsync(null);
        var answer = _vm.ChatMessages[^1];
        Assert.True(answer.IsError);
        Assert.Contains("codex login", answer.Text);
        Assert.False(_vm.IsAsking);
    }

    [AvaloniaFact]
    public async Task Works_without_a_document()
    {
        var answer = await AskAsync("hello", "Open a PDF first.");
        Assert.Contains("No document is open", _assistant.Prompts[0]);
        Assert.Equal("Open a PDF first.", answer.Text);
    }

    [AvaloniaFact]
    public void Clear_starts_over()
    {
        _vm.ChatMessages.Add(new ChatMessageViewModel(true, "x"));
        _vm.ClearChatCommand.Execute(null);
        Assert.Empty(_vm.ChatMessages);
        Assert.False(_vm.HasChat);
    }

    [AvaloniaFact]
    public void Markdown_is_tidied_for_display() =>
        Assert.Equal("Head\n• one\n• two and code", ChatMessageViewModel.Tidy("## Head\n- one\n* **two** and `code`"));

    [AvaloniaFact]
    public void Codex_arguments_skip_the_user_config_and_read_the_prompt_from_stdin()
    {
        var codex = new CodexCliAssistant { Model = "gpt-test" };
        var args = codex.Arguments(@"C:\tmp\x");
        Assert.Equal("exec", args[0]);
        Assert.Contains("--ignore-user-config", args);
        Assert.Contains("--ephemeral", args);
        Assert.Contains("read-only", args);
        Assert.Equal("gpt-test", args[args.ToList().IndexOf("-m") + 1]);
        Assert.Equal("-", args[^1]);
        codex.UseUserConfig = true;
        Assert.DoesNotContain("--ignore-user-config", codex.Arguments("x"));
    }
}
