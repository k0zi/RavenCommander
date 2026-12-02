using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

public partial class PanelView : UserControl
{
    private const double RowHeight = 22;
    /// <summary>Width of a tile of the thumbnail view (P04).</summary>
    public const double TileWidth = 104;

    /// <summary>The slot of the file icon before a name: a bit wider than the text, so the names line up.</summary>
    public static double IconSlot(double fontSize) => Math.Ceiling(fontSize * 1.4);

    private const double IconGap = 6;

    /// <summary>Width of the icon slot for the row's font size.</summary>
    public static readonly Avalonia.Data.Converters.FuncValueConverter<double, double> IconWidth = new(IconSlot);

    /// <summary>Shifts the name header right over the names, past the icons of the rows.</summary>
    public static readonly Avalonia.Data.Converters.FuncValueConverter<double, Thickness> NameHeaderIndent =
        new(size => new Thickness(IconSlot(size) + IconGap, 0, 0, 0));

    public PanelView()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, (_, _) => ActivateSelf(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Files.LayoutUpdated += (_, _) => UpdatePageSize();
        // drag and drop (F10)
        Files.AddHandler(PointerPressedEvent, OnFilesPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        Files.AddHandler(PointerMovedEvent, OnFilesMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        Files.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            _dragStart = null;
            if (_markClick)
                e.Handled = true; // the list does not change its (single) selection on a marking click
            _markClick = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DragDrop.SetAllowDrop(Files, true);
        Files.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Files.AddHandler(DragDrop.DropEvent, OnDrop);
        Header.AddHandler(Thumb.DragStartedEvent, (_, e) =>
        {
            if (Vm is { } vm && ColumnOf(e.Source) is { } kind)
                _resizeStart = vm.Columns[kind].Width;
        });
        Header.AddHandler(Thumb.DragDeltaEvent, OnResizeDrag);
        Header.AddHandler(PointerPressedEvent, OnHeaderPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        Header.AddHandler(PointerMovedEvent, OnHeaderMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        Header.AddHandler(PointerReleasedEvent, (_, _) => _dragColumn = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        Header.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (_dragged)
                e.Handled = true; // a moved header does not sort
            _dragged = false;
        });
    }

    // ---- drag and drop (F10) ----

    /// <summary>Files dragged inside the application (exact raw paths, no URI round trip).</summary>
    public static readonly DataFormat<Core.Locations.Location[]> InternalFiles =
        DataFormat.CreateInProcessFormat<Core.Locations.Location[]>("ravencommander-files");

    private PointerPressedEventArgs? _dragStart;
    private Point _dragOrigin2;

    private void OnFilesPressed(object? sender, PointerPressedEventArgs e)
    {
        var left = e.GetCurrentPoint(Files).Properties.IsLeftButtonPressed;
        _dragStart = left ? e : null;
        _dragOrigin2 = e.GetPosition(Files);
        _markClick = false;
        // Ctrl+click toggles the mark of a file, Shift+click marks from the cursor to the clicked file
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (!left || Vm is not { } vm || !(shift || e.KeyModifiers.HasFlag(KeyModifiers.Control))
            || e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } container
            || Files.IndexFromContainer(container) is not (>= 0 and var index))
            return;
        if (shift)
            vm.Model.MarkRange(index);
        else
            vm.Model.ToggleMarkAt(index);
        _markClick = true;
        Files.Focus(NavigationMethod.Pointer);
        e.Handled = true;
    }

    /// <summary>The press was a Ctrl/Shift marking click: its release is not passed to the list.</summary>
    private bool _markClick;

    private async void OnFilesMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || Vm is not { } vm || !e.GetCurrentPoint(Files).Properties.IsLeftButtonPressed)
            return;
        var delta = e.GetPosition(Files) - _dragOrigin2;
        if (Math.Abs(delta.X) < 8 && Math.Abs(delta.Y) < 8)
            return;
        _dragStart = null;
        var sources = vm.Model.GetOperationSources();
        if (sources.Count == 0)
            return;
        var files = sources.Select(s => s.AsLocation()).ToArray();
        var item = new DataTransferItem();
        item.Set(InternalFiles, files);
        item.Set(Services.AvaloniaClipboardService.UriList, System.Text.Encoding.UTF8.GetBytes(Core.Tools.FileClipboard.UriList(files)));
        item.SetText(string.Join('\n', files.Select(f => f.DisplayPath)));
        var data = new DataTransfer();
        data.Add(item);
        await DragDrop.DoDragDropAsync(start, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
    }

    /// <summary>Shift moves, Ctrl+Shift links, otherwise copy (TC behaviour between panels).</summary>
    private static DropAction ActionFor(KeyModifiers modifiers) =>
        modifiers.HasFlag(KeyModifiers.Shift) && modifiers.HasFlag(KeyModifiers.Control) ? DropAction.Link
        : modifiers.HasFlag(KeyModifiers.Shift) ? DropAction.Move
        : DropAction.Copy;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DroppedFiles(e.DataTransfer).Count == 0 ? DragDropEffects.None : ActionFor(e.KeyModifiers) switch
        {
            DropAction.Move => DragDropEffects.Move,
            DropAction.Link => DragDropEffects.Link,
            _ => DragDropEffects.Copy,
        };
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is not { } vm || Main is not { } main)
            return;
        var files = DroppedFiles(e.DataTransfer);
        if (files.Count > 0)
            main.DropFiles(vm, files, ActionFor(e.KeyModifiers));
        e.Handled = true;
    }

    private static IReadOnlyList<Core.Locations.Location> DroppedFiles(IDataTransfer data)
    {
        if (data.TryGetValue(InternalFiles) is { Length: > 0 } own)
            return own;
        if (data.TryGetValue(Services.AvaloniaClipboardService.UriList) is { Length: > 0 } uris)
            return Core.Tools.FileClipboard.Parse(System.Text.Encoding.UTF8.GetString(uris)).Files;
        return data.TryGetFiles() is { Length: > 0 } items
            ? [.. items.Where(i => i.Path.IsFile).Select(i => Core.Locations.Location.LocalFromPath(i.Path.LocalPath))]
            : [];
    }

    // ---- column resizing and moving (P05) ----

    private PanelColumn? _dragColumn;
    private double _dragOrigin;
    private bool _dragged;

    private double _resizeStart;

    private static PanelColumn? ColumnOf(object? source) =>
        source is Thumb { Tag: string tag } && Enum.TryParse<PanelColumn>(tag, out var kind) ? kind : null;

    /// <summary>The thumb reports the distance from where the drag started, not from the last move.</summary>
    private void OnResizeDrag(object? sender, VectorEventArgs e)
    {
        if (Vm is { } vm && ColumnOf(e.Source) is { } kind)
            vm.Columns.SetWidth(kind, _resizeStart + e.Vector.X);
    }

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragged = false;
        _dragColumn = null;
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is { Tag: string tag }
            && Enum.TryParse<PanelColumn>(tag, out var kind))
        {
            _dragColumn = kind;
            _dragOrigin = e.GetPosition(Header).X;
        }
    }

    /// <summary>Dragging a header past half of its neighbour swaps them.</summary>
    private void OnHeaderMoved(object? sender, PointerEventArgs e)
    {
        if (_dragColumn is not { } kind || Vm is not { } vm || !e.GetCurrentPoint(Header).Properties.IsLeftButtonPressed)
            return;
        var dx = e.GetPosition(Header).X - _dragOrigin;
        var visible = vm.Columns.Columns.Where(c => c.Visible).ToList();
        var index = visible.FindIndex(c => c.Kind == kind);
        var neighbour = dx > 0 ? index + 1 : index - 1;
        if (neighbour < 0 || neighbour >= visible.Count || Math.Abs(dx) < visible[neighbour].Width / 2)
            return;
        vm.Columns.Move(kind, Math.Sign(dx));
        _dragOrigin += Math.Sign(dx) * (visible[neighbour].Width + ColumnsPanel.Gap);
        _dragged = true;
    }

    private PanelViewModel? Vm => DataContext as PanelViewModel;

    private MainViewModel? Main => this.FindAncestorOfType<Window>()?.DataContext as MainViewModel;

    public void FocusList()
    {
        Files.Focus(NavigationMethod.Tab);
        ScrollCursorIntoView();
    }

    public void ScrollCursorIntoView()
    {
        if (Vm is { CursorIndex: >= 0 } vm && vm.CursorIndex < vm.Rows.Count)
            Files.ScrollIntoView(vm.CursorIndex);
    }

    public void FocusPathEditor() =>
        Dispatcher.UIThread.Post(() =>
        {
            PathBox.Focus();
            PathBox.SelectAll();
        }, DispatcherPriority.Input);

    private void ActivateSelf()
    {
        if (Vm is { } vm)
            Main?.Activate(vm);
    }

    private void OnFilesGotFocus(object? sender, FocusChangedEventArgs e) => ActivateSelf();

    private void OnFilesDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Main is { } main)
            _ = main.ExecuteAsync(Input.CommandIds.PanelOpen);
    }

    private void OnFilesSizeChanged(object? sender, SizeChangedEventArgs e) => UpdatePageSize();

    /// <summary>Rows that fit: PageUp/PageDown step, and in the brief view the rows of one column (Left/Right).</summary>
    private void UpdatePageSize()
    {
        if (Vm is not { } vm)
            return;
        var first = Files.ContainerFromIndex(0)?.Bounds;
        var row = first?.Height is > 0 and var h ? h : RowHeight;
        if (vm.IsThumbnails)
        {
            var tile = first?.Width is > 0 and var w ? w : TileWidth + 12;
            vm.TilesPerRow = Math.Max(1, (int)(Files.Bounds.Width / tile));
            vm.PageSize = vm.TilesPerRow * Math.Max(1, (int)(Files.Bounds.Height / row));
            return;
        }
        vm.PageSize = Math.Max(1, (int)(Files.Bounds.Height / row));
    }

    private async void OnPathBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.CancelEditPath();
            FocusList();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            try
            {
                await vm.CommitPathAsync();
            }
            catch (ArgumentException)
            {
                // invalid path text: keep the panel where it is
            }
            FocusList();
        }
    }

    private void OnPathBoxLostFocus(object? sender, RoutedEventArgs e) => Vm?.CancelEditPath();
}
