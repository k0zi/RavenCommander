using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tests;

public class PanelFeatureTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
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

    private static Task Wait(Task t) => t.WaitAsync(Timeout, TestContext.Current.CancellationToken);
    private static string[] Names(PanelModel p) => [.. p.Items.Select(i => i.Name.Display)];
    private static FileName N(string s) => FileName.FromString(s);

    private static PanelItem File(string name, long size = 0, int day = 1) =>
        new(new FileEntry { Name = N(name), Kind = FileKind.File, Size = size, Modified = new DateTimeOffset(2024, 1, day, 0, 0, 0, TimeSpan.Zero) });

    private static PanelItem Dir(string name) => new(new FileEntry { Name = N(name), Kind = FileKind.Directory });

    private static string[] Sorted(SortSpec spec, params PanelItem[] items)
    {
        var list = items.ToList();
        PanelSorter.Sort(list, spec);
        return [.. list.Select(i => i.Name.Display)];
    }

    [Fact, Requirement("P05")]
    public void Sorts_by_each_key_with_parent_link_and_directories_first()
    {
        PanelItem[] items = [File("b.txt", 30, 3), File("a.zip", 10, 2), Dir("zdir"), PanelItem.ParentLink, File("c.md", 20, 1)];
        Assert.Equal(["..", "zdir", "a.zip", "b.txt", "c.md"], Sorted(SortSpec.Default, items));
        Assert.Equal(["..", "zdir", "c.md", "b.txt", "a.zip"], Sorted(new SortSpec { Key = PanelSortKey.Extension }, items));
        Assert.Equal(["..", "zdir", "a.zip", "c.md", "b.txt"], Sorted(new SortSpec { Key = PanelSortKey.Size }, items));
        Assert.Equal(["..", "zdir", "b.txt", "c.md", "a.zip"], Sorted(new SortSpec { Key = PanelSortKey.Size, Descending = true }, items));
        Assert.Equal(["..", "zdir", "c.md", "a.zip", "b.txt"], Sorted(new SortSpec { Key = PanelSortKey.Modified }, items));
        Assert.Equal(["..", "b.txt", "a.zip", "zdir", "c.md"], Sorted(new SortSpec { Key = PanelSortKey.Unsorted, DirectoriesFirst = false }, items));
    }

    [Fact, Requirement("P05")]
    public void Natural_and_case_sensitive_name_ordering()
    {
        PanelItem[] items = [File("file10"), File("file2"), File("File1")];
        Assert.Equal(["File1", "file10", "file2"], Sorted(SortSpec.Default, items));
        Assert.Equal(["File1", "file2", "file10"], Sorted(new SortSpec { Natural = true }, items));
        // names that differ only in case both stay, in a stable order
        Assert.Equal(2, Sorted(SortSpec.Default, File("a"), File("A")).Distinct().Count());
    }

    [Fact, Requirement("P05")]
    public void Secondary_key_and_plugin_field_ordering()
    {
        PanelItem[] items = [File("c.txt", 10, 1), File("a.txt", 10, 3), File("b.txt", 5, 2)];
        // size ties are broken by name, or by the secondary key (in its own direction)
        Assert.Equal(["b.txt", "a.txt", "c.txt"], Sorted(new SortSpec { Key = PanelSortKey.Size }, items));
        Assert.Equal(["b.txt", "c.txt", "a.txt"], Sorted(new SortSpec { Key = PanelSortKey.Size, ThenBy = PanelSortKey.Modified }, items));
        Assert.Equal(["a.txt", "c.txt", "b.txt"], Sorted(new SortSpec { Key = PanelSortKey.Size, Descending = true, ThenBy = PanelSortKey.Modified, ThenDescending = true }, items));

        var values = new Dictionary<FileName, string> { [N("a.txt")] = "10", [N("c.txt")] = "9" };
        // numeric values by value, missing values last
        Assert.Equal(["c.txt", "a.txt", "b.txt"], Sorted(new SortSpec { Key = PanelSortKey.Field, FieldValues = values }, items));
    }

    [Fact, Requirement("P05")]
    public async Task Changing_the_sort_keeps_the_cursor_item_and_repeating_the_key_reverses()
    {
        _fake.AddDir("/d", "a.txt", "bb.md", "ccc.zip");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/d")));
        panel.SetCursorTo(N("bb.md"));

        panel.SortBy(PanelSortKey.Size);
        Assert.Equal(["..", "a.txt", "bb.md", "ccc.zip"], Names(panel));
        panel.SortBy(PanelSortKey.Size);
        Assert.True(panel.Sort.Descending);
        Assert.Equal(["..", "ccc.zip", "bb.md", "a.txt"], Names(panel));
        Assert.Equal("bb.md", panel.CurrentItem?.Name.Display);

        await Wait(panel.ReloadAsync()); // the order survives a reload
        Assert.Equal(["..", "ccc.zip", "bb.md", "a.txt"], Names(panel));
    }

    [Theory, Requirement("P07")]
    [InlineData("*.txt", "a.txt", true)]
    [InlineData("*.txt", "A.TXT", true)]
    [InlineData("*.txt;*.md", "x.md", true)]
    [InlineData("*.*", "Makefile", true)]
    [InlineData("*.*|*.bak", "x.bak", false)]
    [InlineData("|*.bak", "x.c", true)]
    [InlineData("report-??.csv", "report-01.csv", true)]
    [InlineData("report-??.csv", "report-1.csv", false)]
    [InlineData("[ab]*", "beta", true)]
    [InlineData("[!ab]*", "beta", false)]
    [InlineData("a+b(1).txt", "a+b(1).txt", true)]
    public void File_masks(string mask, string name, bool expected) =>
        Assert.Equal(expected, new FileMask(mask).IsMatch(name));

    [Fact, Requirement("P07")]
    public async Task Mask_selection_invert_restore_and_same_extension()
    {
        _fake.AddDir("/s", "a.txt", "b.txt", "c.md", "sub/");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/s")));

        Assert.Equal(2, panel.SelectByMask(new FileMask("*.txt"), select: true));
        Assert.Equal(["a.txt", "b.txt"], panel.Selection.Select(n => n.Display).Order());
        panel.SelectByMask(new FileMask("b*"), select: false);
        Assert.Equal(["a.txt"], panel.Selection.Select(n => n.Display));

        panel.InvertSelection(); // files only by default
        Assert.Equal(["b.txt", "c.md"], panel.Selection.Select(n => n.Display).Order());

        panel.ClearSelection();
        Assert.Empty(panel.Selection);
        panel.RestoreSelection();
        Assert.Equal(["b.txt", "c.md"], panel.Selection.Select(n => n.Display).Order());

        panel.ClearSelection();
        panel.SetCursorTo(N("c.md"));
        panel.SelectSameExtension();
        Assert.Equal(["c.md"], panel.Selection.Select(n => n.Display));

        panel.SelectAll();
        Assert.Equal(4, panel.Selection.Count);
    }

    [Fact, Requirement("P02")]
    public async Task Back_and_forward_restore_location_and_cursor()
    {
        _fake.AddDir("/", "a/", "b/");
        _fake.AddDir("/a", "x", "y");
        _fake.AddDir("/b", "z");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/a")));
        panel.SetCursorTo(N("y"));
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/b")));
        Assert.True(panel.CanGoBack);
        Assert.False(panel.CanGoForward);

        await Wait(panel.GoBackAsync());
        Assert.Equal("/a", panel.Location.DisplayPath);
        Assert.Equal("y", panel.CurrentItem?.Name.Display);
        Assert.True(panel.CanGoForward);

        await Wait(panel.GoForwardAsync());
        Assert.Equal("/b", panel.Location.DisplayPath);

        await Wait(panel.GoBackAsync());
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/"))); // a new branch drops the forward list
        Assert.False(panel.CanGoForward);
        Assert.Equal(["/", "/a"], panel.BackHistory.Select(h => h.Location.DisplayPath));
    }

    [Fact, Requirement("P02")]
    public async Task Failed_navigation_does_not_change_the_history()
    {
        _fake.AddDir("/", "a/");
        _fake.AddDir("/a", "x");
        _fake.Failing.Add(Location.LocalFromPath("/locked"));
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/a")));
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/locked")));
        Assert.Equal("/a", panel.Location.DisplayPath);
        Assert.Single(panel.BackHistory);
    }

    [Fact, Requirement("P06")]
    public async Task Hidden_files_can_be_hidden_and_shown()
    {
        _fake.AddDir("/h", ".dot", "visible");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/h")));
        Assert.Equal(["..", ".dot", "visible"], Names(panel));
        await Wait(panel.SetShowHiddenAsync(false));
        Assert.Equal(["..", "visible"], Names(panel));
    }

    [Fact, Requirement("P08")]
    public async Task Computed_directory_sizes_count_in_the_selection_total()
    {
        _fake.AddDir("/s", "dir/", "file");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/s")));
        panel.SelectAll();
        Assert.Equal(4, panel.SelectedBytes); // "file" has size 4 in the fake
        panel.SetDirectorySize(N("dir"), 1000);
        Assert.Equal(1004, panel.SelectedBytes);
    }

    [Theory, Requirement("F01")]
    [InlineData("*.bak", "report.txt", "report.bak")]
    [InlineData("*.*", "report.txt", "report.txt")]
    [InlineData("old_*.*", "report.txt", "old_report.txt")]
    [InlineData("*", "archive.tar.gz", "archive.tar.gz")]
    [InlineData("*.", "report.txt", "report")]
    [InlineData("???.*", "report.txt", "rep.txt")]
    [InlineData("new.txt", "report.txt", "new.txt")]
    public void Target_name_masks(string mask, string source, string expected) =>
        Assert.Equal(expected, TargetNameMask.Apply(mask, N(source)).Display);
}
