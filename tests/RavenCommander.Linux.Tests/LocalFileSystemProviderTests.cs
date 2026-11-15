using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

public sealed class LocalFileSystemProviderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-test-").FullName;
    private readonly LocalFileSystemProvider _fs = new();
    private Location Root => Location.LocalFromPath(_root);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        // make everything removable again (permission tests)
        foreach (var d in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
            File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    private async Task<List<FileEntry>> ListAll(Location l)
    {
        var all = new List<FileEntry>();
        await foreach (var batch in _fs.ListAsync(l, Ct))
            all.AddRange(batch);
        return all;
    }

    private async Task WriteFile(Location parent, FileName name, string content, bool overwrite = false)
    {
        await using var session = await _fs.BeginWriteAsync(parent, name, new WriteOptions { Overwrite = overwrite }, Ct);
        await session.Stream.WriteAsync(Encoding.UTF8.GetBytes(content), Ct);
        await session.CommitAsync(Ct);
    }

    private static FileName N(string s) => FileName.FromString(s);

    [Fact, Requirement("M0")]
    public async Task Lists_files_directories_and_metadata()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "hello");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        var entries = await ListAll(Root);
        Assert.Equal(["a.txt", "sub"], entries.Select(e => e.Name.Display).Order());
        var file = entries.Single(e => e.Name.Display == "a.txt");
        Assert.Equal(FileKind.File, file.Kind);
        Assert.Equal(5, file.Size);
        Assert.NotNull(file.Identity);
        Assert.True(Math.Abs((file.Modified - DateTimeOffset.Now).TotalMinutes) < 5);
        Assert.Equal(FileKind.Directory, entries.Single(e => e.Name.Display == "sub").Kind);
    }

    [Fact, Requirement("M0")]
    public async Task Invalid_utf8_name_can_be_created_listed_opened_and_deleted()
    {
        var bad = FileName.FromBytes([(byte)'x', 0xFF, 0xFE, (byte)'.', (byte)'t']);
        await WriteFile(Root, bad, "raw");
        var entry = Assert.Single(await ListAll(Root));
        Assert.Equal(bad, entry.Name);
        Assert.False(entry.Name.IsValidUtf8);
        await using (var s = await _fs.OpenReadAsync(Root, entry.Name, Ct))
        using (var r = new StreamReader(s))
            Assert.Equal("raw", await r.ReadToEndAsync(Ct));
        await _fs.DeleteAsync(Root, entry.Name, Ct);
        Assert.Empty(await ListAll(Root));
    }

    [Fact, Requirement("M0")]
    public async Task Large_directory_is_listed_in_batches()
    {
        for (var i = 0; i < 2000; i++)
            File.WriteAllText(Path.Combine(_root, $"f{i:D5}"), "");
        var batches = 0;
        var total = 0;
        await foreach (var batch in _fs.ListAsync(Root, Ct))
        {
            batches++;
            total += batch.Count;
            Assert.True(batch.Count <= LocalFileSystemProvider.BatchSize);
        }
        Assert.Equal(2000, total);
        Assert.True(batches >= 4);
    }

    [Fact, Requirement("F06")]
    public async Task Symlinks_report_target_kind_and_broken_links()
    {
        Directory.CreateDirectory(Path.Combine(_root, "dir"));
        File.CreateSymbolicLink(Path.Combine(_root, "to-dir"), "dir");
        File.CreateSymbolicLink(Path.Combine(_root, "broken"), "missing");
        File.CreateSymbolicLink(Path.Combine(_root, "loop1"), "loop2");
        File.CreateSymbolicLink(Path.Combine(_root, "loop2"), "loop1");
        var entries = (await ListAll(Root)).ToDictionary(e => e.Name.Display);

        var toDir = entries["to-dir"];
        Assert.Equal(FileKind.SymbolicLink, toDir.Kind);
        Assert.Equal(FileKind.Directory, toDir.LinkTargetKind);
        Assert.True(toDir.IsDirectoryLike);
        Assert.Equal("dir"u8.ToArray(), toDir.LinkTarget);

        Assert.True(entries["broken"].IsBrokenLink);
        Assert.Equal("missing"u8.ToArray(), entries["broken"].LinkTarget);
        Assert.True(entries["loop1"].IsBrokenLink);
    }

    [Fact, Requirement("F01")]
    public async Task Uncommitted_write_leaves_no_trace()
    {
        await using (var session = await _fs.BeginWriteAsync(Root, N("target"), WriteOptions.Default, Ct))
            await session.Stream.WriteAsync("partial"u8.ToArray(), Ct);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact, Requirement("F02")]
    public async Task Commit_does_not_clobber_unless_overwrite()
    {
        await WriteFile(Root, N("f"), "one");
        var ex = await Assert.ThrowsAsync<FileSystemException>(() => WriteFile(Root, N("f"), "two"));
        Assert.Equal(FileSystemError.AlreadyExists, ex.Error);
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "f")));
        Assert.Single(Directory.EnumerateFileSystemEntries(_root)); // temp file removed
        await WriteFile(Root, N("f"), "three", overwrite: true);
        Assert.Equal("three", File.ReadAllText(Path.Combine(_root, "f")));
    }

    [Fact, Requirement("F01")]
    public async Task Mkdir_rename_and_delete()
    {
        await _fs.MkdirAsync(Root, N("d"), Ct);
        await WriteFile(Root, N("x"), "data");
        await _fs.RenameAsync(Root, N("x"), Root.Child(N("d")), N("y"), overwrite: false, Ct);
        Assert.True(File.Exists(Path.Combine(_root, "d", "y")));

        var notEmpty = await Assert.ThrowsAsync<FileSystemException>(() => _fs.DeleteAsync(Root, N("d"), Ct));
        Assert.Equal(FileSystemError.DirectoryNotEmpty, notEmpty.Error);

        await _fs.DeleteAsync(Root.Child(N("d")), N("y"), Ct);
        await _fs.DeleteAsync(Root, N("d"), Ct);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact, Requirement("F01")]
    public async Task Rename_without_overwrite_refuses_existing_target()
    {
        await WriteFile(Root, N("a"), "A");
        await WriteFile(Root, N("b"), "B");
        var ex = await Assert.ThrowsAsync<FileSystemException>(() => _fs.RenameAsync(Root, N("a"), Root, N("b"), false, Ct));
        Assert.Equal(FileSystemError.AlreadyExists, ex.Error);
        Assert.Equal("B", File.ReadAllText(Path.Combine(_root, "b")));
    }

    [Fact, Requirement("F06")]
    public async Task Creates_symbolic_and_hard_links()
    {
        await WriteFile(Root, N("orig"), "o");
        await _fs.MakeLinkAsync(Root, N("sym"), LinkKind.Symbolic, "orig"u8.ToArray(), Ct);
        await _fs.MakeLinkAsync(Root, N("hard"), LinkKind.Hard, Root.Child(N("orig")).ToPathBytes(), Ct);
        var sym = await _fs.StatAsync(Root, N("sym"), Ct);
        var hard = await _fs.StatAsync(Root, N("hard"), Ct);
        var orig = await _fs.StatAsync(Root, N("orig"), Ct);
        Assert.Equal(FileKind.SymbolicLink, sym.Kind);
        Assert.Equal(FileKind.File, sym.LinkTargetKind);
        Assert.Equal(orig.Identity, hard.Identity);
        Assert.Equal(2UL, orig.LinkCount);
    }

    [Fact, Requirement("F05")]
    public async Task Sets_mode_and_times()
    {
        await WriteFile(Root, N("m"), "m");
        var when = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await _fs.SetMetadataAsync(Root, N("m"), new MetadataChange { Mode = 0x1A4 /* 0644 */, Modified = when }, Ct);
        var st = await _fs.StatAsync(Root, N("m"), Ct);
        Assert.Equal(0x1A4u, st.Mode);
        Assert.Equal(when, st.Modified);
    }

    [Fact, Requirement("M1")]
    public async Task Access_denied_is_classified()
    {
        if (Environment.UserName == "root")
            Assert.Skip("root ignores permissions");
        var locked = Path.Combine(_root, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        var ex = await Assert.ThrowsAsync<FileSystemException>(() => ListAll(Location.LocalFromPath(locked)));
        Assert.Equal(FileSystemError.AccessDenied, ex.Error);
        Assert.Equal(13, ex.NativeError);
    }

    [Fact]
    public async Task Missing_entry_is_not_found()
    {
        var ex = await Assert.ThrowsAsync<FileSystemException>(() => _fs.StatAsync(Root, N("nope"), Ct));
        Assert.Equal(FileSystemError.NotFound, ex.Error);
    }

    [Fact]
    public async Task Reports_free_space()
    {
        var space = await _fs.GetSpaceAsync(Root, Ct);
        Assert.NotNull(space);
        Assert.True(space.Total > 0);
        Assert.InRange(space.Available, 0, space.Total);
    }

    [Fact, Requirement("P08")]
    public async Task Watch_reports_changes()
    {
        using var watch = _fs.Watch(Root);
        if (watch is null && !InotifyAvailable(_root))
        {
            Assert.Skip("inotify is unavailable on this machine (user watch limit exhausted)");
            return;
        }
        Assert.NotNull(watch);
        var changed = new TaskCompletionSource<WatchChange>(TaskCreationOptions.RunContinuationsAsynchronously);
        watch.Changed += c => changed.TrySetResult(c);
        // under heavy parallel I/O the first event can be late: keep producing changes until one arrives
        var deadline = DateTime.UtcNow.AddSeconds(15);
        for (var i = 0; !changed.Task.IsCompleted && DateTime.UtcNow < deadline; i++)
        {
            File.WriteAllText(Path.Combine(_root, $"new{i}"), "");
            await Task.WhenAny(changed.Task, Task.Delay(500, Ct));
        }
        var change = await changed.Task.WaitAsync(TimeSpan.FromSeconds(1), Ct);
        Assert.False(change.RequiresFullReload);
    }

    private static bool InotifyAvailable(string path)
    {
        using var probe = new FileSystemWatcher(path);
        var failed = false;
        probe.Error += (_, _) => failed = true;
        try
        {
            probe.EnableRaisingEvents = true;
        }
        catch (IOException)
        {
            return false;
        }
        return !failed;
    }

    [Fact]
    public void Watch_is_not_offered_for_invalid_utf8_paths()
    {
        var bad = Root.Child(FileName.FromBytes([0xFF]));
        Assert.False(_fs.GetCapabilities(bad).HasFlag(ProviderCapabilities.Watch));
        Assert.Null(_fs.Watch(bad));
    }
}
