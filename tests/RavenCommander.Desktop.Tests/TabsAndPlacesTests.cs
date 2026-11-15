using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using RavenCommander.Core;
using RavenCommander.Core.Panels;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    [AvaloniaFact, Requirement("P03")]
    public void Tabs_open_close_reopen_and_a_locked_tab_opens_targets_in_a_new_tab()
    {
        var left = Directory.CreateDirectory(P("t")).FullName;
        Directory.CreateDirectory(P("t", "sub"));
        var (w, vm, _) = Open(left, left);
        var side = vm.LeftSide;
        Assert.False(side.HasMultipleTabs);

        Press(w, Key.T, RawInputModifiers.Control);
        WaitUntil(() => side.Tabs.Count == 2 && !vm.Left.Model.IsLoading);
        Assert.Equal(1, side.Tabs.IndexOf(vm.Left));
        Assert.True(vm.Left.IsActive);
        Assert.False(side.Tabs[0].IsActive);

        // lock the new tab: entering "sub" opens a third tab, this one stays
        Press(w, Key.L, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(TabLock.Locked, vm.Left.Model.Lock);
        Assert.StartsWith("*", vm.Left.TabTitle, StringComparison.Ordinal);
        var locked = vm.Left;
        CursorTo(w, vm.Left, "sub");
        Press(w, Key.Enter);
        WaitUntil(() => side.Tabs.Count == 3 && vm.Left.Location.DisplayPath.EndsWith("/sub", StringComparison.Ordinal) && !vm.Left.Model.IsLoading);
        Assert.Equal(left, locked.Location.DisplayPath);

        // Ctrl+Tab cycles, Ctrl+W closes, Ctrl+Shift+T brings it back
        Press(w, Key.Tab, RawInputModifiers.Control);
        Assert.Equal(0, side.Tabs.IndexOf(vm.Left));
        Press(w, Key.W, RawInputModifiers.Control);
        Assert.Equal(2, side.Tabs.Count);
        Press(w, Key.T, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => side.Tabs.Count == 3 && !vm.Left.Model.IsLoading);
        Assert.Equal(left, vm.Left.Location.DisplayPath);
        w.Close();
    }

    [AvaloniaFact, Requirement("P03")]
    public void Tab_sets_are_saved_and_loaded()
    {
        var a = Directory.CreateDirectory(P("a")).FullName;
        var b = Directory.CreateDirectory(P("b")).FullName;
        var (w, vm, dialogs) = Open(a, b);
        vm.LeftSide.OpenTabAsync(Core.Locations.Location.LocalFromPath(b));
        WaitUntil(() => vm.LeftSide.Tabs.Count == 2 && !vm.Left.Model.IsLoading);
        dialogs.Prompts.Enqueue("set1");
        Press(w, Key.S, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(File.Exists(P("config", "tabsets", "set1.json")));

        Press(w, Key.W, RawInputModifiers.Control);
        Assert.Single(vm.LeftSide.Tabs);
        dialogs.Choices.Enqueue(items => items.ToList().IndexOf("set1"));
        Press(w, Key.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => vm.LeftSide.Tabs.Count == 2 && vm.LeftSide.Tabs.All(t => !t.Model.IsLoading));
        Assert.Equal([a, b], vm.LeftSide.Tabs.Select(t => t.Location.DisplayPath));
        Assert.Equal(b, vm.Left.Location.DisplayPath);
        w.Close();
    }

    [AvaloniaFact, Requirement("P06")]
    public void Typing_jumps_to_a_match_and_filter_mode_hides_the_rest()
    {
        var dir = Directory.CreateDirectory(P("q")).FullName;
        foreach (var n in new[] { "alpha.txt", "beta.txt", "bravo.md", "charlie" })
            File.WriteAllText(Path.Combine(dir, n), "");
        var (w, vm, _) = Open(dir, dir);

        w.KeyTextInput("br");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("bravo.md", vm.Left.Model.CurrentItem?.Name.Display);
        Assert.Equal("Search: br", vm.Left.QuickSearchCaption);
        Press(w, Key.Escape);
        Assert.False(vm.Left.IsQuickSearching);

        Press(w, Key.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        w.KeyTextInput("txt");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["..", "alpha.txt", "beta.txt"], vm.Left.Rows.Select(r => r.Item.Name.Display));
        Press(w, Key.Back);
        Assert.Equal("tx", vm.Left.Model.Filter);
        Press(w, Key.Escape);
        Assert.Equal(5, vm.Left.Rows.Count);
        w.Close();
    }

    [AvaloniaFact, Requirement("F05")]
    public void Properties_apply_only_the_changed_bits_recursively()
    {
        var dir = Directory.CreateDirectory(P("props")).FullName;
        Directory.CreateDirectory(P("props", "d", "inner"));
        File.WriteAllText(P("props", "d", "inner", "f"), "");
        File.SetUnixFileMode(P("props", "d", "inner", "f"), (UnixFileMode)0x1A4); // 0644
        File.SetUnixFileMode(P("props", "d"), (UnixFileMode)0x1ED);          // 0755 (independent of the umask)
        File.SetUnixFileMode(P("props", "d", "inner"), (UnixFileMode)0x1ED);
        var (w, vm, dialogs) = Open(dir, dir);
        CursorTo(w, vm.Left, "d");
        dialogs.OnProperties = p =>
        {
            if (p.OctalText != "0755")
                return false;
            p.Bits[5].Value = false; // group x off
            p.Bits[8].Value = false; // other x off
            p.Recursive = true;
            return true;
        };

        var report = PressAndFinish(w, vm, Key.Enter, RawInputModifiers.Alt);
        Assert.Empty(report.Failures);

        Assert.Equal((UnixFileMode)0x1E4, File.GetUnixFileMode(P("props", "d")));          // 0755 → 0744
        Assert.Equal((UnixFileMode)0x1E4, File.GetUnixFileMode(P("props", "d", "inner"))); // 0744
        Assert.Equal((UnixFileMode)0x1A4, File.GetUnixFileMode(P("props", "d", "inner", "f"))); // untouched: no x to clear
        w.Close();
    }

    [AvaloniaFact, Requirement("F06")]
    public void Creates_relative_symlinks_and_retargets_them()
    {
        var left = Directory.CreateDirectory(P("src")).FullName;
        var right = Directory.CreateDirectory(P("links")).FullName;
        File.WriteAllText(P("src", "target.txt"), "t");
        File.WriteAllText(P("src", "other.txt"), "o");
        var (w, vm, dialogs) = Open(left, right);
        CursorTo(w, vm.Left, "target.txt");
        dialogs.OptionPrompts.Enqueue((right + "/lnk", true));

        Press(w, Key.F5, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => vm.Right.Rows.Any(r => r.Item.Name.Display == "lnk"));
        Assert.Equal("../src/target.txt", new FileInfo(P("links", "lnk")).LinkTarget);
        Assert.Equal("t", File.ReadAllText(P("links", "lnk")));

        Press(w, Key.Tab);
        CursorTo(w, vm.Right, "lnk");
        dialogs.Prompts.Enqueue("../src/other.txt");
        Press(w, Key.F6, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => vm.Right.Model.CurrentItem?.Entry.LinkTarget is { } t && System.Text.Encoding.UTF8.GetString(t) == "../src/other.txt");
        Assert.Equal("o", File.ReadAllText(P("links", "lnk")));
        Assert.Single(Directory.GetFileSystemEntries(right)); // no temporary link left behind
        w.Close();
    }

    [AvaloniaFact, Requirement("P08"), Requirement("P02")]
    public void Hotlist_adds_and_jumps_and_history_list_navigates()
    {
        var a = Directory.CreateDirectory(P("fav")).FullName;
        var b = Directory.CreateDirectory(P("other")).FullName;
        var (w, vm, dialogs) = Open(a, b);
        dialogs.Choices.Enqueue(items => items.Count - 1); // "+ add current"
        dialogs.Prompts.Enqueue("Munka/fav");
        Press(w, Key.D, RawInputModifiers.Control);
        Assert.True(File.Exists(P("config", "hotlist.json")));
        Assert.Equal("Munka", vm.Settings.LoadHotlist().Single().Group);

        _ = vm.Left.NavigateAsync(Core.Locations.Location.LocalFromPath(b));
        WaitUntil(() => vm.Left.Location.DisplayPath == b && !vm.Left.Model.IsLoading);
        dialogs.Choices.Enqueue(_ => 0);
        Press(w, Key.D, RawInputModifiers.Control);
        WaitUntil(() => vm.Left.Location.DisplayPath == a && !vm.Left.Model.IsLoading);
        Assert.StartsWith("Munka ▸ fav", dialogs.ChoiceLists[^1][0], StringComparison.Ordinal);

        dialogs.Choices.Enqueue(items => items.ToList().FindIndex(i => i.EndsWith(b, StringComparison.Ordinal)));
        Press(w, Key.Down, RawInputModifiers.Alt);
        WaitUntil(() => vm.Left.Location.DisplayPath == b && !vm.Left.Model.IsLoading);
        w.Close();
    }

    [AvaloniaFact, Requirement("P01")]
    public void Layout_switches_between_side_by_side_stacked_and_single()
    {
        var a = Directory.CreateDirectory(P("la")).FullName;
        var (w, vm, _) = Open(a, a);
        var left = w.FindControl<Views.PanelSideView>("LeftSideView")!;
        var right = w.FindControl<Views.PanelSideView>("RightSideView")!;
        Press(w, Key.H, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(vm.IsStacked);
        Assert.Equal(2, Avalonia.Controls.Grid.GetRow(right));
        Press(w, Key.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(left.IsVisible);
        Assert.False(right.IsVisible);
        Press(w, Key.Tab); // the other side takes the only place
        Assert.False(left.IsVisible);
        Assert.True(right.IsVisible);
        w.Close();
    }
}
