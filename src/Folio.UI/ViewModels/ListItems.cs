using Folio.Documents;

namespace Folio.ViewModels;

public sealed class OutlineNodeViewModel(OutlineItem item)
{
    public OutlineItem Item { get; } = item;

    public string Title { get; } = string.IsNullOrWhiteSpace(item.Title) ? "(untitled)" : item.Title;

    /// <summary>Target page in the file on disk, or -1.</summary>
    public int SourcePageIndex { get; } = item.PageIndex;

    public string PageLabel => SourcePageIndex >= 0 ? $"{SourcePageIndex + 1}" : "";

    public IReadOnlyList<OutlineNodeViewModel> Children { get; } =
        item.Children.Select(c => new OutlineNodeViewModel(c)).ToList();
}

public sealed class SearchResultViewModel(SearchHit hit, int matchOnPage)
{
    public SearchHit Hit { get; } = hit;

    /// <summary>Which of the page's matches this is, to pick its highlight.</summary>
    public int MatchOnPage { get; } = matchOnPage;

    public string PageLabel => $"Page {Hit.PageIndex + 1}";

    public string Snippet => Hit.Snippet;
}

public sealed record InfoRow(string Label, string Value);

/// <summary>An empty signature field, for the Signatures panel.</summary>
public sealed class SignatureFieldViewModel(Signing.SignatureField field, int position)
{
    public Signing.SignatureField Field { get; } = field;
    /// <summary>Where its page is now (−1 if the page was removed).</summary>
    public int Position { get; } = position;
    public string Title => Field.Label.Length > 0 ? Field.Label : Field.Name;
    public string Subtitle => (Position >= 0 ? $"Page {Position + 1}" : "Page removed") + (Field.Label.Length > 0 ? $" · {Field.Name}" : "");
}

public sealed class SignatureViewModel(SignatureInfo info)
{
    public SignatureInfo Info { get; } = info;
    public string Signer => Info.Signer;
    public string Detail => Info.Detail;

    public string Subtitle => string.Join(" · ", new[] { Info.SignedAt, Info.Issuer }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Reason => string.IsNullOrWhiteSpace(Info.Reason) ? "" : $"Reason: {Info.Reason}";
    public bool HasReason => Reason.Length > 0;

    public string StatusText => Info.Status switch
    {
        SignatureStatus.Valid => "Valid",
        SignatureStatus.ValidUntrusted => "Intact · signer not trusted",
        SignatureStatus.Modified => "Changed after signing",
        SignatureStatus.Invalid => "Invalid",
        _ => "Can't check",
    };

    public string Glyph => Info.Status switch
    {
        SignatureStatus.Valid => "✓",
        SignatureStatus.ValidUntrusted or SignatureStatus.Modified => "!",
        SignatureStatus.Invalid => "✕",
        _ => "?",
    };

    public bool IsGood => Info.Status == SignatureStatus.Valid;
    public bool IsWarning => Info.Status is SignatureStatus.ValidUntrusted or SignatureStatus.Modified or SignatureStatus.Unknown;
    public bool IsBad => Info.Status == SignatureStatus.Invalid;
}

/// <summary>A row of the viewer: one page, or a two-page spread in book mode.</summary>
public sealed partial class PageRowViewModel(IReadOnlyList<PageViewModel> pages) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public IReadOnlyList<PageViewModel> Pages { get; } = pages;

    /// <summary>Empty space after the page (an odd last page in book mode keeps the right-hand slot empty).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(RowMargin))]
    private double _trailingSpace;

    public Avalonia.Thickness RowMargin => new(0, 0, TrailingSpace, 0);
}
