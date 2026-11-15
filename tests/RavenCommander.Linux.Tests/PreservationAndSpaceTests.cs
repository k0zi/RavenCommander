using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

/// <summary>
/// A local provider whose writes behave like a full volume after <c>limit</c> bytes: the rest goes to
/// /dev/full, so the error is the real ENOSPC the kernel and .NET produce.
/// </summary>
internal sealed class FullVolumeProvider(LocalFileSystemProvider inner, long limit) : IFileSystemProvider
{
    public ProviderId Id => inner.Id;
    public ProviderCapabilities GetCapabilities(Location location) => inner.GetCapabilities(location);
    public IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory, CancellationToken ct) => inner.ListAsync(directory, ct);
    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken ct) => inner.StatAsync(parent, name, ct);
    public Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken ct) => inner.OpenReadAsync(parent, name, ct);
    public Task MkdirAsync(Location parent, FileName name, CancellationToken ct) => inner.MkdirAsync(parent, name, ct);
    public Task RenameAsync(Location sp, FileName sn, Location tp, FileName tn, bool overwrite, CancellationToken ct) => inner.RenameAsync(sp, sn, tp, tn, overwrite, ct);
    public Task DeleteAsync(Location parent, FileName name, CancellationToken ct) => inner.DeleteAsync(parent, name, ct);
    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken ct) => inner.MakeLinkAsync(parent, name, kind, target, ct);
    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken ct) => inner.SetMetadataAsync(parent, name, change, ct);
    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken ct) => inner.GetSpaceAsync(location, ct);
    public IDirectoryWatch? Watch(Location directory) => inner.Watch(directory);

    public async Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken ct) =>
        new Session(await inner.BeginWriteAsync(parent, name, options, ct), limit);

    private sealed class Session(IWriteSession inner, long limit) : IWriteSession
    {
        public Stream Stream { get; } = new FullAfter(inner.Stream, limit);
        public Task CommitAsync(CancellationToken ct) => inner.CommitAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class FullAfter(Stream inner, long limit) : Stream
    {
        private readonly FileStream _full = new("/dev/full", FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1);
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            var room = (int)Math.Max(0, Math.Min(count, limit - _written));
            inner.Write(buffer, offset, room);
            _written += room;
            if (room < count)
            {
                _full.Write(buffer, offset + room, count - room);
                _full.Flush(); // ENOSPC
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Write(buffer.ToArray(), 0, buffer.Length);
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _full.Dispose();
            base.Dispose(disposing);
        }
    }
}

