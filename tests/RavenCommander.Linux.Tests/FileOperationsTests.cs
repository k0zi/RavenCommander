using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

/// <summary>Scripted answers for conflicts, errors and trash fallbacks; records what was asked.</summary>
internal sealed class ScriptedUi : IOperationUi
{
    public Func<ConflictInfo, ConflictDecision> OnConflict { get; set; } = _ => new ConflictDecision(ConflictChoice.Skip);
    public Func<FileRef, FileSystemException, ErrorChoice> OnError { get; set; } = (_, _) => ErrorChoice.Skip;
    public Func<FileRef, TrashFallbackDecision> OnTrashUnavailable { get; set; } = _ => new TrashFallbackDecision(false);
    public List<ConflictInfo> Conflicts { get; } = [];
    public List<FileSystemException> Errors { get; } = [];

    public Task<ConflictDecision> ResolveConflictAsync(ConflictInfo conflict, CancellationToken cancellationToken)
    {
        Conflicts.Add(conflict);
        return Task.FromResult(OnConflict(conflict));
    }

    public Task<ErrorChoice> ResolveErrorAsync(FileRef item, FileSystemException error, CancellationToken cancellationToken)
    {
        Errors.Add(error);
        return Task.FromResult(OnError(item, error));
    }

    public Task<TrashFallbackDecision> TrashUnavailableAsync(FileRef item, FileSystemException error, CancellationToken cancellationToken) =>
        Task.FromResult(OnTrashUnavailable(item));
}

