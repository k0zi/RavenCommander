using RavenCommander.Archives;
using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

public sealed class ExtfsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-extfs-").FullName;
    private readonly ProviderRegistry _providers = new();

    public ExtfsTests() => _providers.Register(new LocalFileSystemProvider());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileName N(string name) => FileName.FromString(name);

    /// <summary>An extfs script in the MC protocol, backed by tar.</summary>
    private string Script()
    {
        var path = P("tarfs");
        File.WriteAllText(path, """
            #!/bin/sh
            cmd="$1"; archive="$2"
            case "$cmd" in
              list)    tar tvf "$archive" ;;
              copyout) tar xOf "$archive" "$3" > "$4" ;;
              copyin)  d=$(mktemp -d); mkdir -p "$d/$(dirname "$3")"; cp "$4" "$d/$3"; tar rf "$archive" -C "$d" "$3"; rm -rf "$d" ;;
              rm)      tar --delete -f "$archive" "$3" ;;
              mkdir)   d=$(mktemp -d); mkdir -p "$d/$3"; tar rf "$archive" -C "$d" "$3"; rm -rf "$d" ;;
              *)       exit 1 ;;
            esac
            """);
        File.SetUnixFileMode(path, (UnixFileMode)0x1ED);
        return path;
    }

    [Fact, Requirement("A04")]
    public async Task Extfs_scripts_list_extract_store_and_delete()
    {
        Directory.CreateDirectory(P("src", "docs"));
        File.WriteAllText(P("src", "docs", "a.txt"), "alpha");
        File.WriteAllText(P("src", "b.txt"), "beta");
        var tar = new System.Diagnostics.ProcessStartInfo("tar") { WorkingDirectory = P("src") };
        foreach (var a in new[] { "cf", P("pack.tfs"), "docs", "b.txt" })
            tar.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(tar)!)
            await p.WaitForExitAsync(Ct);

        using var extfs = new ExtfsProvider(_providers, [new ExtfsHandler("*.tfs", Script())], P("cache"));
        _providers.Register(extfs);
        var root = await extfs.MountAsync(new FileRef(L(_root), N("pack.tfs")), Ct);
        var names = new List<string>();
        await foreach (var b in extfs.ListAsync(root, Ct))
            names.AddRange(b.Select(e => e.Name.Display));
        Assert.Equal(["b.txt", "docs"], names.Order());
        Assert.Equal(5, (await extfs.StatAsync(root.Child(N("docs")), N("a.txt"), Ct)).Size);

        // extraction and storing go through the file operations
        Directory.CreateDirectory(P("out"));
        var (job, report) = new FileOperations(_providers).Enqueue(new JobEngine(), "x", OperationPlan.Copy([new FileRef(root, N("docs"))], L(P("out"))));
        Assert.Empty((await report.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Failures);
        await job.Completion;
        Assert.Equal("alpha", File.ReadAllText(P("out", "docs", "a.txt")));

        File.WriteAllText(P("new.txt"), "fresh");
        var (job2, report2) = new FileOperations(_providers).Enqueue(new JobEngine(), "y", OperationPlan.Copy([new FileRef(L(_root), N("new.txt"))], root));
        Assert.Empty((await report2.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Failures);
        await job2.Completion;
        await using (var s = await extfs.OpenReadAsync(root, N("new.txt"), Ct))
            Assert.Equal("fresh", new StreamReader(s).ReadToEnd());

        await extfs.DeleteAsync(root, N("b.txt"), Ct);
        names.Clear();
        await foreach (var b in extfs.ListAsync(root, Ct))
            names.AddRange(b.Select(e => e.Name.Display));
        Assert.Equal(["docs", "new.txt"], names.Order());

        extfs.Unmount(root);
        Assert.Empty(Directory.GetFileSystemEntries(P("cache")));
    }

    [Theory, Requirement("A04")]
    [InlineData("-rw-r--r-- 1 root root 1234 Jan 31 12:00 dir/file name.txt", "dir/file name.txt", 1234, false)]
    [InlineData("drwxr-xr-x 2 me me 0 Feb  3  2021 sub", "sub", 0, true)]
    [InlineData("-rw-r--r-- me/me 5 2024-01-31 12:00 ./x.bin", "x.bin", 5, false)]
    [InlineData("lrwxrwxrwx 1 a b 3 Mar 1 10:10 link -> target", "link", 3, false)]
    public void Parses_ls_style_listings(string line, string name, long size, bool dir)
    {
        var e = ExtfsProvider.ParseListLine(line)!;
        Assert.Equal(name, e.Key);
        Assert.Equal(size, e.Size);
        Assert.Equal(dir, e.IsDirectory);
        if (line.StartsWith('l'))
            Assert.Equal("target", e.LinkTarget);
        Assert.Null(ExtfsProvider.ParseListLine("total 12"));
    }
}
