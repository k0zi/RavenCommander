using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using Location = RavenCommander.Core.Locations.Location;
using RavenCommander.Core.Operations;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    [AvaloniaFact, Requirement("P04")]
    public void Quick_view_and_info_follow_the_cursor_on_the_other_side()
    {
        var dir = Directory.CreateDirectory(P("qv")).FullName;
        File.WriteAllText(P("qv", "a.txt"), "hello quick view");
        File.WriteAllBytes(P("qv", "b.bin"), [0, 1, 2, 0x41, 0xFF]);
        var (w, vm, _) = Open(dir, dir);
        CursorTo(w, vm.Left, "a.txt");

        Press(w, Key.Q, RawInputModifiers.Control);
        var preview = vm.RightSide.Preview;
        Assert.NotNull(preview);
        WaitUntil(() => preview.Text.Contains("hello quick view", StringComparison.Ordinal));
        Assert.False(w.FindControl<Views.PanelSideView>("RightSideView")!.PanelView.IsVisible);

        CursorTo(w, vm.Left, "b.bin");
        WaitUntil(() => preview.Title == "b.bin");
        Assert.StartsWith("00000000  00 01 02 41 FF", preview.Text, StringComparison.Ordinal);

        // the information panel replaces the quick view
        Press(w, Key.I, RawInputModifiers.Control | RawInputModifiers.Shift);
        var info = vm.RightSide.Preview!;
        Assert.Equal(PreviewMode.Info, info.Mode);
        WaitUntil(() => info.Text.Contains("Permissions: -rw", StringComparison.Ordinal));
        Assert.Contains("Free space:", info.Text, StringComparison.Ordinal);

        // Tab closes it instead of moving into it
        Press(w, Key.Tab);
        Assert.Null(vm.RightSide.Preview);
        Assert.True(vm.Left.IsActive);
        w.Close();
    }

    [AvaloniaFact, Requirement("P06")]
    public void View_filter_and_color_rules()
    {
        var dir = Directory.CreateDirectory(P("vf")).FullName;
        Directory.CreateDirectory(P("vf", "sub"));
        File.WriteAllText(P("vf", "pack.zip"), "");
        File.WriteAllText(P("vf", "plain.txt"), "");
        var (w, vm, dialogs) = Open(dir, dir);

        var zip = vm.Left.Rows.Single(r => r.Item.Name.Display == "pack.zip");
        Assert.NotNull(zip.RuleBrush);
        var cell = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "pack");
        Assert.Equal(Color.Parse("#B05FC9"), Assert.IsAssignableFrom<ISolidColorBrush>(cell.Foreground).Color);
        var plain = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "plain");
        Assert.NotNull(plain.Foreground); // no rule: the theme color, not "nothing"
        Assert.NotEqual(Color.Parse("#B05FC9"), (plain.Foreground as ISolidColorBrush)?.Color);

        dialogs.Choices.Enqueue(_ => 1); // only files
        Press(w, Key.F12, RawInputModifiers.Control);
        Assert.Equal(["pack.zip", "plain.txt"], Names(vm.Left));
        dialogs.Choices.Enqueue(_ => 2); // mask
        dialogs.Prompts.Enqueue("*.*|*.zip");
        Press(w, Key.F12, RawInputModifiers.Control);
        Assert.Equal(["sub", "plain.txt"], Names(vm.Left));
        Assert.Contains("view: *.*|*.zip", vm.Left.StatusText, StringComparison.Ordinal);
        Press(w, Key.F10, RawInputModifiers.Control);
        Assert.Equal(3, Names(vm.Left).Length);
        w.Close();
    }

    [AvaloniaFact, Requirement("P02")]
    public void Directory_tree_jumps_into_a_nested_directory()
    {
        var dir = Directory.CreateDirectory(P("tree")).FullName;
        Directory.CreateDirectory(P("tree", "a", "deep", "deeper"));
        Directory.CreateDirectory(P("tree", "b"));
        var (w, vm, dialogs) = Open(dir, dir);
        dialogs.Choices.Enqueue(items => items.ToList().FindIndex(i => i.Trim() == "deep"));
        Press(w, Key.F10, RawInputModifiers.Alt);
        WaitUntil(() => vm.Left.Location.DisplayPath == P("tree", "a", "deep") && !vm.Left.Model.IsLoading);
        var items = dialogs.ChoiceLists[^1];
        var self = items.ToList().FindIndex(i => i.Trim() == "tree");
        Assert.Equal(items[self].Length - items[self].TrimStart().Length + 2, items[self + 1].Length - items[self + 1].TrimStart().Length);
        Assert.Contains(items, i => i.Trim() == "deeper");
        w.Close();
    }

    [AvaloniaFact, Requirement("F04")]
    public void Trash_items_can_be_restored()
    {
        var dir = Directory.CreateDirectory(P("tr")).FullName;
        File.WriteAllText(P("tr", "keep.txt"), "k");
        var (w, vm, dialogs) = Open(dir, dir);
        CursorTo(w, vm.Left, "keep.txt");
        dialogs.Confirms.Enqueue(true);
        PressAndFinish(w, vm, Key.F8);
        Assert.False(File.Exists(P("tr", "keep.txt")));

        dialogs.Choices.Enqueue(items => 0);
        dialogs.Choices.Enqueue(_ => 0); // restore
        Press(w, Key.K, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => vm.Left.Rows.Any(r => r.Item.Name.Display == "keep.txt"));
        Assert.Equal("k", File.ReadAllText(P("tr", "keep.txt")));
        Assert.Contains("keep.txt", dialogs.ChoiceLists[0][0], StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(P("Trash", "info")));
        w.Close();
    }

    [AvaloniaFact, Requirement("F03")]
    public void Interrupted_jobs_are_offered_for_resuming()
    {
        var src = Directory.CreateDirectory(P("rs")).FullName;
        var dst = Directory.CreateDirectory(P("rd")).FullName;
        File.WriteAllText(P("rs", "1.txt"), "1");
        File.WriteAllText(P("rs", "2.txt"), "2");
        var journal = new JobJournal(P("state", "jobs"));
        var plan = OperationPlan.Copy([new FileRef(Location.LocalFromPath(src), FileName.FromString("1.txt")),
            new FileRef(Location.LocalFromPath(src), FileName.FromString("2.txt"))], Location.LocalFromPath(dst));
        Assert.NotNull(journal.Save(plan, "Másolás: 2 elem", pid: int.MaxValue)); // a process that is gone
        // opening the window asks at once
        var (w, vm, dialogs) = Open(src, dst, d => d.Confirms.Enqueue(true));
        WaitUntil(() => vm.Right.Rows.Count(r => !r.Item.IsParentLink) == 2 && Directory.GetFiles(P("state", "jobs")).Length == 0);
        Assert.Contains("Interrupted jobs", dialogs.Asked);
        Assert.Equal(["1.txt", "2.txt"], Names(vm.Right));
        Assert.Empty(journal.LoadInterrupted());
        Assert.Empty(Directory.GetFiles(P("state", "jobs")));
        w.Close();
    }

    [AvaloniaFact, Requirement("F03")]
    public void Speed_limit_is_set_for_every_copy()
    {
        var dir = Directory.CreateDirectory(P("sl")).FullName;
        var (w, vm, dialogs) = Open(dir, dir);
        dialogs.Prompts.Enqueue("2,5");
        Press(w, Key.B, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal((long)(2.5 * 1024 * 1024), vm.Operations.RateLimiter.BytesPerSecond);
        dialogs.Prompts.Enqueue("0");
        Press(w, Key.B, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(0, vm.Operations.RateLimiter.BytesPerSecond);
        w.Close();
    }

    [AvaloniaFact, Requirement("P04")]
    public void Brief_view_moves_by_columns_and_columns_can_be_switched()
    {
        var dir = Directory.CreateDirectory(P("brief")).FullName;
        for (var i = 0; i < 80; i++)
            File.WriteAllText(P("brief", $"f{i:D2}.txt"), "");
        var (w, vm, dialogs) = Open(dir, dir);
        var list = w.FindControl<Views.PanelSideView>("LeftSideView")!.PanelView.FindControl<ListBox>("Files")!;

        Press(w, Key.F1, RawInputModifiers.Control);
        Assert.True(vm.Left.IsBrief);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        vm.Left.Model.SetCursor(0);
        var start = list.ContainerFromIndex(0)!.Bounds;
        Press(w, Key.Right);
        w.UpdateLayout();
        var index = vm.Left.CursorIndex;
        Assert.True(index > 1);
        var next = list.ContainerFromIndex(index)!.Bounds;
        Assert.Equal(start.Y, next.Y); // same row,
        Assert.True(next.X > start.X);  // next column
        Press(w, Key.Left);
        Assert.Equal(0, vm.Left.CursorIndex);

        // a new tab keeps the view; Ctrl+F2 returns to the details
        Press(w, Key.T, RawInputModifiers.Control);
        WaitUntil(() => vm.LeftSide.Tabs.Count == 2 && !vm.Left.Model.IsLoading);
        Assert.True(vm.Left.IsBrief);
        Press(w, Key.F2, RawInputModifiers.Control);
        Assert.False(vm.Left.IsBrief);
        var before = vm.Left.CursorIndex;
        Press(w, Key.Right); // no column movement in the detailed view
        Assert.Equal(before, vm.Left.CursorIndex);

        dialogs.Choices.Enqueue(items => items.ToList().FindIndex(i => i.EndsWith("Permissions", StringComparison.Ordinal)));
        Press(w, Key.F2, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(vm.Left.ShowMode);
        dialogs.Choices.Enqueue(items => items.ToList().FindIndex(i => i.EndsWith("Size", StringComparison.Ordinal)));
        Press(w, Key.F2, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.False(vm.Left.ShowSize);
        Assert.StartsWith("✓", dialogs.ChoiceLists[^1][3], StringComparison.Ordinal);
        w.UpdateLayout();
        var modeCell = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "-rw-rw-r--" || t.Text == "-rw-r--r--");
        Assert.True(modeCell.IsEffectivelyVisible);
        w.Close();
    }

    [AvaloniaFact, Requirement("P07")]
    public void Selection_is_saved_and_loaded()
    {
        var dir = Directory.CreateDirectory(P("sel")).FullName;
        foreach (var n in new[] { "a.txt", "b.txt", "c.md" })
            File.WriteAllText(P("sel", n), "");
        var (w, vm, dialogs) = Open(dir, dir);
        vm.Left.Model.Select([FileName.FromString("a.txt"), FileName.FromString("c.md")]);
        dialogs.Prompts.Enqueue(P("saved.txt"));
        Press(w, Key.Subtract, RawInputModifiers.Control | RawInputModifiers.Shift);
        // the file may exist before its content is written (atomic replace or not)
        WaitUntil(() => File.Exists(P("saved.txt")) && File.ReadAllText(P("saved.txt")).Length > 0);
        Assert.Equal("a.txt\nc.md\n", File.ReadAllText(P("saved.txt")));

        vm.Left.Model.ClearSelection();
        File.AppendAllText(P("saved.txt"), "missing.txt\n");
        dialogs.Prompts.Enqueue(P("saved.txt"));
        Press(w, Key.Add, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => vm.Left.Model.Selection.Count == 2);
        Assert.Equal(["a.txt", "c.md"], vm.Left.Model.Selection.Select(n => n.Display).Order());
        w.Close();
    }

    [AvaloniaFact, Requirement("P05")]
    public void Columns_are_resized_and_moved_with_the_mouse()
    {
        var dir = Directory.CreateDirectory(P("cols")).FullName;
        File.WriteAllText(P("cols", "file.txt"), "x");
        var (w, vm, _) = Open(dir, dir);
        var view = w.FindControl<Views.PanelSideView>("LeftSideView")!.PanelView;
        var header = view.FindControl<Views.ColumnsPanel>("Header")!;
        w.UpdateLayout();
        Avalonia.Point Center(Control c) => c.TranslatePoint(new Avalonia.Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
        Control HeaderOf(string tag) => header.GetVisualDescendants().OfType<Control>().First(c => c is Button && Equals(c.Tag, tag));
        Control ThumbOf(string tag) => header.GetVisualDescendants().OfType<Control>().First(c => c is Avalonia.Controls.Primitives.Thumb && Equals(c.Tag, tag));

        // drag the right edge of the size column 40 px to the right
        var width = vm.Left.Columns[PanelColumn.Size].Width;
        var edge = Center(ThumbOf("Size"));
        w.MouseDown(edge, Avalonia.Input.MouseButton.Left);
        w.MouseMove(edge + new Avalonia.Point(20, 0));
        w.MouseMove(edge + new Avalonia.Point(40, 0));
        w.MouseUp(edge + new Avalonia.Point(40, 0), Avalonia.Input.MouseButton.Left);
        Assert.InRange(vm.Left.Columns[PanelColumn.Size].Width, width + 30, width + 50);

        // drag the date header onto the size column: they swap, and nothing gets sorted
        var sort = vm.Left.Model.Sort;
        var date = Center(HeaderOf("Date"));
        w.MouseDown(date, Avalonia.Input.MouseButton.Left);
        for (var dx = 10; dx <= 120; dx += 10)
            w.MouseMove(date - new Avalonia.Point(dx, 0), RawInputModifiers.LeftMouseButton);
        w.MouseUp(date - new Avalonia.Point(120, 0), Avalonia.Input.MouseButton.Left);
        Assert.Equal([PanelColumn.Extension, PanelColumn.Date, PanelColumn.Size],
            vm.Left.Columns.Columns.Where(c => c.Visible).Select(c => c.Kind));
        Assert.Equal(sort, vm.Left.Model.Sort);

        // the cells follow the header
        w.UpdateLayout();
        var sizeCell = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "1" && t.FindAncestorOfType<Views.ColumnsPanel>() != header);
        var dateCell = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == vm.Left.Rows.Single(r => r.Item.Name.Display == "file.txt").DateText);
        Assert.True(dateCell.Bounds.X < sizeCell.Bounds.X);
        Assert.Equal(vm.Left.Columns[PanelColumn.Size].Width, sizeCell.Bounds.Width);

        // a plain click still sorts
        var ext = Center(HeaderOf("Extension"));
        w.MouseDown(ext, Avalonia.Input.MouseButton.Left);
        w.MouseUp(ext, Avalonia.Input.MouseButton.Left);
        Assert.Equal(Core.Panels.PanelSortKey.Extension, vm.Left.Model.Sort.Key);
        w.Close();
    }

    [AvaloniaFact, Requirement("P04")]
    public void Tree_panel_follows_and_drives_the_active_panel()
    {
        var dir = Directory.CreateDirectory(P("tp")).FullName;
        Directory.CreateDirectory(P("tp", "one", "inner"));
        Directory.CreateDirectory(P("tp", "two"));
        var (w, vm, _) = Open(dir, dir);

        Press(w, Key.F8, RawInputModifiers.Control);
        var tree = vm.RightSide.Tree;
        Assert.NotNull(tree);
        WaitUntil(() => tree.Selected?.Location.DisplayPath == dir);

        // the tree follows the panel
        _ = vm.Left.NavigateAsync(Location.LocalFromPath(P("tp", "one", "inner")));
        WaitUntil(() => tree.Selected?.Location.DisplayPath == P("tp", "one", "inner"));

        // Tab moves into the tree; choosing a directory there opens it in the active panel
        Press(w, Key.Tab);
        Assert.True(vm.Left.IsActive);
        var focused = Avalonia.Controls.TopLevel.GetTopLevel(w)!.FocusManager!.GetFocusedElement() as Avalonia.Visual;
        Assert.NotNull(focused?.FindAncestorOfType<Views.TreePanelView>(includeSelf: true));
        Press(w, Key.Left); // collapse "inner"? it has no children: goes to its parent "one"
        WaitUntil(() => vm.Left.Location.DisplayPath == P("tp", "one") && !vm.Left.Model.IsLoading);
        // select "two" through the model, as a click would
        var tp = FindNode(tree.Roots[0], dir)!;
        tree.Selected = tp.Children.First(c => c.Name == "two");
        WaitUntil(() => vm.Left.Location.DisplayPath == P("tp", "two") && !vm.Left.Model.IsLoading);

        // typing in the tree does not reach the panel's quick search; Esc closes the tree
        w.KeyTextInput("x");
        Assert.False(vm.Left.IsQuickSearching);
        Press(w, Key.Escape);
        Assert.Null(vm.RightSide.Tree);
        Assert.True(vm.RightSide.ShowsList);
        w.Close();
    }

    private static DirectoryNode? FindNode(DirectoryNode node, string path) =>
        node.Location.DisplayPath == path ? node : node.Children.Select(c => FindNode(c, path)).FirstOrDefault(n => n != null);
}
