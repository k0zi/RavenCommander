using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

public sealed class ResumeAndFlagsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-resume-").FullName;
    private readonly ProviderRegistry _providers = new();
    private readonly FileOperations _ops;

    public ResumeAndFlagsTests()
    {
        _providers.Register(new LocalFileSystemProvider());
        _ops = new FileOperations(_providers);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static FileRef Ref(string path) => new(Location.LocalFromPath(Path.GetDirectoryName(path)!), FileName.FromString(Path.GetFileName(path)));

    private string Put(string content, params string[] parts)
    {
        var p = P(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    private async Task<(Job Job, OperationReport Report)> Run(OperationPlan plan, IOperationUi? ui = null)
    {
        var (job, report) = _ops.Enqueue(new JobEngine(), "test", plan, ui);
        var r = await report.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await job.Completion;
        return (job, r);
    }

    [Fact, Requirement("F03")]
    public async Task Resumed_copy_skips_finished_files_and_missing_sources_without_asking()
    {
        var when = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        Put("one", "src", "d", "1.txt");
        Put("two", "src", "d", "2.txt");
        File.SetLastWriteTimeUtc(P("src", "d", "1.txt"), when);
        // the first run copied 1.txt (with its time) and was killed before 2.txt
        Put("one", "dst", "d", "1.txt");
        File.SetLastWriteTimeUtc(P("dst", "d", "1.txt"), when);
        var ui = new ScriptedUi();
        var options = new OperationOptions { Resume = true };
        var plan = OperationPlan.Copy([Ref(P("src", "d")), Ref(P("src", "gone"))], Location.LocalFromPath(P("dst")), options);

        var (job, report) = await Run(plan, ui);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Empty(report.Failures);
        Assert.Empty(ui.Conflicts); // the identical file is taken as done
        Assert.Equal(2, report.Completed.Count); // "gone" was processed before the interruption
        Assert.Equal("two", File.ReadAllText(P("dst", "d", "2.txt")));
        Assert.Equal("one", File.ReadAllText(P("dst", "d", "1.txt")));

        // a different file of the same name is still a conflict
        File.WriteAllText(P("dst", "d", "2.txt"), "changed!");
        var (_, again) = await Run(plan, ui);
        Assert.Single(ui.Conflicts);
        Assert.Single(again.Skipped);
    }

    [Fact, Requirement("F03")]
    public async Task Resumed_move_deletes_sources_whose_copy_is_complete()
    {
        var when = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var src = Put("data", "a", "f.txt");
        File.SetLastWriteTimeUtc(src, when);
        Put("data", "b", "f.txt");
        File.SetLastWriteTimeUtc(P("b", "f.txt"), when);
        var plan = OperationPlan.Move([Ref(src)], Location.LocalFromPath(P("b")), new OperationOptions { Resume = true });

        var (_, report) = await Run(plan, new ScriptedUi());

        Assert.Empty(report.Failures);
        Assert.False(File.Exists(src));
        Assert.Equal("data", File.ReadAllText(P("b", "f.txt")));
    }

    [Fact, Requirement("F05")]
    public async Task Inode_flags_are_set_and_cleared_recursively_where_supported()
    {
        Put("x", "t", "inner", "f");
        var parent = Location.LocalFromPath(P("t", "inner"));
        var name = FileName.FromString("f");
        if (InodeFlags.TryGet(parent, name) is null)
        {
            Assert.Skip("This file system has no inode flags.");
            return;
        }
        var target = Ref(P("t"));
        var (_, set) = await Run(OperationPlan.ChangeAttributes([target], new AttributeChange { FlagsSet = InodeFlags.NoDump, Recursive = true }));
        Assert.Empty(set.Failures);
        Assert.NotEqual(0u, InodeFlags.TryGet(parent, name)!.Value & InodeFlags.NoDump);
        Assert.Contains('d', InodeFlags.Format(InodeFlags.TryGet(parent, name)!.Value));
        Assert.NotEqual(0u, InodeFlags.TryGet(Location.LocalFromPath(_root), FileName.FromString("t"))!.Value & InodeFlags.NoDump);

        var (_, clear) = await Run(OperationPlan.ChangeAttributes([target], new AttributeChange { FlagsClear = InodeFlags.NoDump, Recursive = true }));
        Assert.Empty(clear.Failures);
        Assert.Equal(0u, InodeFlags.TryGet(parent, name)!.Value & InodeFlags.NoDump);
    }

    [Fact, Requirement("F03")]
    public async Task Copy_honours_the_speed_limit()
    {
        Put(new string('x', 600 * 1024), "big.bin");
        _ops.RateLimiter.BytesPerSecond = 1 << 20;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (_, report) = await Run(OperationPlan.Copy([Ref(P("big.bin"))], Location.LocalFromPath(Directory.CreateDirectory(P("out")).FullName)));
        Assert.Empty(report.Failures);
        Assert.InRange(sw.ElapsedMilliseconds, 350, 10000); // 600 KiB at 1 MiB/s, with a one-chunk head start
    }
}
