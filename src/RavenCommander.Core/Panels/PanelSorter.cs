using System.Globalization;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Panels;

public enum PanelSortKey
{
    Name,
    Extension,
    Size,
    Modified,
    Accessed,
    Changed,
    Inode,
    /// <summary>The order the backend listed the entries in.</summary>
    Unsorted,
    /// <summary>A plugin content field (WDX); the values come from <see cref="SortSpec.FieldValues"/>.</summary>
    Field,
}

/// <summary>Panel ordering (P05). ".." is always first; directories come first unless disabled.</summary>
public sealed record SortSpec
{
    public static readonly SortSpec Default = new();

    public PanelSortKey Key { get; init; } = PanelSortKey.Name;
    public bool Descending { get; init; }
    public bool DirectoriesFirst { get; init; } = true;
    public bool CaseSensitive { get; init; }
    /// <summary>Numbers inside names compare by value: "file2" before "file10".</summary>
    public bool Natural { get; init; }
    /// <summary>Breaks ties of <see cref="Key"/> before the name; <c>null</c>: by name only.</summary>
    public PanelSortKey? ThenBy { get; init; }
    public bool ThenDescending { get; init; }
    /// <summary>For <see cref="PanelSortKey.Field"/>: the field's title.</summary>
    public string? FieldName { get; init; }
    /// <summary>For <see cref="PanelSortKey.Field"/>: value per entry; missing values sort last.</summary>
    public IReadOnlyDictionary<FileName, string>? FieldValues { get; init; }
}

[Requirement("P05")]
public sealed class PanelSorter : IComparer<PanelItem>
{
    public static readonly PanelSorter Default = new(SortSpec.Default);

    private readonly SortSpec _spec;
    private readonly CompareInfo _compare = CultureInfo.CurrentCulture.CompareInfo;

    public PanelSorter(SortSpec spec) => _spec = spec;

    public SortSpec Spec => _spec;

    public int Compare(PanelItem? x, PanelItem? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        if (x.IsParentLink != y.IsParentLink) return x.IsParentLink ? -1 : 1;
        if (_spec.DirectoriesFirst && x.IsDirectoryLike != y.IsDirectoryLike) return x.IsDirectoryLike ? -1 : 1;
        var c = CompareKey(_spec.Key, x, y);
        if (_spec.Descending)
            c = -c;
        if (c == 0 && _spec.ThenBy is { } then && then != _spec.Key)
        {
            c = CompareKey(then, x, y);
            if (_spec.ThenDescending)
                c = -c;
        }
        if (c == 0 && _spec.Key is not (PanelSortKey.Name or PanelSortKey.Unsorted))
            c = _spec.Descending ? -CompareNames(x.Name, y.Name) : CompareNames(x.Name, y.Name);
        return c;
    }

    private int CompareKey(PanelSortKey key, PanelItem x, PanelItem y)
    {
        var bothDirs = x.IsDirectoryLike && y.IsDirectoryLike;
        return key switch
        {
            PanelSortKey.Name => CompareNames(x.Name, y.Name),
            PanelSortKey.Extension => bothDirs ? 0 : CompareText(x.Name.Extension, y.Name.Extension),
            PanelSortKey.Size => bothDirs ? 0 : x.Entry.Size.CompareTo(y.Entry.Size),
            PanelSortKey.Modified => x.Entry.Modified.CompareTo(y.Entry.Modified),
            PanelSortKey.Accessed => x.Entry.Accessed.CompareTo(y.Entry.Accessed),
            PanelSortKey.Changed => x.Entry.Changed.CompareTo(y.Entry.Changed),
            PanelSortKey.Inode => (x.Entry.Identity?.Inode ?? 0).CompareTo(y.Entry.Identity?.Inode ?? 0),
            PanelSortKey.Field => CompareFields(x.Name, y.Name),
            _ => 0,
        };
    }

    private int CompareFields(FileName a, FileName b)
    {
        string? va = null, vb = null;
        _spec.FieldValues?.TryGetValue(a, out va);
        _spec.FieldValues?.TryGetValue(b, out vb);
        if (string.IsNullOrEmpty(va) || string.IsNullOrEmpty(vb))
            return string.IsNullOrEmpty(va) == string.IsNullOrEmpty(vb) ? 0 : string.IsNullOrEmpty(va) ? 1 : -1;
        // numbers compare by value ("9" before "10"), everything else as text
        if (double.TryParse(va, NumberStyles.Float, CultureInfo.InvariantCulture, out var na) &&
            double.TryParse(vb, NumberStyles.Float, CultureInfo.InvariantCulture, out var nb))
            return na.CompareTo(nb);
        return _compare.Compare(va, vb, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
    }

    private int CompareNames(FileName a, FileName b)
    {
        var c = CompareText(a.Display, b.Display);
        return c != 0 ? c : a.CompareTo(b); // names that only differ in case or invalid bytes stay distinct
    }

    private int CompareText(string a, string b)
    {
        var options = _spec.CaseSensitive ? CompareOptions.None : CompareOptions.IgnoreCase;
        if (_spec.Natural)
            options |= CompareOptions.NumericOrdering;
        return _compare.Compare(a, b, options);
    }

    /// <summary>Sorts in place; equal items (and <see cref="PanelSortKey.Unsorted"/>) keep the listing order.</summary>
    public void Sort(List<PanelItem> items)
    {
        var indexed = new (PanelItem Item, int Index)[items.Count];
        for (var i = 0; i < items.Count; i++)
            indexed[i] = (items[i], i);
        Array.Sort(indexed, (a, b) =>
        {
            var c = Compare(a.Item, b.Item);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });
        for (var i = 0; i < indexed.Length; i++)
            items[i] = indexed[i].Item;
    }

    public static void Sort(List<PanelItem> items, SortSpec spec) => new PanelSorter(spec).Sort(items);
}
