using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tests;

public class PanelFilterAndLockTests
{
    private readonly FakeProvider _fake = new();

    private PanelModel CreatePanel()
    {
        var registry = new ProviderRegistry();
        registry.Register(_fake);
        var gate = new object();
        return new PanelModel(registry, a =>
        {
            lock (gate)
                a();
        }, Location.LocalFromPath("/"));
    }

    private static Task Wait(Task t) => t.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private static string[] Names(PanelModel p) => [.. p.Items.Select(i => i.Name.Display)];
    private static Location L(string p) => Location.LocalFromPath(p);

    [Fact, Requirement("P06")]
    public async Task Filter_keeps_parent_link_and_is_dropped_on_navigation()
    {
        _fake.AddDir("/f", "apple.txt", "banana.txt", "cherry.md", "sub/");
        _fake.AddDir("/f/sub", "x");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(L("/f")));
        panel.SetFilter("an");
        Assert.Equal(["..", "banana.txt"], Names(panel));
        panel.SetFilter("*.txt");
        Assert.Equal(["..", "apple.txt", "banana.txt"], Names(panel));
        await Wait(panel.ReloadAsync()); // same directory: the filter stays
        Assert.Equal(["..", "apple.txt", "banana.txt"], Names(panel));
        await Wait(panel.NavigateAsync(L("/f/sub")));
        Assert.Null(panel.Filter);
        Assert.Equal(["..", "x"], Names(panel));
    }

    [Fact, Requirement("P06")]
    public async Task Filter_drops_the_marks_of_hidden_items()
    {
        _fake.AddDir("/f", "a.txt", "b.md");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(L("/f")));
        panel.SelectAll();
        panel.SetFilter("*.txt");
        Assert.Equal(["a.txt"], panel.GetOperationSources().Select(s => s.Name.Display));
    }

    [Fact, Requirement("P06")]
    public async Task Quick_search_jumps_by_prefix_and_wraps()
    {
        _fake.AddDir("/j", "Alpha", "beta", "bravo", "charlie");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(L("/j")));
        Assert.True(panel.JumpToPrefix("b"));
        Assert.Equal("beta", panel.CurrentItem?.Name.Display);
        Assert.True(panel.JumpToPrefix("b", next: true));
        Assert.Equal("bravo", panel.CurrentItem?.Name.Display);
        Assert.True(panel.JumpToPrefix("b", next: true)); // wraps around
        Assert.Equal("beta", panel.CurrentItem?.Name.Display);
        Assert.True(panel.JumpToPrefix("a"));
        Assert.Equal("Alpha", panel.CurrentItem?.Name.Display);
        Assert.False(panel.JumpToPrefix("zzz"));
    }

    [Fact, Requirement("P03")]
    public async Task Locked_panel_hands_navigation_over_and_allows_subdirectories_when_asked()
    {
        _fake.AddDir("/", "a/", "b/");
        _fake.AddDir("/a", "sub/");
        _fake.AddDir("/a/sub", "x");
        _fake.AddDir("/b", "y");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(L("/a")));
        var blocked = new List<string>();
        panel.NavigationBlocked += (l, _) => blocked.Add(l.DisplayPath);

        panel.SetLock(TabLock.Locked);
        await Wait(panel.NavigateAsync(L("/a/sub")));
        await Wait(panel.ReloadAsync()); // reloading is always allowed
        Assert.Equal("/a", panel.Location.DisplayPath);

        panel.SetLock(TabLock.AllowSubdirectories);
        await Wait(panel.NavigateAsync(L("/a/sub")));
        Assert.Equal("/a/sub", panel.Location.DisplayPath);
        await Wait(panel.NavigateUpAsync());
        Assert.Equal("/a", panel.Location.DisplayPath);
        await Wait(panel.NavigateUpAsync()); // above the locked directory
        await Wait(panel.NavigateAsync(L("/b")));
        Assert.Equal("/a", panel.Location.DisplayPath);
        Assert.Equal(["/a/sub", "/", "/b"], blocked);
    }

    [Theory, Requirement("F06")]
    [InlineData("/a/links", "/a/src/f", true, "../src/f")]
    [InlineData("/a", "/a/src/f", true, "src/f")]
    [InlineData("/x/y/z", "/a", true, "../../../a")]
    [InlineData("/a/links", "/a/src/f", false, "/a/src/f")]
    public void Link_targets(string linkDir, string target, bool relative, string expected) =>
        Assert.Equal(expected, LinkPaths.Display(LinkPaths.Target(L(linkDir), L(target), relative)));

    [Fact, Requirement("F05")]
    public void Attribute_change_sets_and_clears_only_the_given_bits()
    {
        var change = new AttributeChange { ModeSet = 0x40, ModeClear = 0x2 };
        Assert.Equal(0x1E5u, change.Apply(0x1A7)); // 0647 → 0745
        Assert.True(change.ChangesMode);
    }
}
