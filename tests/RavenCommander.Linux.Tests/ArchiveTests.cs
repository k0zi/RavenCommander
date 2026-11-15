using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using RavenCommander.Archives;
using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

public sealed class ArchiveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-arch-").FullName;
    private readonly ProviderRegistry _providers = new();
    private readonly ArchiveProvider _archives;
    private readonly FileOperations _ops;

    public ArchiveTests()
    {
        _providers.Register(new LocalFileSystemProvider());
        _archives = new ArchiveProvider(_providers, Path.Combine(_root, ".tmp"));
        _providers.Register(_archives);
        _ops = new FileOperations(_providers);
    }

    public void Dispose()
    {
        _archives.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileName N(string name) => FileName.FromString(name);
    private FileRef R(params string[] parts) => new(L(Path.GetDirectoryName(P(parts))!), N(Path.GetFileName(P(parts))));

    private void Tree()
    {
        Directory.CreateDirectory(P("src", "sub"));
        File.WriteAllText(P("src", "a.txt"), "alpha");
        File.WriteAllText(P("src", "sub", "b.sh"), "#!/bin/sh\necho b\n");
        File.SetUnixFileMode(P("src", "sub", "b.sh"), (UnixFileMode)0x1ED);
        File.CreateSymbolicLink(P("src", "link"), "a.txt");
    }

    private async Task<List<FileEntry>> List(Location dir)
    {
        var all = new List<FileEntry>();
        await foreach (var b in _archives.ListAsync(dir, Ct))
            all.AddRange(b);
        return all;
    }

    private async Task<string> Read(Location dir, string name)
    {
        await using var s = await _archives.OpenReadAsync(dir, N(name), Ct);
        using var r = new StreamReader(s);
        return await r.ReadToEndAsync(Ct);
    }

    private async Task<OperationReport> Run(OperationPlan plan)
    {
        var (job, report) = _ops.Enqueue(new JobEngine(), "t", plan);
        var r = await report.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await job.Completion;
        return r;
    }

    [Theory, Requirement("A01"), Requirement("A02")]
    [InlineData("pack.zip", ArchiveFormat.Zip)]
    [InlineData("pack.tar.gz", ArchiveFormat.TarGz)]
    [InlineData("pack.tar.bz2", ArchiveFormat.TarBz2)]
    [InlineData("pack.tar.zst", ArchiveFormat.TarZst)]
    public async Task Packs_browses_and_extracts_with_modes_and_links(string name, ArchiveFormat format)
    {
        Tree();
        await new ArchiveWriter(_providers).CreateAsync([R("src")], L(_root), N(name), format, CompressionLevel.Optimal, null, Ct);
        var root = await _archives.MountAsync(R(name), Ct);
        Assert.Equal(["src"], (await List(root)).Select(e => e.Name.Display));
        var src = root.Child(N("src"));
        var entries = (await List(src)).ToDictionary(e => e.Name.Display);
        Assert.Equal(FileKind.SymbolicLink, entries["link"].Kind);
        Assert.Equal(FileKind.File, entries["link"].LinkTargetKind);
        Assert.Equal("alpha", await Read(src, "a.txt"));
        Assert.Equal(0x1EDu, (await _archives.StatAsync(src.Child(N("sub")), N("b.sh"), Ct)).Mode);
        Assert.Equal(_archives.OuterOf(root), R(name));

        // extraction is an ordinary copy out of the archive
        Directory.CreateDirectory(P("out"));
        var report = await Run(OperationPlan.Copy([new FileRef(root, N("src"))], L(P("out"))));
        Assert.Empty(report.Failures);
        Assert.Equal("#!/bin/sh\necho b\n", File.ReadAllText(P("out", "src", "sub", "b.sh")));
        Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(P("out", "src", "sub", "b.sh")));
        Assert.Equal("a.txt", new FileInfo(P("out", "src", "link")).LinkTarget);
    }

    [Theory, Requirement("A02")]
    [InlineData("m.zip", ArchiveFormat.Zip)]
    [InlineData("m.tar.gz", ArchiveFormat.TarGz)]
    public async Task Copying_into_moving_and_deleting_rewrite_the_archive_once(string name, ArchiveFormat format)
    {
        Tree();
        await new ArchiveWriter(_providers).CreateAsync([R("src")], L(_root), N(name), format, CompressionLevel.Fastest, null, Ct);
        File.WriteAllText(P("new.txt"), "new");
        File.WriteAllText(P("other.txt"), "other");
        var root = await _archives.MountAsync(R(name), Ct);
        var src = root.Child(N("src"));

        var report = await Run(OperationPlan.Copy([R("new.txt"), R("other.txt")], src));
        Assert.Empty(report.Failures);
        // the archive on disk was rewritten and reread
        using (var check = name.EndsWith(".zip", StringComparison.Ordinal) ? ZipFile.OpenRead(P(name)) : null)
            if (check != null)
                Assert.Contains(check.Entries, e => e.FullName == "src/new.txt");
        Assert.Equal("new", await Read(src, "new.txt"));

        Assert.Empty((await Run(OperationPlan.Move([new FileRef(src, N("other.txt"))], src.Child(N("sub"))))).Failures);
        Assert.Empty((await Run(OperationPlan.Delete([new FileRef(src, N("a.txt"))], useTrash: false))).Failures);

        _archives.Unmount(root);
        root = await _archives.MountAsync(R(name), Ct);
        src = root.Child(N("src"));
        Assert.Equal(["link", "new.txt", "sub"], (await List(src)).Select(e => e.Name.Display).Order());
        Assert.Equal("other", await Read(src.Child(N("sub")), "other.txt"));
        Assert.Equal("#!/bin/sh\necho b\n", await Read(src.Child(N("sub")), "b.sh")); // untouched entries survive
        _archives.Unmount(root);
        Assert.Empty(Directory.GetFiles(P(".tmp"))); // staged files and copies cleaned up
    }

    [Fact, Requirement("A03")]
    public async Task Malicious_tar_entries_are_refused()
    {
        await using (var file = File.Create(P("evil.tar")))
        await using (var tar = new TarWriter(file, TarEntryFormat.Pax))
        {
            async Task Add(TarEntryType type, string path, string? link = null)
            {
                var e = new PaxTarEntry(type, path);
                if (link != null)
                    e.LinkName = link;
                if (type == TarEntryType.RegularFile)
                    e.DataStream = new MemoryStream("x"u8.ToArray());
                await tar.WriteEntryAsync(e, Ct);
            }
            await Add(TarEntryType.RegularFile, "ok.txt");
            await Add(TarEntryType.RegularFile, "../escape.txt");
            await Add(TarEntryType.RegularFile, "/etc/abs.txt");
            await Add(TarEntryType.SymbolicLink, "etc", "/etc");
            await Add(TarEntryType.RegularFile, "etc/passwd");
            await Add(TarEntryType.SymbolicLink, "up", "../../outside");
            await Add(TarEntryType.SymbolicLink, "inside", "ok.txt");
            await Add(TarEntryType.RegularFile, "dir/./deep/../../x");
        }
        var root = await _archives.MountAsync(R("evil.tar"), Ct);
        Assert.Equal(["inside", "ok.txt"], (await List(root)).Select(e => e.Name.Display).Order());
        Assert.Equal(6, _archives.Warnings(root).Count);
        Directory.CreateDirectory(P("x", "y"));
        Assert.Empty((await Run(OperationPlan.Copy([new FileRef(root, N("ok.txt")), new FileRef(root, N("inside"))], L(P("x", "y"))))).Failures);
        Assert.Equal(["inside", "ok.txt"], Directory.GetFileSystemEntries(P("x", "y")).Select(Path.GetFileName).Order());
        Assert.False(File.Exists(P("x", "escape.txt")));
    }

    [Fact, Requirement("A03")]
    public async Task Limits_refuse_archive_bombs()
    {
        await using (var zip = new ZipArchive(File.Create(P("many.zip")), ZipArchiveMode.Create))
            for (var i = 0; i < 20; i++)
                zip.CreateEntry($"f{i}");
        var strict = new ArchiveProvider(_providers, Path.Combine(_root, ".tmp2")) { Limits = new ArchiveLimits { MaxEntries = 10 } };
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => strict.MountAsync(R("many.zip"), Ct));
        Assert.Contains("Suspicious", ex.Message, StringComparison.Ordinal);
        strict.Dispose();
    }

    [Fact, Requirement("A01")]
    public async Task Nested_archives_open_read_only_and_copy_between_archives()
    {
        Directory.CreateDirectory(P("inner"));
        File.WriteAllText(P("inner", "deep.txt"), "deep");
        await new ArchiveWriter(_providers).CreateAsync([R("inner", "deep.txt")], L(_root), N("inner.zip"), ArchiveFormat.Zip, CompressionLevel.Optimal, null, Ct);
        await new ArchiveWriter(_providers).CreateAsync([R("inner.zip")], L(_root), N("outer.tar.gz"), ArchiveFormat.TarGz, CompressionLevel.Optimal, null, Ct);
        var outer = await _archives.MountAsync(R("outer.tar.gz"), Ct);
        var inner = await _archives.MountAsync(new FileRef(outer, N("inner.zip")), Ct);
        Assert.Equal("deep", await Read(inner, "deep.txt"));
        Assert.Equal(outer, _archives.OuterOf(inner)!.Parent);
        var error = await Assert.ThrowsAsync<FileSystemException>(() => _archives.MkdirAsync(inner, N("x"), Ct));
        Assert.Equal(FileSystemError.ReadOnly, error.Error);

        // archive → archive
        await new ArchiveWriter(_providers).CreateAsync([R("inner", "deep.txt")], L(_root), N("target.tar"), ArchiveFormat.Tar, CompressionLevel.Optimal, null, Ct);
        var target = await _archives.MountAsync(R("target.tar"), Ct);
        await _archives.DeleteAsync(target, N("deep.txt"), Ct);
        await _archives.FlushAsync(target, Ct);
        Assert.Empty((await Run(OperationPlan.Copy([new FileRef(inner, N("deep.txt"))], target))).Failures);
        _archives.Unmount(target);
        Assert.Equal("deep", await Read(await _archives.MountAsync(R("target.tar"), Ct), "deep.txt"));
    }

    private static void Tool(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact, Requirement("A02")]
    public async Task Password_protected_and_7z_archives_are_read()
    {
        if (!File.Exists("/usr/bin/zip") || !File.Exists("/usr/bin/7z"))
        {
            Assert.Skip("zip / 7z is not installed.");
            return;
        }
        Directory.CreateDirectory(P("pw"));
        File.WriteAllText(P("pw", "secret.txt"), "titok");
        var psi = new ProcessStartInfo("zip") { WorkingDirectory = P("pw"), RedirectStandardOutput = true };
        foreach (var a in new[] { "-q", "-P", "jelszo", "../locked.zip", "secret.txt" })
            psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!)
            await p.WaitForExitAsync(Ct);
        Tool("7z", "a", "-bd", "-y", P("plain.7z"), P("pw", "secret.txt"));

        var asked = 0;
        _archives.PasswordRequest = _ => Task.FromResult<string?>(++asked == 1 ? "jelszo" : null);
        var locked = await _archives.MountAsync(R("locked.zip"), Ct);
        Assert.Equal(1, asked);
        Assert.Equal("titok", await Read(locked, "secret.txt"));
        Assert.Equal(FileSystemError.ReadOnly, (await Assert.ThrowsAsync<FileSystemException>(() => _archives.MkdirAsync(locked, N("x"), Ct))).Error);

        var seven = await _archives.MountAsync(R("plain.7z"), Ct);
        Assert.Equal("titok", await Read(seven, "secret.txt"));
        Assert.Equal(FileSystemError.ReadOnly, (await Assert.ThrowsAsync<FileSystemException>(() => _archives.MkdirAsync(seven, N("x"), Ct))).Error);
    }

    [Fact, Requirement("A02")]
    public async Task Integrity_test_finds_corruption()
    {
        File.WriteAllBytes(P("data.bin"), Enumerable.Range(0, 100_000).Select(i => (byte)(i * 7)).ToArray());
        await new ArchiveWriter(_providers).CreateAsync([R("data.bin")], L(_root), N("t.zip"), ArchiveFormat.Zip, CompressionLevel.NoCompression, null, Ct);
        var ok = await _archives.MountAsync(R("t.zip"), Ct);
        Assert.Empty(await _archives.TestAsync(ok, null, Ct));
        _archives.Unmount(ok);
        var bytes = File.ReadAllBytes(P("t.zip"));
        bytes[5000] ^= 0xFF; // inside the stored data: the CRC no longer matches
        File.WriteAllBytes(P("bad.zip"), bytes);
        var bad = await _archives.MountAsync(R("bad.zip"), Ct);
        Assert.NotEmpty(await _archives.TestAsync(bad, null, Ct));
    }

    [Fact, Requirement("A02")]
    public async Task Seven_zip_writes_encrypted_split_archives_that_open_from_the_first_volume()
    {
        if (!SevenZipTool.IsAvailable)
        {
            Assert.Skip("7-Zip (7z) is not installed.");
            return;
        }
        Tree();
        var big = new byte[300_000];
        new Random(9).NextBytes(big);
        File.WriteAllBytes(P("src", "sub", "big.bin"), big);
        Directory.CreateDirectory(P("out"));
        var made = await SevenZipTool.CreateAsync([P("src", "a.txt"), P("src", "sub")], P("out"), "csomag.7z",
            new SevenZipOptions { Level = 0, Password = "jel szó", VolumeSize = SevenZipTool.ParseSize("100k")!.Value }, Ct);
        Assert.Equal(["csomag.7z.001", "csomag.7z.002", "csomag.7z.003"], made); // 300 kB in 100 KiB volumes
        Assert.Equal(made, Directory.GetFiles(P("out")).Select(Path.GetFileName).Order(StringComparer.Ordinal)); // no temporary leftovers
        // an existing name is never replaced
        await Assert.ThrowsAsync<IOException>(() => SevenZipTool.CreateAsync([P("src", "a.txt")], P("out"), "csomag.7z", new SevenZipOptions(), Ct));

        Assert.True(ArchiveProvider.IsArchive(N("csomag.7z.001")));
        Assert.False(ArchiveProvider.IsArchive(N("csomag.7z.002")));
        var asked = 0;
        _archives.PasswordRequest = _ => Task.FromResult<string?>(++asked == 1 ? "jel szó" : null);
        var root = await _archives.MountAsync(R("out", "csomag.7z.001"), Ct);
        Assert.Equal(1, asked); // the names are encrypted too
        Assert.Equal(["a.txt", "sub"], (await List(root)).Select(e => e.Name.Display).Order());
        Assert.Equal("alpha", await Read(root, "a.txt"));
        await using (var s = await _archives.OpenReadAsync(root.Child(N("sub")), N("big.bin"), Ct))
        {
            using var copy = new MemoryStream();
            await s.CopyToAsync(copy, Ct);
            Assert.Equal(big, copy.ToArray());
        }

        // ZIP with AES, one file
        var zip = await SevenZipTool.CreateAsync([P("src", "a.txt")], P("out"), "z.zip", new SevenZipOptions { Type = "zip", Password = "pw" }, Ct);
        Assert.Equal(["z.zip"], zip);
        Assert.Equal(1234567L, SevenZipTool.ParseSize("1234567"));
        Assert.Equal(700L << 20, SevenZipTool.ParseSize("700M"));
        Assert.Null(SevenZipTool.ParseSize("x"));
    }
}
