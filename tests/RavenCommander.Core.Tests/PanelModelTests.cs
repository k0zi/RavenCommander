using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tests;

public class PanelModelTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly FakeProvider _fake = new();
    private readonly object _uiLock = new();

    private PanelModel CreatePanel(string start = "/")
    {
        var registry = new ProviderRegistry();
        registry.Register(_fake);
        // stand-in for the UI dispatcher: runs posted actions serialized
        return new PanelModel(registry, a =>
        {
            lock (_uiLock)
                a();
        }, Location.LocalFromPath(start));
    }

    private static string[] Names(PanelModel p) => p.Items.Select(i => i.Name.Display).ToArray();

    [Fact, Requirement("M0")]
    public async Task Lists_with_parent_link_and_directories_first()
    {
        _fake.AddDir("/home", "b.txt", "a/", "C.txt", "z/");
        using var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath("/home")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(["..", "a", "z", "b.txt", "C.txt"], Names(panel));
        Assert.True(panel.Items[0].IsParentLink);
        Assert.Equal(0, panel.CursorIndex);
        Assert.Equal(40, panel.Space?.Available);
    }

    [Fact, Requirement("M0")]
    public async Task Root_has_no_parent_link()
    {
        _fake.AddDir("/", "home/");
        using var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath("/")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(["home"], Names(panel));
    }

    [Fact, Requirement("M0")]
    public async Task Late_result_of_superseded_navigation_is_dropped()
    {
        _fake.AddDir("/slow", "old.txt");
        _fake.AddDir("/fast", "new.txt");
        var gate = _fake.Gate("/slow");
        using var panel = CreatePanel();

        var slow = panel.NavigateAsync(Location.LocalFromPath("/slow"));
        await panel.NavigateAsync(Location.LocalFromPath("/fast")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("/fast", panel.Location.DisplayPath);

        gate.SetResult(); // the slow listing finishes after the user already moved on
        await slow.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("/fast", panel.Location.DisplayPath);
        Assert.Equal(["..", "new.txt"], Names(panel));
        Assert.False(panel.IsLoading);
    }

    [Fact, Requirement("M0")]
    public async Task Failed_listing_keeps_the_previous_panel_and_reports_the_error()
    {
        _fake.AddDir("/ok", "x");
        _fake.AddDir("/denied", "secret");
        _fake.Failing.Add(Location.LocalFromPath("/denied"));
        using var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath("/ok")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await panel.NavigateAsync(Location.LocalFromPath("/denied")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("/ok", panel.Location.DisplayPath);
        Assert.Equal(["..", "x"], Names(panel));
        Assert.Contains("denied", panel.Error);
    }

    [Fact, Requirement("P08")]
    public async Task Going_up_puts_the_cursor_on_the_directory_we_came_from()
    {
        _fake.AddDir("/p", "a/", "b/", "c/");
        _fake.AddDir("/p/b", "inner");
        using var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath("/p")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        panel.SetCursor(2); // "b"
        Assert.Null(await panel.ActivateCurrentAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken));
        Assert.Equal("/p/b", panel.Location.DisplayPath);
        await panel.NavigateUpAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("/p", panel.Location.DisplayPath);
        Assert.Equal("b", panel.CurrentItem?.Name.Display);
    }

    [Fact, Requirement("P07")]
    public async Task Selection_is_separate_from_cursor_and_defines_operation_sources()
    {
        _fake.AddDir("/s", "a", "b", "c");
        using var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath("/s")).WaitAsync(Timeout, TestContext.Current.CancellationToken);

        panel.SetCursor(2); // "b"
        Assert.Equal(["b"], panel.GetOperationSources().Select(r => r.Name.Display));

        panel.SetCursor(0); // ".." cannot be selected
        panel.ToggleSelectionAndAdvance();
        Assert.Empty(panel.Selection);
        Assert.Equal(1, panel.CursorIndex);

        panel.ToggleSelectionAndAdvance(); // a
        panel.ToggleSelectionAndAdvance(); // b
        Assert.Equal(3, panel.CursorIndex);
        Assert.Equal(["a", "b"], panel.GetOperationSources().Select(r => r.Name.Display));
        Assert.Equal(2, panel.SelectedBytes);
    }

    [Fact, Requirement("P07")]
    public async Task Cursor_is_clamped()
    {
        _fake.AddDir("/c", "a", "b");
        using var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath("/c")).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        panel.SetCursor(int.MaxValue);
        Assert.Equal(2, panel.CursorIndex);
        panel.MoveCursor(-100);
        Assert.Equal(0, panel.CursorIndex);
    }

    [Fact, Requirement("P08")]
    public async Task Reload_keeps_cursor_and_selection_by_name()
    {
        _fake.AddDir("/r", "a", "b", "c");
        using var panel = CreatePanel();
        var loc = Location.LocalFromPath("/r");
        await panel.NavigateAsync(loc).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        panel.SetCursor(2);
        panel.ToggleSelectionAndAdvance(); // marks b, cursor → c
        _fake.AddDir("/r", "0", "a", "b", "c");
        await panel.ReloadAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("c", panel.CurrentItem?.Name.Display);
        Assert.Equal(["b"], panel.Selection.Select(n => n.Display));
    }

    private async Task<PanelModel> OpenAsync(string path, params string[] names)
    {
        _fake.AddDir(path, names);
        var panel = CreatePanel();
        await panel.NavigateAsync(Location.LocalFromPath(path)).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        return panel;
    }

    private static string[] Marked(PanelModel p) => p.Items.Where(p.IsSelected).Select(i => i.Name.Display).ToArray();

    [Fact, Requirement("P08")]
    public async Task Deleting_the_cursor_item_keeps_the_cursor_in_place()
    {
        using var panel = await OpenAsync("/d", "a", "b", "c", "d");
        panel.SetCursorTo(FileName.FromString("b")); // index 2
        _fake.AddDir("/d", "a", "c", "d");
        await panel.ReloadAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(2, panel.CursorIndex);
        Assert.Equal("c", panel.CurrentItem?.Name.Display);

        panel.SetCursor(int.MaxValue); // the last item goes: the cursor stays on the new last one
        _fake.AddDir("/d", "a", "c");
        await panel.ReloadAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("c", panel.CurrentItem?.Name.Display);
    }

    [Fact, Requirement("P08")]
    public async Task Deleting_several_items_puts_the_cursor_on_the_next_survivor()
    {
        using var panel = await OpenAsync("/m", "a", "b", "c", "d", "e");
        panel.SetCursorTo(FileName.FromString("b"));
        _fake.AddDir("/m", "a", "e"); // b, c, d moved away
        await panel.ReloadAsync().WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("e", panel.CurrentItem?.Name.Display);
    }

    [Fact, Requirement("P07")]
    public async Task Shift_moves_mark_what_the_cursor_passes_and_reversing_does_not_undo()
    {
        using var panel = await OpenAsync("/p", "a", "b", "c", "d", "e");
        panel.SetCursorTo(FileName.FromString("b"));
        panel.MarkAndMove(1);
        panel.MarkAndMove(1);
        panel.MarkAndMove(1);
        Assert.Equal(["b", "c", "d"], Marked(panel));
        Assert.Equal("e", panel.CurrentItem?.Name.Display);
        panel.MarkAndMove(-1); // TC paint: still marking
        Assert.Equal(["b", "c", "d", "e"], Marked(panel));
        Assert.Equal("d", panel.CurrentItem?.Name.Display);
    }

    [Fact, Requirement("P07")]
    public async Task Shift_moves_from_a_marked_item_unmark()
    {
        using var panel = await OpenAsync("/u", "a", "b", "c", "d");
        panel.SelectAll();
        panel.SetCursorTo(FileName.FromString("b"));
        panel.MarkAndMove(1);
        panel.MarkAndMove(1);
        Assert.Equal(["a", "d"], Marked(panel));

        panel.EndMarkPaint(); // Shift released: "d" is marked, so the next paint unmarks
        panel.MarkAndMove(1); // at the end: the last item itself
        Assert.Equal(["a"], Marked(panel));
    }

    [Fact, Requirement("P07")]
    public async Task Shift_home_and_end_include_the_last_item_and_skip_the_parent_link()
    {
        using var panel = await OpenAsync("/h", "a", "b", "c");
        panel.SetCursorTo(FileName.FromString("b"));
        panel.MarkTo(int.MaxValue);
        Assert.Equal(["b", "c"], Marked(panel));
        Assert.Equal(3, panel.CursorIndex);

        panel.SetCursorTo(FileName.FromString("a")); // a plain move ends the paint
        panel.MarkTo(0);
        Assert.Equal(["a", "b", "c"], Marked(panel));
        Assert.Equal(0, panel.CursorIndex);
    }

    [Fact, Requirement("P07")]
    public async Task Ctrl_click_toggles_and_shift_click_marks_a_range()
    {
        using var panel = await OpenAsync("/k", "a", "b", "c", "d", "e");
        panel.ToggleMarkAt(2);
        Assert.Equal(["b"], Marked(panel));
        Assert.Equal(2, panel.CursorIndex);
        panel.ToggleMarkAt(2);
        Assert.Empty(Marked(panel));

        panel.SetCursor(4); // d
        panel.MarkRange(1);
        Assert.Equal(["a", "b", "c", "d"], Marked(panel));
        Assert.Equal(1, panel.CursorIndex);
        panel.MarkRange(0); // ".." is never marked
        Assert.Equal(0, panel.CursorIndex);
        Assert.Equal(["a", "b", "c", "d"], Marked(panel));
    }
}
