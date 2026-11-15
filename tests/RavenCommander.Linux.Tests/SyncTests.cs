using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Sync;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Linux.Tests;

public sealed class SyncTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-sync-").FullName;
    private readonly ProviderRegistry _providers = new();
    private static readonly DateTime Old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public SyncTests() => _providers.Register(new LocalFileSystemProvider());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);

    private void Put(string content, DateTime time, params string[] parts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(parts))!);
        File.WriteAllText(P(parts), content);
        File.SetLastWriteTimeUtc(P(parts), time);
    }

    private void Tree()
    {
        Put("same", Old, "l", "same.txt");
        Put("same", Old.AddSeconds(1), "r", "same.txt"); // within the tolerance
        Put("new left", Old.AddDays(2), "l", "changed.txt");
        Put("old right", Old, "r", "changed.txt");
        Put("old left", Old, "l", "theirs.txt");
        Put("new right", Old.AddDays(3), "r", "theirs.txt");
        Put("only left", Old, "l", "sub", "deep", "only-left.txt");
        Put("only right", Old, "r", "only-right.txt");
        Put("x", Old, "l", "ignored.tmp");
        Put("y", Old, "l", ".git", "config");
    }

    private Task<SyncPlan> Plan(SyncOptions o) => new SyncPlanner(_providers).PlanAsync(L(P("l")), L(P("r")), o, null, Ct);

    private static Dictionary<string, SyncAction> Actions(SyncPlan p) => p.Items.ToDictionary(i => i.Path, i => i.Action);

    [Fact, Requirement("S06")]
    public async Task Two_way_plan_copies_the_newer_side_and_honours_masks()
    {
        Tree();
        var plan = await Plan(new SyncOptions { Mask = "*|*.tmp", ExcludeDirectories = ".git" });
        var a = Actions(plan);
        Assert.Equal(SyncAction.None, a["same.txt"]);
        Assert.Equal(SyncAction.CopyToRight, a["changed.txt"]);
        Assert.Equal(SyncAction.CopyToLeft, a["theirs.txt"]);
        Assert.Equal(SyncAction.CopyToRight, a["sub"]); // a new directory as a whole
        Assert.Equal(SyncAction.CopyToLeft, a["only-right.txt"]);
        Assert.False(a.ContainsKey("ignored.tmp"));
        Assert.DoesNotContain(a.Keys, k => k.StartsWith(".git", StringComparison.Ordinal));

        var result = await Run(plan);
        Assert.Empty(result.Failed);
        Assert.Empty(result.Stale);
        Assert.Equal("new left", File.ReadAllText(P("r", "changed.txt")));
        Assert.Equal("new right", File.ReadAllText(P("l", "theirs.txt")));
        Assert.Equal("only left", File.ReadAllText(P("r", "sub", "deep", "only-left.txt")));
        Assert.Equal("only right", File.ReadAllText(P("l", "only-right.txt")));
        Assert.Equal(Old.AddDays(2), File.GetLastWriteTimeUtc(P("r", "changed.txt"))); // times preserved: a second plan is clean
        Assert.All((await Plan(new SyncOptions { Mask = "*|*.tmp", ExcludeDirectories = ".git" })).Items, i => Assert.Equal(SyncAction.None, i.Action));
    }

    [Fact, Requirement("S06")]
    public async Task One_way_mirror_deletes_and_newer_targets_become_conflicts()
    {
        Tree();
        var plan = await Plan(new SyncOptions { Direction = SyncDirection.LeftToRight, MirrorDeletes = true });
        var a = Actions(plan);
        Assert.Equal(SyncAction.DeleteRight, a["only-right.txt"]);
        Assert.Equal(SyncAction.Conflict, a["theirs.txt"]);
        // the user decides the conflict: overwrite the newer target after all
        plan.Items.Single(i => i.Path == "theirs.txt").Action = SyncAction.CopyToRight;
        var result = await Run(plan);
        Assert.Empty(result.Failed);
        Assert.False(File.Exists(P("r", "only-right.txt")));
        Assert.Equal("old left", File.ReadAllText(P("r", "theirs.txt")));
    }

    [Fact, Requirement("S06")]
    public async Task Changes_after_planning_are_not_overwritten()
    {
        Tree();
        var plan = await Plan(new SyncOptions());
        File.WriteAllText(P("r", "changed.txt"), "edited meanwhile"); // the target changed after the plan was made
        var result = await Run(plan);
        Assert.Contains(result.Stale, i => i.Path == "changed.txt");
        Assert.Equal("edited meanwhile", File.ReadAllText(P("r", "changed.txt")));
        Assert.Equal(SyncAction.Conflict, plan.Items.Single(i => i.Path == "changed.txt").Action);
    }

    [Fact, Requirement("S06")]
    public async Task Content_comparison_and_hour_shifts()
    {
        Put("abc", Old, "l", "a.txt");
        Put("abc", Old.AddMinutes(10), "r", "a.txt");
        Put("xyz", Old, "l", "dst.txt");
        Put("xyz", Old.AddHours(1), "r", "dst.txt");
        var byTime = Actions(await Plan(new SyncOptions()));
        Assert.Equal(SyncAction.CopyToLeft, byTime["a.txt"]);
        var byContent = Actions(await Plan(new SyncOptions { CompareContent = true, IgnoreHourShift = true }));
        Assert.Equal(SyncAction.None, byContent["a.txt"]);
        Assert.Equal(SyncAction.None, byContent["dst.txt"]);
    }

    private async Task<SyncResult> Run(SyncPlan plan)
    {
        SyncResult? result = null;
        var job = new JobEngine().Enqueue("sync", async ctx =>
        {
            result = await new SyncPlanner(_providers).ExecuteAsync(plan, new FileOperations(_providers), ctx);
            return JobOutcome.Success;
        });
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        return result!;
    }

    [Fact, Requirement("N03")]
    public void Gvfs_mount_names_become_uris()
    {
        Assert.Equal("smb://me@nas/media", Gvfs.ToUri("smb-share:server=nas,share=media,user=me"));
        Assert.Equal("sftp://u@host:2222", Gvfs.ToUri("sftp:host=host,port=2222,user=u"));
        Assert.Equal("davs://cloud.example.org/remote.php/dav", Gvfs.ToUri("davs:host=cloud.example.org,prefix=%2Fremote.php%2Fdav"));
        Directory.CreateDirectory(P("gvfs", "ftp:host=ftp.example.org"));
        var mount = Assert.Single(Gvfs.List(P("gvfs")));
        Assert.Equal("ftp://ftp.example.org", mount.Uri);
        Assert.Empty(Gvfs.List(P("nothing")));
    }
}
