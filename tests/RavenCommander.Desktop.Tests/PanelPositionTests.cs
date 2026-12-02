using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RavenCommander.Core;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Desktop.Views;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    private static ScrollViewer ScrollerOf(MainWindow w, PanelViewModel panel) =>
        w.GetVisualDescendants().OfType<PanelView>().First(v => ReferenceEquals(v.DataContext, panel))
            .GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Files")
            .FindDescendantOfType<ScrollViewer>()!;

    private (MainWindow Window, MainViewModel Vm, FakeDialogs Dialogs) OpenWithManyFiles(int count)
    {
        var left = Directory.CreateDirectory(P("many")).FullName;
        var right = Directory.CreateDirectory(P("other")).FullName;
        for (var i = 0; i < count; i++)
            File.WriteAllText(P("many", $"f{i:D3}.txt"), "x");
        return Open(left, right);
    }

    [AvaloniaFact, Requirement("P08"), Requirement("F04")]
    public void Deleting_a_file_keeps_the_scroll_position_and_the_cursor_row()
    {
        var (w, vm, dialogs) = OpenWithManyFiles(200);
        CursorTo(w, vm.Left, "f100.txt");
        var index = vm.Left.CursorIndex;
        WaitUntil(() => ScrollerOf(w, vm.Left).Offset.Y > 0);
        var before = ScrollerOf(w, vm.Left).Offset;

        dialogs.Confirms.Enqueue(true);
        PressAndFinish(w, vm, Key.Delete, RawInputModifiers.Shift);
        WaitUntil(() => vm.Left.Rows.All(r => r.Item.Name.Display != "f100.txt"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(index, vm.Left.CursorIndex);
        Assert.Equal("f101.txt", vm.Left.Model.CurrentItem?.Name.Display);
        Assert.Equal(before, ScrollerOf(w, vm.Left).Offset);
    }

    [AvaloniaFact, Requirement("P07")]
    public void Shift_and_cursor_keys_mark_several_files()
    {
        var (w, vm, _) = OpenWithManyFiles(10);
        CursorTo(w, vm.Left, "f002.txt");
        Press(w, Key.Down, RawInputModifiers.Shift);
        Press(w, Key.Down, RawInputModifiers.Shift);
        Press(w, Key.Down, RawInputModifiers.Shift);
        Assert.Equal(["f002.txt", "f003.txt", "f004.txt"], vm.Left.Model.Selection.Select(n => n.Display).Order());
        Assert.Equal("f005.txt", vm.Left.Model.CurrentItem?.Name.Display);
        Assert.True(vm.Left.Rows.Single(r => r.Item.Name.Display == "f003.txt").IsMarked);

        // Shift released, then Shift+End from a marked file unmarks to the end
        CursorTo(w, vm.Left, "f003.txt");
        Press(w, Key.End, RawInputModifiers.Shift);
        Assert.Equal(["f002.txt"], vm.Left.Model.Selection.Select(n => n.Display));
    }

    private static void Click(MainWindow w, PanelViewModel panel, string name, RawInputModifiers mods)
    {
        var list = w.GetVisualDescendants().OfType<PanelView>().First(v => ReferenceEquals(v.DataContext, panel))
            .GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Files");
        var index = panel.Rows.ToList().FindIndex(r => r.Item.Name.Display == name);
        var item = list.ContainerFromIndex(index)!;
        var point = item.TranslatePoint(new Point(20, item.Bounds.Height / 2), w)!.Value;
        w.MouseDown(point, MouseButton.Left, mods);
        w.MouseUp(point, MouseButton.Left, mods);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact, Requirement("P07")]
    public void Ctrl_click_toggles_and_shift_click_marks_a_range()
    {
        var (w, vm, _) = OpenWithManyFiles(10);
        Click(w, vm.Left, "f001.txt", RawInputModifiers.Control);
        Click(w, vm.Left, "f003.txt", RawInputModifiers.Control);
        Assert.Equal(["f001.txt", "f003.txt"], vm.Left.Model.Selection.Select(n => n.Display).Order());
        Assert.Equal("f003.txt", vm.Left.Model.CurrentItem?.Name.Display);

        Click(w, vm.Left, "f001.txt", RawInputModifiers.Control); // toggles off, the cursor goes there
        Assert.Equal(["f003.txt"], vm.Left.Model.Selection.Select(n => n.Display));
        Click(w, vm.Left, "f006.txt", RawInputModifiers.Shift);   // from the cursor: f001 … f006
        Assert.Equal(["f001.txt", "f002.txt", "f003.txt", "f004.txt", "f005.txt", "f006.txt"], vm.Left.Model.Selection.Select(n => n.Display).Order());
        Assert.Equal("f006.txt", vm.Left.Model.CurrentItem?.Name.Display);
        Assert.Equal(vm.Left.CursorIndex, w.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Files" && l.DataContext == vm.Left).SelectedIndex);
    }
}
