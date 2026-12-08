using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Folio.ViewModels;

/// <summary>One bubble in the assistant panel.</summary>
public sealed partial class ChatMessageViewModel : ObservableObject
{
    public ChatMessageViewModel(bool isUser, string text)
    {
        IsUser = isUser;
        _text = text;
    }

    public bool IsUser { get; }
    public bool IsAssistant => !IsUser;

    /// <summary>The raw text (Markdown-ish), kept for the conversation history.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _text;

    [ObservableProperty] private bool _isError;
    [ObservableProperty] private bool _isPending;

    /// <summary>Light clean-up for a plain TextBlock: bullets as •, no ** or ` markers.</summary>
    public string DisplayText => Tidy(Text);

    /// <summary>What each command the assistant ran did ("✓ Went to page 4").</summary>
    public ObservableCollection<string> Outcomes { get; } = [];

    /// <summary>Pages the reply cites, as buttons.</summary>
    public ObservableCollection<PageLinkViewModel> PageLinks { get; } = [];

    [ObservableProperty] private bool _hasOutcomes;
    [ObservableProperty] private bool _hasPageLinks;

    public void AddOutcome(string outcome)
    {
        Outcomes.Add(outcome);
        HasOutcomes = true;
    }

    public void SetPageLinks(IEnumerable<int> pages, Action<int> go)
    {
        PageLinks.Clear();
        foreach (var page in pages) PageLinks.Add(new PageLinkViewModel(page, go));
        HasPageLinks = PageLinks.Count > 0;
    }

    internal static string Tidy(string text)
    {
        var lines = text.Replace("\r", "").Split('\n').Select(line =>
        {
            var l = Regex.Replace(line, @"^(\s*)[-*]\s+", "$1• ");
            l = Regex.Replace(l, @"^#{1,6}\s*", "");
            return l;
        });
        var s = string.Join('\n', lines);
        s = s.Replace("**", "").Replace("__", "");
        s = Regex.Replace(s, @"`([^`\n]+)`", "$1");
        return s.Trim();
    }
}

public sealed partial class PageLinkViewModel(int page, Action<int> go)
{
    public int Page { get; } = page;
    public string Label => $"p. {Page}";

    [RelayCommand]
    private void Go() => go(Page);
}
