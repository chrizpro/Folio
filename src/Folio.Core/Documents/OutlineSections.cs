namespace Folio.Documents;

/// <summary>Works out which pages an outline entry covers: from its page up to where the next entry outside it begins.</summary>
public static class OutlineSections
{
    /// <summary>The source pages [Start, End) the entry covers, or null when it has no page or isn't in the outline.</summary>
    public static (int Start, int End)? Range(IReadOnlyList<OutlineItem> roots, OutlineItem entry, int pageCount)
    {
        if (entry.PageIndex < 0 || entry.PageIndex >= pageCount) return null;
        var flat = new List<(OutlineItem Item, int SubtreeEnd)>();
        Flatten(roots, flat);
        var at = flat.FindIndex(f => ReferenceEquals(f.Item, entry));
        if (at < 0) return null;

        var start = entry.PageIndex;
        var end = pageCount;
        // The first entry after this one's own children that lands later in the file ends the section.
        for (var i = flat[at].SubtreeEnd; i < flat.Count; i++)
        {
            var page = flat[i].Item.PageIndex;
            if (page > start && page < pageCount)
            {
                end = page;
                break;
            }
        }
        return (start, end);
    }

    private static void Flatten(IReadOnlyList<OutlineItem> items, List<(OutlineItem, int)> flat)
    {
        foreach (var item in items)
        {
            var index = flat.Count;
            flat.Add((item, 0));
            Flatten(item.Children, flat);
            flat[index] = (item, flat.Count);
        }
    }
}
