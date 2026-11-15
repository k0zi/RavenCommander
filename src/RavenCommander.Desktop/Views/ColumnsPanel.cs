using Avalonia;
using Avalonia.Controls;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>
/// P05: lays out the name cell and the optional column cells of a row (or the header) by a shared
/// <see cref="ColumnLayout"/>: the name takes what the visible columns leave, the columns follow in
/// the layout's order with their widths. Children without <see cref="ColumnProperty"/> are the name.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    public const double Gap = 8;

    public static readonly StyledProperty<ColumnLayout?> LayoutProperty =
        AvaloniaProperty.Register<ColumnsPanel, ColumnLayout?>(nameof(Layout));

    public static readonly AttachedProperty<PanelColumn?> ColumnProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, PanelColumn?>("Column");

    public static PanelColumn? GetColumn(Control control) => control.GetValue(ColumnProperty);
    public static void SetColumn(Control control, PanelColumn? value) => control.SetValue(ColumnProperty, value);

    public ColumnLayout? Layout
    {
        get => GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    private ColumnLayout? _subscribed;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LayoutProperty && _attached)
            Subscribe(Layout);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Subscribe(Layout);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        Subscribe(null); // recycled rows must not keep the layout's event alive
    }

    private bool _attached;

    private void Subscribe(ColumnLayout? layout)
    {
        if (_subscribed == layout)
            return;
        if (_subscribed != null)
            _subscribed.Changed -= OnLayoutChanged;
        _subscribed = layout;
        if (layout != null)
            layout.Changed += OnLayoutChanged;
        OnLayoutChanged();
    }

    private void OnLayoutChanged()
    {
        if (Layout is { } layout)
            foreach (var child in Children)
                if (GetColumn(child) is { } kind)
                    child.IsVisible = layout[kind].Visible;
        InvalidateMeasure();
    }

    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        OnLayoutChanged();
    }

    private double ColumnsWidth() =>
        Layout?.Columns.Where(c => c.Visible).Sum(c => c.Width + Gap) ?? 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = ColumnsWidth();
        var nameWidth = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width - columns);
        double height = 0;
        foreach (var child in Children)
        {
            var kind = GetColumn(child);
            var width = kind is { } k && Layout is { } layout ? layout[k].Width : nameWidth;
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        var desired = double.IsInfinity(availableSize.Width) ? columns + 100 : availableSize.Width;
        return new Size(desired, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var nameWidth = Math.Max(0, finalSize.Width - ColumnsWidth());
        var x = new Dictionary<PanelColumn, double>();
        var position = nameWidth;
        foreach (var c in Layout?.Columns ?? [])
        {
            if (!c.Visible)
                continue;
            x[c.Kind] = position + Gap;
            position += c.Width + Gap;
        }
        foreach (var child in Children)
        {
            if (GetColumn(child) is { } kind && Layout is { } layout)
            {
                if (x.TryGetValue(kind, out var left))
                    child.Arrange(new Rect(left, 0, layout[kind].Width, finalSize.Height));
            }
            else
            {
                child.Arrange(new Rect(0, 0, nameWidth, finalSize.Height));
            }
        }
        return finalSize;
    }
}
