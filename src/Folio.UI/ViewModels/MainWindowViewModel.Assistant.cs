using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Assistant;
using Folio.Services;

namespace Folio.ViewModels;

/// <summary>The AI assistant panel: questions about the open PDF, answered by Codex CLI, and Folio commands it runs.</summary>
public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _askCts;

    public ObservableCollection<ChatMessageViewModel> ChatMessages { get; } = [];

    [ObservableProperty] private bool _isAssistantOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskAssistantCommand))]
    private string _chatInput = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskAssistantCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopAssistantCommand))]
    [NotifyPropertyChangedFor(nameof(IsAssistantIdle))]
    private bool _isAsking;

    [ObservableProperty] private string _assistantStatus = "";

    /// <summary>Model passed to Codex (-m); blank uses Codex's default.</summary>
    [ObservableProperty] private string _assistantModel = "";

    [ObservableProperty] private bool _isAssistantSettingsOpen;

    public bool IsAssistantIdle => !IsAsking;
    public bool HasChat => ChatMessages.Count > 0;
    public string AssistantName => _services.Assistant.Name;

    /// <summary>Raised after a message is added or grows, so the view can scroll to the end.</summary>
    public event Action? ChatChanged;

    partial void OnAssistantModelChanged(string value)
    {
        if (_services.Assistant is CodexCliAssistant codex) codex.Model = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    [RelayCommand]
    private void ToggleAssistant() => IsAssistantOpen = !IsAssistantOpen;

    [RelayCommand]
    private void ToggleAssistantSettings() => IsAssistantSettingsOpen = !IsAssistantSettingsOpen;

    /// <summary>The view should put the cursor in the chat box.</summary>
    public event Action? ChatFocusRequested;

    partial void OnIsAssistantOpenChanged(bool value)
    {
        if (value) ChatFocusRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearChat()
    {
        _askCts?.Cancel();
        ChatMessages.Clear();
        AssistantStatus = "";
        OnPropertyChanged(nameof(HasChat));
    }

    [RelayCommand(CanExecute = nameof(IsAsking))]
    private void StopAssistant() => _askCts?.Cancel();

    /// <summary>One of the suggestion buttons: sends its text as the question.</summary>
    [RelayCommand]
    private Task QuickAsk(string? question)
    {
        if (IsAsking || string.IsNullOrWhiteSpace(question)) return Task.CompletedTask;
        ChatInput = question;
        return AskAssistantAsync();
    }

    private bool CanAsk() => !IsAsking && !string.IsNullOrWhiteSpace(ChatInput);

    [RelayCommand(CanExecute = nameof(CanAsk))]
    private async Task AskAssistantAsync()
    {
        var question = ChatInput.Trim();
        if (question.Length == 0 || IsAsking) return;
        IsAssistantOpen = true;

        var history = ChatMessages.Where(m => !m.IsError && !m.IsPending).Select(m => new ChatTurn(m.IsUser, m.Text)).ToList();
        ChatMessages.Add(new ChatMessageViewModel(true, question));
        var reply = new ChatMessageViewModel(false, "Reading the document…") { IsPending = true };
        ChatMessages.Add(reply);
        OnPropertyChanged(nameof(HasChat));
        ChatInput = "";
        ChatChanged?.Invoke();

        IsAsking = true;
        _askCts = new CancellationTokenSource();
        var ct = _askCts.Token;
        var document = ActiveDocument;
        try
        {
            DocumentContext? context = null;
            if (document is not null)
            {
                var texts = await document.PageTextsAsync(ct);
                var excerpt = await Task.Run(() => DocumentExcerpt.Build(texts, question, document.CurrentPageIndex + 1), ct);
                context = new DocumentContext(document.FileName, document.Pages.Count, document.CurrentPageIndex + 1,
                    document.TargetPositions().Select(p => p + 1).ToList(), document.EditedInfo, document.OutlineText(), excerpt);
                if (texts.All(t => t.Length == 0))
                    reply.Text = "This PDF has no text Folio can read (it may be scanned pictures), so I can only see its details…";
            }
            var prompt = AssistantPrompt.Build(context, history, question);

            AssistantStatus = $"Asking {_services.Assistant.Name}…";
            if (!reply.Text.StartsWith("This PDF", StringComparison.Ordinal)) reply.Text = $"Asking {_services.Assistant.Name}…";
            ChatChanged?.Invoke();
            var progress = new Progress<string>(note =>
            {
                if (!reply.IsPending) return;
                reply.Text = note;
                ChatChanged?.Invoke();
            });
            var answer = await _services.Assistant.AskAsync(prompt, progress, ct);

            var (text, actions, problems) = AssistantReply.Parse(answer);
            reply.IsPending = false;
            reply.Text = text.Length > 0 ? text : actions.Count > 0 ? "Done." : "(No answer.)";
            if (document is not null && ReferenceEquals(document, ActiveDocument))
            {
                reply.SetPageLinks(AssistantReply.PageReferences(text, document.Pages.Count), GoToAssistantPage);
                foreach (var action in actions)
                {
                    if (ct.IsCancellationRequested) break;
                    reply.AddOutcome(await RunAssistantActionAsync(document, action));
                }
            }
            else if (actions.Count > 0)
            {
                reply.AddOutcome("✗ Skipped the commands: no document is open (or another one is now active).");
            }
            foreach (var problem in problems) reply.AddOutcome("✗ " + problem);
            AssistantStatus = "";
        }
        catch (OperationCanceledException)
        {
            reply.IsPending = false;
            reply.Text = "Stopped.";
            AssistantStatus = "";
        }
        catch (AssistantException e)
        {
            reply.IsPending = false;
            reply.IsError = true;
            reply.Text = e.Message;
            AssistantStatus = "";
        }
        finally
        {
            IsAsking = false;
            _askCts?.Dispose();
            _askCts = null;
            ChatChanged?.Invoke();
        }
    }

    private void GoToAssistantPage(int page)
    {
        if (ActiveDocument is { } d && page >= 1 && page <= d.Pages.Count) d.GoToPage(page - 1);
    }

    /// <summary>Runs one command from the assistant against <paramref name="d"/>; returns what happened, for the chat.</summary>
    internal async Task<string> RunAssistantActionAsync(DocumentViewModel d, AssistantAction action)
    {
        bool ValidPage(int? page) => page is >= 1 && page <= d.Pages.Count;
        string BadPage(int? page) => $"✗ {action.Command}: there's no page {page?.ToString() ?? "(missing)"} (the document has {d.Pages.Count}).";

        if (IsBusy) return $"✗ {action.Command}: Folio is busy; try again in a moment.";
        switch (action.Command)
        {
            case "goto" or "go_to" or "page":
            {
                var page = action.Int("page");
                if (!ValidPage(page)) return BadPage(page);
                d.GoToPage(page!.Value - 1);
                return $"✓ Went to page {page}";
            }
            case "find" or "search":
            {
                var text = action.Text("text") ?? action.Text("query");
                if (string.IsNullOrWhiteSpace(text)) return "✗ find: no text to look for.";
                d.SearchText = text;
                SidePanel = SidePanel.Search;
                IsSidebarOpen = true;
                await d.SearchCommand.ExecuteAsync(null);
                return $"✓ Searched for \"{text}\" — {d.SearchStatus}";
            }
            case "zoom":
            {
                ZoomEntry = action.Text("value") ?? action.Text("zoom") ?? "";
                ApplyZoomEntry();
                return $"✓ Zoom {ZoomText}";
            }
            case "select":
            {
                var pages = action.Pages();
                if (pages.Count == 0 || !pages.All(p => ValidPage(p))) return BadPage(pages.FirstOrDefault(p => !ValidPage(p)));
                d.SetSelection(pages.Select(p => d.Pages[p - 1]));
                return $"✓ Selected {Describe(pages)}";
            }
            case "rotate" or "turn":
            {
                var page = action.Int("page") ?? d.CurrentPageIndex + 1;
                if (!ValidPage(page)) return BadPage(page);
                var degrees = action.Number("degrees") ?? action.Number("angle");
                if (degrees is null || degrees < -360 || degrees > 360) return "✗ rotate: give an angle from -360 to 360.";
                d.SetSelection([]);
                d.GoToPage(page - 1);
                PageAngle = degrees.Value.ToString(System.Globalization.CultureInfo.CurrentCulture);
                await RotateCurrentPageAsync();
                return $"✓ {StatusMessage.Split(" — ")[0]}";
            }
            case "move":
            {
                var page = action.Int("page") ?? action.Int("from");
                var to = action.Int("to");
                if (!ValidPage(page)) return BadPage(page);
                if (!ValidPage(to)) return BadPage(to);
                d.MovePageTo(page!.Value - 1, to!.Value - 1);
                return $"✓ Moved page {page} to position {to}";
            }
            case "delete":
            {
                var pages = action.Pages();
                if (pages.Count == 0 || !pages.All(p => ValidPage(p))) return BadPage(pages.FirstOrDefault(p => !ValidPage(p)));
                if (pages.Count >= d.Pages.Count) return "✗ delete: a PDF needs at least one page.";
                if (!await _dialogs.ConfirmAsync("Delete pages?",
                        $"The assistant wants to delete {Describe(pages)} of \"{d.FileName}\". Nothing is saved until you save.", "Delete"))
                    return $"– Kept {Describe(pages)} (you said no)";
                d.SetSelection(pages.Select(p => d.Pages[p - 1]));
                d.DeletePages();
                return $"✓ Deleted {Describe(pages)}";
            }
            case "extract":
            {
                var pages = action.Pages();
                if (pages.Count == 0 || !pages.All(p => ValidPage(p))) return BadPage(pages.FirstOrDefault(p => !ValidPage(p)));
                d.SetSelection(pages.Select(p => d.Pages[p - 1]));
                await ExtractPagesAsync();
                return $"✓ Extract {Describe(pages)} — {(string.IsNullOrEmpty(StatusMessage) ? "cancelled" : StatusMessage)}";
            }
            case "insert_blank":
            {
                var after = action.Int("after") ?? d.CurrentPageIndex + 1;
                if (!ValidPage(after)) return BadPage(after);
                d.GoToPage(after - 1);
                await InsertBlankPageAsync();
                return $"✓ {StatusMessage.Split(" — ")[0]}";
            }
            case "page_numbers":
                await AddPageNumbersAsync();
                return "✓ Added page numbers";
            case "watermark":
            {
                var text = action.Text("text");
                if (string.IsNullOrWhiteSpace(text)) return "✗ watermark: no text given.";
                WatermarkText = text;
                await AddWatermarkAsync();
                return $"✓ Added the \"{text}\" watermark";
            }
            case "set_info":
            {
                var changed = new List<string>();
                if (action.Text("title") is { } title) { d.Title = title; changed.Add("title"); }
                if (action.Text("author") is { } author) { d.Author = author; changed.Add("author"); }
                if (action.Text("subject") is { } subject) { d.Subject = subject; changed.Add("subject"); }
                if (action.Text("keywords") is { } keywords) { d.Keywords = keywords; changed.Add("keywords"); }
                return changed.Count == 0 ? "✗ set_info: nothing to set." : $"✓ Set the {string.Join(", ", changed)}";
            }
            default:
                return $"✗ Folio has no \"{action.Command}\" command.";
        }
    }

    private static string Describe(IReadOnlyList<int> pages) =>
        pages.Count == 1 ? $"page {pages[0]}" : $"pages {DocumentExcerpt.Ranges(pages)}";
}
