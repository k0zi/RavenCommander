using System.Diagnostics;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tests;

public class ViewFilterAndRateTests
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

    [Fact, Requirement("P06")]
    public async Task View_filter_hides_directories_or_masks_files_and_survives_navigation()
    {
        _fake.AddDir("/v", "a.cs", "b.cs", "b.bak", "readme.md", "src/");
        _fake.AddDir("/v/src", "x.cs", "y.txt", "deep/");
        using var panel = CreatePanel();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/v")));

        panel.SetViewFilter(new ViewFilter(onlyFiles: true));
        Assert.Equal(["..", "a.cs", "b.bak", "b.cs", "readme.md"], Names(panel));

        panel.SetViewFilter(new ViewFilter("*.cs;*.bak|*.bak"));
        Assert.Equal(["..", "src", "a.cs", "b.cs"], Names(panel)); // directories stay without "only files"

        panel.SelectAll();
        await Wait(panel.NavigateAsync(Location.LocalFromPath("/v/src")));
        Assert.Equal(["..", "deep", "x.cs"], Names(panel)); // unlike the quick filter, it stays
        panel.SetFilter("x"); // the quick filter works on top of it
        Assert.Equal(["..", "x.cs"], Names(panel));

        panel.SetViewFilter(ViewFilter.All);
        panel.SetFilter(null);
        Assert.Equal(["..", "deep", "x.cs", "y.txt"], Names(panel));
    }

    [Fact, Requirement("P06")]
    public void Color_rules_take_the_first_match_by_mask_and_kind()
    {
        static PanelItem Item(string name, FileKind kind, uint mode = 0x1A4, FileKind? target = null, byte[]? link = null) =>
            new(new FileEntry { Name = FileName.FromString(name), Kind = kind, Mode = mode, LinkTargetKind = target, LinkTarget = link });
        var rules = new ColorRuleSet(
        [
            new ColorRule("*", "#FF0000", ColorRuleKind.BrokenLink),
            new ColorRule("*", "#00FF00", ColorRuleKind.Executable),
            new ColorRule("*.zip", "#0000FF", ColorRuleKind.File),
            new ColorRule("build*", "#AAAAAA", ColorRuleKind.Directory),
        ]);
        Assert.Equal("#0000FF", rules.ColorOf(Item("a.ZIP", FileKind.File)));
        Assert.Equal("#00FF00", rules.ColorOf(Item("run.zip", FileKind.File, mode: 0x1ED))); // executable wins: it comes first
        Assert.Equal("#FF0000", rules.ColorOf(Item("dangling", FileKind.SymbolicLink, link: "x"u8.ToArray())));
        Assert.Equal("#AAAAAA", rules.ColorOf(Item("build-1", FileKind.Directory)));
        Assert.Null(rules.ColorOf(Item("dist", FileKind.Directory, mode: 0x1ED))); // a directory is not "executable"
        Assert.Null(rules.ColorOf(Item("notes.txt", FileKind.File)));
        Assert.Null(rules.ColorOf(PanelItem.ParentLink));
    }

    [Fact, Requirement("F03")]
    public async Task Rate_limiter_paces_transfers_and_can_be_lifted()
    {
        var ct = TestContext.Current.CancellationToken;
        var limiter = new TransferRateLimiter();
        var sw = Stopwatch.StartNew();
        await limiter.WaitAsync(100 << 20, ct); // unlimited: no wait
        Assert.True(sw.ElapsedMilliseconds < 100);

        limiter.BytesPerSecond = 1 << 20;
        Assert.Equal(104857, limiter.ChunkSize(1 << 20)); // about a tenth of a second
        sw.Restart();
        for (var i = 0; i < 4; i++)
            await limiter.WaitAsync(128 << 10, ct); // 512 KiB at 1 MiB/s
        Assert.InRange(sw.ElapsedMilliseconds, 400, 3000);

        limiter.BytesPerSecond = 0;
        sw.Restart();
        await limiter.WaitAsync(100 << 20, ct);
        Assert.True(sw.ElapsedMilliseconds < 100);
    }
}

public class SelectionListTests
{
    [Fact, Requirement("P07")]
    public void Selection_round_trips_raw_names_and_accepts_paths()
    {
        var odd = FileName.FromBytes([0x61, 0xFF, 0x62]);
        var data = SelectionList.Write([FileName.FromString("b.txt"), odd, FileName.FromString("bad\nname"), FileName.FromString("a b")], out var skipped);
        Assert.Equal(1, skipped);
        var back = SelectionList.Read(data);
        Assert.Equal(3, back.Count);
        Assert.Contains(odd, back);
        Assert.Contains(FileName.FromString("a b"), back);

        var fromTool = SelectionList.Read("/home/x/one.txt\r\nsub/\n\n..\ntwo\n"u8);
        Assert.Equal(["one.txt", "sub", "two"], fromTool.Select(n => n.Display));
    }
}
