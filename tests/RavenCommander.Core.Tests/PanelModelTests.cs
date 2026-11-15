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
}