public sealed class FileOperationsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-ops-").FullName;
    private readonly List<string> _extraRoots = [];
    private readonly LocalFileSystemProvider _fs = new();
    private readonly ProviderRegistry _providers = new();
    private readonly FileOperations _ops;
    private readonly JobEngine _engine = new();

    public FileOperationsTests()
    {
        _providers.Register(_fs);
        _ops = new FileOperations(_providers);
    }

    public void Dispose()
    {
        foreach (var root in _extraRoots.Append(_root))
        {
            if (!Directory.Exists(root))
                continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var d in Directory.EnumerateDirectories(root, "*", options))
                File.SetUnixFileMode(d, (UnixFileMode)0x1ED);
            Directory.Delete(root, recursive: true);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static FileName N(string s) => FileName.FromString(s);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileRef Ref(string path) => new(L(Path.GetDirectoryName(path)!), N(Path.GetFileName(path)));

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    private string Dir(params string[] parts)
    {
        var p = P(parts);
        Directory.CreateDirectory(p);
        return p;
    }

    private string Put(string content, params string[] parts)
    {
        var p = P(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    private async Task<(Job Job, OperationReport Report)> Run(OperationPlan plan, IOperationUi? ui = null, FileOperations? ops = null)
    {
        var (job, report) = (ops ?? _ops).Enqueue(_engine, "test", plan, ui);
        var r = await report.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await job.Completion;
        return (job, r);
    }

    /// <summary>A second volume (another tmpfs) for cross-device moves, or null when there is none.</summary>
    private async Task<string?> OtherVolume()
    {
        const string shm = "/dev/shm";
        if (!Directory.Exists(shm))
            return null;
        var dir = Directory.CreateTempSubdirectory("rc-ops-shm-").FullName;
        Directory.Delete(dir);
        dir = Path.Combine(shm, Path.GetFileName(dir));
        Directory.CreateDirectory(dir);
        _extraRoots.Add(dir);
        var a = await _fs.StatAsync(L(_root).Parent!, L(_root).Name!.Value, Ct);
        var b = await _fs.StatAsync(L(shm), L(dir).Name!.Value, Ct);
        return a.Identity?.Device == b.Identity?.Device ? null : dir;
    }

    [Fact, Requirement("F01"), Requirement("F05"), Requirement("F06")]
    public async Task Copy_tree_keeps_content_mode_times_and_symlinks()
    {
        var src = Dir("src");
        Put("hello", "src", "a.txt");
        Put("deep", "src", "sub", "b.bin");
        File.SetUnixFileMode(P("src", "a.txt"), (UnixFileMode)0x1E4); // 0744
        var when = new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(P("src", "sub", "b.bin"), when);
        File.CreateSymbolicLink(P("src", "link"), "a.txt");
        File.CreateSymbolicLink(P("src", "broken"), "nowhere");
        var dst = Dir("dst");

        var (job, report) = await Run(OperationPlan.Copy([Ref(src)], L(dst)));

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Empty(report.Failures);
        Assert.Equal("hello", File.ReadAllText(P("dst", "src", "a.txt")));
        Assert.Equal("deep", File.ReadAllText(P("dst", "src", "sub", "b.bin")));
        Assert.Equal((UnixFileMode)0x1E4, File.GetUnixFileMode(P("dst", "src", "a.txt")));
        Assert.Equal(when, File.GetLastWriteTimeUtc(P("dst", "src", "sub", "b.bin")));
        Assert.Equal("a.txt", new FileInfo(P("dst", "src", "link")).LinkTarget);
        Assert.Equal("nowhere", new FileInfo(P("dst", "src", "broken")).LinkTarget);
        Assert.Equal(6, job.Progress.TotalItems); // src, a.txt, sub, b.bin, link, broken
        Assert.Equal(job.Progress.TotalBytes, job.Progress.DoneBytes);
        Assert.True(File.Exists(P("src", "a.txt"))); // copy keeps the source
    }

    [Fact, Requirement("F01")]
    public async Task Copy_into_its_own_subdirectory_is_refused_but_other_sources_continue()
    {
        var src = Dir("tree");
        var inner = Dir("tree", "inner");
        var other = Put("x", "other.txt");

        var (job, report) = await Run(OperationPlan.Copy([Ref(src), Ref(other)], L(inner)));

        Assert.Equal(JobState.PartiallySucceeded, job.State);
        var failure = Assert.Single(report.Failures);
        Assert.Equal(FileSystemError.InvalidArgument, failure.Error);
        Assert.True(File.Exists(P("tree", "inner", "other.txt")));
        Assert.False(Directory.Exists(P("tree", "inner", "tree")));
    }

    [Fact, Requirement("F02")]
    public async Task Conflict_decision_applied_to_all_is_asked_once()
    {
        Dir("s");
        Put("new1", "s", "one");
        Put("new2", "s", "two");
        Put("new3", "s", "three");
        var dst = Dir("d");
        Put("old1", "d", "one");
        Put("old2", "d", "two");
        var ui = new ScriptedUi { OnConflict = _ => new ConflictDecision(ConflictChoice.Overwrite, ApplyToAll: true) };

        var sources = new[] { "one", "two", "three" }.Select(n => Ref(P("s", n))).ToList();
        var (job, _) = await Run(OperationPlan.Copy(sources, L(dst)), ui);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Single(ui.Conflicts);
        Assert.Equal("new1", File.ReadAllText(P("d", "one")));
        Assert.Equal("new2", File.ReadAllText(P("d", "two")));
        Assert.Equal("new3", File.ReadAllText(P("d", "three")));
    }

    [Fact, Requirement("F02")]
    public async Task Conflict_skip_rename_and_overwrite_older()
    {
        var a = Put("A-new", "s", "a");
        var b = Put("B-new", "s", "b");
        var c = Put("C-new", "s", "c");
        var dst = Dir("d");
        Put("A-old", "d", "a");
        Put("B-old", "d", "b");
        Put("C-newer", "d", "c");
        File.SetLastWriteTimeUtc(P("d", "c"), DateTime.UtcNow.AddDays(1));
        var answers = new Queue<ConflictChoice>([ConflictChoice.Skip, ConflictChoice.RenameNew, ConflictChoice.OverwriteOlder]);
        var ui = new ScriptedUi { OnConflict = _ => new ConflictDecision(answers.Dequeue()) };

        var (_, report) = await Run(OperationPlan.Copy([Ref(a), Ref(b), Ref(c)], L(dst)), ui);

        Assert.Equal("A-old", File.ReadAllText(P("d", "a")));
        Assert.Equal("B-old", File.ReadAllText(P("d", "b")));
        Assert.Equal("B-new", File.ReadAllText(P("d", "b (2)")));
        Assert.Equal("C-newer", File.ReadAllText(P("d", "c"))); // target is newer: kept
        Assert.Equal(2, report.Skipped.Count);
        Assert.Equal(3, ui.Conflicts.Count);
        Assert.Equal(5, ui.Conflicts[0].SourceEntry.Size);
    }

    [Fact, Requirement("F02")]
    public async Task Directories_merge_and_a_file_never_replaces_a_directory()
    {
        Put("1", "s", "dir", "x");
        Put("2", "s", "dir", "y");
        Put("f", "s", "clash");
        Put("old", "d", "dir", "x");
        Dir("d", "clash");
        var ui = new ScriptedUi { OnConflict = _ => new ConflictDecision(ConflictChoice.Overwrite, true) };

        var (job, report) = await Run(OperationPlan.Copy([Ref(P("s", "dir")), Ref(P("s", "clash"))], L(P("d"))), ui);

        Assert.Equal(JobState.PartiallySucceeded, job.State);
        Assert.Equal("1", File.ReadAllText(P("d", "dir", "x")));
        Assert.Equal("2", File.ReadAllText(P("d", "dir", "y")));
        Assert.True(Directory.Exists(P("d", "clash")));
        Assert.Equal(FileSystemError.IsADirectory, Assert.Single(report.Failures).Error);
    }

    [Fact, Requirement("F01")]
    public async Task Name_mask_renames_every_copied_item()
    {
        var a = Put("a", "s", "report.txt");
        var b = Put("b", "s", "notes.md");
        var dst = Dir("d");

        await Run(OperationPlan.Copy([Ref(a), Ref(b)], L(dst)) with { NameMask = "*.bak" });

        Assert.Equal(["notes.bak", "report.bak"], Directory.GetFiles(dst).Select(Path.GetFileName).Order());
    }

    [Fact, Requirement("F01")]
    public async Task Move_on_the_same_volume_is_a_rename()
    {
        var src = Put("data", "s", "f");
        var inode = (await _fs.StatAsync(L(P("s")), N("f"), Ct)).Identity;
        var dst = Dir("d");

        var (job, _) = await Run(OperationPlan.Move([Ref(src)], L(dst)));

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.False(File.Exists(src));
        Assert.Equal(inode, (await _fs.StatAsync(L(dst), N("f"), Ct)).Identity);
    }

    [Fact, Requirement("F01"), Requirement("F02")]
    public async Task Move_merges_into_an_existing_directory()
    {
        Put("new", "s", "dir", "a");
        Put("b", "s", "dir", "b");
        Put("old", "d", "dir", "a");
        var ui = new ScriptedUi { OnConflict = _ => new ConflictDecision(ConflictChoice.Overwrite) };

        var (job, _) = await Run(OperationPlan.Move([Ref(P("s", "dir"))], L(P("d"))), ui);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal("new", File.ReadAllText(P("d", "dir", "a")));
        Assert.Equal("b", File.ReadAllText(P("d", "dir", "b")));
        Assert.False(Directory.Exists(P("s", "dir")));
    }

    [Fact, Requirement("F01")]
    public async Task Move_across_volumes_copies_then_deletes_the_source()
    {
        if (await OtherVolume() is not { } other)
        {
            Assert.Skip("no second volume (/dev/shm on another tmpfs)");
            return;
        }
        var tree = Dir("tree");
        Put("payload", "tree", "sub", "file");
        File.CreateSymbolicLink(P("tree", "lnk"), "sub/file");

        var (job, report) = await Run(OperationPlan.Move([Ref(tree)], L(other)));

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Empty(report.Failures);
        Assert.False(Directory.Exists(tree));
        Assert.Equal("payload", File.ReadAllText(Path.Combine(other, "tree", "sub", "file")));
        Assert.Equal("sub/file", new FileInfo(Path.Combine(other, "tree", "lnk")).LinkTarget);
    }

    [Fact, Requirement("F01"), Requirement("F03")]
    public async Task Cancelled_move_across_volumes_keeps_the_source_and_leaves_no_partial_target()
    {
        if (await OtherVolume() is not { } other)
        {
            Assert.Skip("no second volume (/dev/shm on another tmpfs)");
            return;
        }
        var big = P("big.bin");
        await using (var f = File.Create(big))
            f.SetLength(32L * FileOperations.BufferSize);

        var (job, report) = _ops.Enqueue(_engine, "move", OperationPlan.Move([Ref(big)], L(other)));
        var paused = new TaskCompletionSource();
        job.Changed += j =>
        {
            if (j.Progress.DoneBytes > 0)
            {
                j.Pause();
                if (j.State == JobState.Paused)
                    paused.TrySetResult();
            }
        };
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        job.Cancel();
        await report.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Equal(32L * FileOperations.BufferSize, new FileInfo(big).Length);
        Assert.Empty(Directory.EnumerateFileSystemEntries(other)); // neither the target nor a temp file
    }

    [Fact, Requirement("F04")]
    public async Task Delete_is_recursive_and_reports_what_could_not_be_removed()
    {
        if (Environment.UserName == "root")
            Assert.Skip("root ignores permissions");
        Put("1", "t", "keep-me", "x");
        Put("2", "t", "a", "b", "c");
        Put("3", "t", "file");
        File.SetUnixFileMode(P("t", "keep-me"), (UnixFileMode)0x16D); // 0555: entries cannot be removed

        var (job, report) = await Run(OperationPlan.Delete([Ref(P("t", "a")), Ref(P("t", "file")), Ref(P("t", "keep-me"))], useTrash: false));

        Assert.Equal(JobState.PartiallySucceeded, job.State);
        Assert.False(Directory.Exists(P("t", "a")));
        Assert.False(File.Exists(P("t", "file")));
        Assert.True(File.Exists(P("t", "keep-me", "x")));
        Assert.Equal(FileSystemError.AccessDenied, Assert.Single(report.Failures).Error);
        Assert.Equal(2, report.Completed.Count);
    }

    [Fact, Requirement("F03")]
    public async Task Retry_after_the_cause_was_fixed_succeeds()
    {
        if (Environment.UserName == "root")
            Assert.Skip("root ignores permissions");
        var src = Put("x", "f");
        var dst = Dir("ro");
        File.SetUnixFileMode(dst, (UnixFileMode)0x16D);
        var ui = new ScriptedUi
        {
            OnError = (_, ex) =>
            {
                File.SetUnixFileMode(dst, (UnixFileMode)0x1ED);
                return ex.Error == FileSystemError.AccessDenied ? ErrorChoice.Retry : ErrorChoice.Abort;
            },
        };

        var (job, _) = await Run(OperationPlan.Copy([Ref(src)], L(dst)), ui);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Single(ui.Errors);
        Assert.Equal("x", File.ReadAllText(Path.Combine(dst, "f")));
    }

    [Fact, Requirement("F03")]
    public async Task Abort_from_an_error_cancels_the_job()
    {
        if (Environment.UserName == "root")
            Assert.Skip("root ignores permissions");
        var a = Put("a", "a");
        var b = Put("b", "b");
        var dst = Dir("ro");
        File.SetUnixFileMode(dst, (UnixFileMode)0x16D);
        var ui = new ScriptedUi { OnError = (_, _) => ErrorChoice.Abort };

        var (job, _) = await Run(OperationPlan.Copy([Ref(a), Ref(b)], L(dst)), ui);

        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Single(ui.Errors);
    }

    [Fact, Requirement("F01")]
    public async Task Rename_changes_the_name_in_place()
    {
        var f = Put("x", "old.txt");
        var (job, _) = await Run(OperationPlan.Rename(Ref(f), N("new.txt")));
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal("x", File.ReadAllText(P("new.txt")));
        Assert.False(File.Exists(f));
    }

    [Fact, Requirement("F01")]
    public async Task Creates_nested_directories_and_accepts_existing_levels()
    {
        Dir("a");
        var first = await _ops.CreateDirectoriesAsync(L(_root), "a/b/c", Ct);
        Assert.Equal("a", first.Display);
        Assert.True(Directory.Exists(P("a", "b", "c")));
        var ex = await Assert.ThrowsAsync<FileSystemException>(() => _ops.CreateDirectoriesAsync(L(_root), "a/b/c", Ct));
        Assert.Equal(FileSystemError.AlreadyExists, ex.Error);
    }

    [Fact, Requirement("P08")]
    public async Task Measures_a_directory_tree()
    {
        Put("12345", "m", "a");
        Put("123", "m", "s", "b");
        File.CreateSymbolicLink(P("m", "l"), "/");
        var size = await _ops.MeasureAsync(L(P("m")), Ct);
        Assert.Equal(new TreeSize(8, 3, 1), size);
    }

    // ---- trash ----

    [Fact, Requirement("F04")]
    public async Task Trash_moves_items_with_info_and_restores_them()
    {
        var trash = new FreeDesktopTrash(_fs, P("Trash"));
        var ops = new FileOperations(_providers, trash);
        var f = Put("content", "docs", "file with space.txt");
        var g = Put("other", "docs2", "file with space.txt");

        var (job, report) = await Run(OperationPlan.Delete([Ref(f), Ref(g)], useTrash: true), ops: ops);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(2, report.Completed.Count);
        Assert.False(File.Exists(f));
        var items = (await trash.ListAsync(Ct)).OrderBy(i => i.Name.Display).ToList();
        Assert.Equal(["file with space.2.txt", "file with space.txt"], items.Select(i => i.Name.Display));
        Assert.Contains("Path=" + P("docs").Replace(" ", "%20", StringComparison.Ordinal) + "/file%20with%20space.txt",
            File.ReadAllText(P("Trash", "info", "file with space.txt.trashinfo")));
        var first = items.Single(i => i.OriginalLocation.DisplayPath == f);
        Assert.NotNull(first.DeletedAt);

        await trash.RestoreAsync(first, Ct);
        Assert.Equal("content", File.ReadAllText(f));
        Assert.Single(await trash.ListAsync(Ct));

        await trash.EmptyAsync(Ct);
        Assert.Empty(await trash.ListAsync(Ct));
        Assert.Empty(Directory.EnumerateFileSystemEntries(P("Trash", "files")));
    }

    [Fact, Requirement("F04")]
    public async Task Trash_on_another_volume_asks_before_deleting_permanently()
    {
        if (await OtherVolume() is not { } other)
        {
            Assert.Skip("no second volume (/dev/shm on another tmpfs)");
            return;
        }
        var trash = new FreeDesktopTrash(_fs, Path.Combine(other, "Trash"));
        var ops = new FileOperations(_providers, trash);
        var keep = Put("1", "keep");
        var drop = Put("2", "drop");
        var answers = new Queue<bool>([false, true]);
        var ui = new ScriptedUi { OnTrashUnavailable = _ => new TrashFallbackDecision(answers.Dequeue()) };

        var (_, report) = await Run(OperationPlan.Delete([Ref(keep), Ref(drop)], useTrash: true), ui, ops);

        Assert.True(File.Exists(keep));
        Assert.False(File.Exists(drop));
        Assert.Single(report.Skipped);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(other, "Trash", "info")));
    }

    [Fact]
    public void Trash_path_escaping_round_trips_raw_bytes()
    {
        byte[] raw = [(byte)'/', (byte)'a', (byte)' ', 0xFF, (byte)'%', (byte)'é' /* truncated on purpose */];
        var escaped = FreeDesktopTrash.Escape(raw);
        Assert.Equal("/a%20%FF%25%E9", escaped);
        Assert.Equal(raw, FreeDesktopTrash.Unescape(escaped));
    }
}