public sealed class PreservationAndSpaceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-pres-").FullName;
    private readonly LocalFileSystemProvider _fs = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileName N(string name) => FileName.FromString(name);

    private static async Task<(Job Job, OperationReport Report)> Run(FileOperations ops, OperationPlan plan, IOperationUi? ui = null)
    {
        var (job, report) = ops.Enqueue(new JobEngine(), "test", plan, ui);
        var r = await report.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await job.Completion;
        return (job, r);
    }

    /// <summary>POSIX ACL in the kernel's xattr format: owner rw, user 12345 r, group r, mask r, other none.</summary>
    private static byte[] Acl()
    {
        var b = new List<byte>();
        void U16(int v) => b.AddRange(BitConverter.GetBytes((ushort)v));
        void U32(uint v) => b.AddRange(BitConverter.GetBytes(v));
        U32(2); // version
        void Entry(int tag, int perm, uint id) { U16(tag); U16(perm); U32(id); }
        Entry(0x01, 6, uint.MaxValue); // USER_OBJ
        Entry(0x02, 4, 12345);         // USER
        Entry(0x04, 4, uint.MaxValue); // GROUP_OBJ
        Entry(0x10, 4, uint.MaxValue); // MASK
        Entry(0x20, 0, uint.MaxValue); // OTHER
        return [.. b];
    }

    [Fact, Requirement("F05")]
    public async Task Copy_keeps_extended_attributes_and_acls()
    {
        Directory.CreateDirectory(P("src"));
        Directory.CreateDirectory(P("dst"));
        File.WriteAllText(P("src", "f"), "x");
        var src = L(P("src"));
        try
        {
            await _fs.SetExtendedAttributeAsync(src, N("f"), new ExtendedAttribute("user.comment", "hello"u8.ToArray()), Ct);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotSupported)
        {
            Assert.Skip("This file system has no user extended attributes.");
            return;
        }
        var acl = true;
        try
        {
            await _fs.SetExtendedAttributeAsync(src, N("f"), new ExtendedAttribute("system.posix_acl_access", Acl()), Ct);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotSupported)
        {
            acl = false;
        }
        var ops = new FileOperations(Registry(_fs));

        var (_, report) = await Run(ops, OperationPlan.Copy([new FileRef(src, N("f"))], L(P("dst"))));

        Assert.Empty(report.Failures);
        Assert.Empty(report.Warnings);
        var copied = await _fs.GetExtendedAttributesAsync(L(P("dst")), N("f"), Ct);
        Assert.Equal("hello"u8.ToArray(), copied.Single(a => a.Name == "user.comment").Value);
        if (acl)
        {
            var value = copied.Single(a => a.Name == "system.posix_acl_access").Value;
            Assert.Equal(12345u, BitConverter.ToUInt32(value, 4 + 8 + 4)); // the named user entry survived
        }

        // with preservation off, nothing extra is copied
        var (_, plain) = await Run(ops, OperationPlan.Copy([new FileRef(src, N("f"))], L(P("dst")),
            new OperationOptions { PreserveExtendedAttributes = false, Conflicts = ConflictChoice.RenameNew }));
        Assert.Empty(plain.Failures);
        Assert.DoesNotContain(await _fs.GetExtendedAttributesAsync(L(P("dst")), N("f (2)"), Ct), a => a.Name == "user.comment");
    }

    [Fact, Requirement("F02"), Requirement("F03")]
    public async Task A_full_volume_fails_the_file_and_leaves_no_partial_target()
    {
        Directory.CreateDirectory(P("src"));
        Directory.CreateDirectory(P("dst"));
        File.WriteAllBytes(P("src", "big"), new byte[256 * 1024]);
        File.WriteAllText(P("src", "small"), "ok");
        var ops = new FileOperations(Registry(new FullVolumeProvider(_fs, limit: 100 * 1024)));
        var ui = new ScriptedUi();

        var (job, report) = await Run(ops, OperationPlan.Copy(
            [new FileRef(L(P("src")), N("big")), new FileRef(L(P("src")), N("small"))], L(P("dst"))), ui);

        Assert.Equal(JobState.PartiallySucceeded, job.State);
        var failure = Assert.Single(report.Failures);
        Assert.Equal(FileSystemError.NoSpace, failure.Error);
        Assert.Equal(FileSystemError.NoSpace, Assert.Single(ui.Errors).Error); // asked: retry / skip / abort
        Assert.Equal(["small"], Directory.GetFileSystemEntries(P("dst")).Select(Path.GetFileName)); // no partial file, no temp file
    }

    [Fact, Requirement("F05")]
    public async Task Copy_keeps_holes_of_sparse_files()
    {
        Directory.CreateDirectory(P("src"));
        Directory.CreateDirectory(P("dst"));
        const long size = 16L << 20;
        await using (var f = new FileStream(P("src", "sparse.img"), FileMode.CreateNew))
        {
            f.SetLength(size);
            f.Position = 8L << 20;
            f.Write("data in the middle"u8);
        }
        var source = await _fs.StatAsync(L(P("src")), N("sparse.img"), Ct);
        if (!source.IsSparse)
        {
            Assert.Skip("This file system does not keep holes.");
            return;
        }
        var ops = new FileOperations(Registry(_fs));

        var (_, report) = await Run(ops, OperationPlan.Copy([new FileRef(L(P("src")), N("sparse.img"))], L(P("dst"))));

        Assert.Empty(report.Failures);
        var copy = await _fs.StatAsync(L(P("dst")), N("sparse.img"), Ct);
        Assert.Equal(size, copy.Size);
        Assert.True(copy.AllocatedBytes < size / 4, $"allocated {copy.AllocatedBytes}");
        Assert.Equal(File.ReadAllBytes(P("src", "sparse.img")), File.ReadAllBytes(P("dst", "sparse.img")));
    }

    [Fact, Requirement("F05"), Requirement("F06")]
    public async Task Copy_keeps_hard_links_between_copied_files()
    {
        Directory.CreateDirectory(P("src", "d"));
        Directory.CreateDirectory(P("dst"));
        File.WriteAllText(P("src", "d", "a"), "shared");
        await _fs.MakeLinkAsync(L(P("src", "d")), N("b"), LinkKind.Hard, L(P("src", "d", "a")).ToPathBytes(), Ct);
        File.WriteAllText(P("src", "d", "c"), "own");
        var ops = new FileOperations(Registry(_fs));

        var (_, report) = await Run(ops, OperationPlan.Copy([new FileRef(L(P("src")), N("d"))], L(P("dst"))));

        Assert.Empty(report.Failures);
        var a = await _fs.StatAsync(L(P("dst", "d")), N("a"), Ct);
        var b = await _fs.StatAsync(L(P("dst", "d")), N("b"), Ct);
        var c = await _fs.StatAsync(L(P("dst", "d")), N("c"), Ct);
        Assert.Equal(a.Identity, b.Identity);
        Assert.Equal(2ul, a.LinkCount);
        Assert.NotEqual(a.Identity, c.Identity);
        Assert.Equal("shared", File.ReadAllText(P("dst", "d", "b")));
        var original = await _fs.StatAsync(L(P("src", "d")), N("a"), Ct);
        Assert.NotEqual(original.Identity, a.Identity); // a copy, not a link to the source

        // switched off: two separate files
        Directory.CreateDirectory(P("dst2"));
        var (_, separate) = await Run(ops, OperationPlan.Copy([new FileRef(L(P("src")), N("d"))], L(P("dst2")),
            new OperationOptions { PreserveHardLinks = false }));
        Assert.Empty(separate.Failures);
        Assert.NotEqual((await _fs.StatAsync(L(P("dst2", "d")), N("a"), Ct)).Identity, (await _fs.StatAsync(L(P("dst2", "d")), N("b"), Ct)).Identity);
    }

    private static ProviderRegistry Registry(IFileSystemProvider provider)
    {
        var r = new ProviderRegistry();
        r.Register(provider);
        return r;
    }
}
