using RavenCommander.Core;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>The optional columns of the detailed view; the name column is always first and takes the rest.</summary>
public enum PanelColumn
{
    Extension,
    Size,
    Date,
    Mode,
    Owner,
}

public sealed record ColumnSpec(PanelColumn Kind, double Width, bool Visible);

/// <summary>
/// P04/P05: order, width and visibility of the columns of one panel. The header and every row are laid
/// out from the same instance, so resizing or moving a header moves the cells with it.
/// </summary>
[Requirement("P05")]
public sealed class ColumnLayout
{
    public const double MinWidth = 30;
    private List<ColumnSpec> _columns =
    [
        new(PanelColumn.Extension, 70, true),
        new(PanelColumn.Size, 110, true),
        new(PanelColumn.Date, 130, true),
        new(PanelColumn.Mode, 86, false),
        new(PanelColumn.Owner, 130, false),
    ];

    /// <summary>In screen order, after the name column.</summary>
    public IReadOnlyList<ColumnSpec> Columns => _columns;

    /// <summary>Raised after any change; panels re-arrange, view models update their visibility flags.</summary>
    public event Action? Changed;

    public ColumnSpec this[PanelColumn kind] => _columns.First(c => c.Kind == kind);

    public void SetVisible(PanelColumn kind, bool visible) => Replace(kind, c => c with { Visible = visible });

    public void SetWidth(PanelColumn kind, double width) => Replace(kind, c => c with { Width = Math.Max(MinWidth, Math.Round(width)) });

    /// <summary>Moves a column by <paramref name="delta"/> places among the visible ones (negative: left).</summary>
    public void Move(PanelColumn kind, int delta)
    {
        if (delta == 0)
            return;
        var visible = _columns.Where(c => c.Visible).ToList();
        var from = visible.FindIndex(c => c.Kind == kind);
        if (from < 0)
            return;
        var to = Math.Clamp(from + delta, 0, visible.Count - 1);
        if (to == from)
            return;
        var item = visible[from];
        visible.RemoveAt(from);
        visible.Insert(to, item);
        // hidden columns keep their place relative to the start
        var hidden = _columns.Select((c, i) => (c, i)).Where(x => !x.c.Visible).ToList();
        var result = new List<ColumnSpec>(visible);
        foreach (var (c, i) in hidden)
            result.Insert(Math.Min(i, result.Count), c);
        _columns = result;
        Changed?.Invoke();
    }

    public void CopyFrom(ColumnLayout other)
    {
        _columns = [.. other._columns];
        Changed?.Invoke();
    }

    private void Replace(PanelColumn kind, Func<ColumnSpec, ColumnSpec> change)
    {
        var i = _columns.FindIndex(c => c.Kind == kind);
        var next = change(_columns[i]);
        if (next == _columns[i])
            return;
        _columns[i] = next;
        Changed?.Invoke();
    }
}
