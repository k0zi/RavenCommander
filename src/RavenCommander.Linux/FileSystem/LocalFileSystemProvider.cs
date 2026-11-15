using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.Interop;
using static RavenCommander.Linux.Interop.LibC;

namespace RavenCommander.Linux.FileSystem;

/// <summary>
/// Local Linux file system. Directory listing, stat and name-based operations go through libc
/// with raw byte paths (System.IO converts names to UTF-16 and loses invalid UTF-8); data is read
/// and written through <see cref="SafeFileHandle"/> and <see cref="FileStream"/>.
/// </summary>
[Requirement("M0")]
public sealed unsafe class LocalFileSystemProvider : IFileSystemProvider, IExtendedAttributeProvider, IAppendProvider
{
    public const int BatchSize = 512;

    public ProviderId Id => ProviderId.Local;

    public ProviderCapabilities GetCapabilities(Location location)
    {
        var caps = ProviderCapabilities.AtomicRename | ProviderCapabilities.Seekable | ProviderCapabilities.SymbolicLinks
                   | ProviderCapabilities.HardLinks | ProviderCapabilities.PosixMetadata | ProviderCapabilities.Cancellable
                   | ProviderCapabilities.FreeSpace;
        if (location.Segments.All(s => s.IsValidUtf8))
            caps |= ProviderCapabilities.Watch;
        return caps;
    }

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var dir = await Task.Run(() => DirHandle.Open(directory), cancellationToken).ConfigureAwait(false);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await Task.Run(() => ReadBatch(dir, directory), cancellationToken).ConfigureAwait(false);
            if (batch.Count > 0)
                yield return batch;
            if (batch.Count < BatchSize)
                yield break;
        }
    }

    private static List<FileEntry> ReadBatch(DirHandle dir, Location directory)
    {
        var batch = new List<FileEntry>(BatchSize);
        var fd = dirfd(dir.DangerousGetHandle());
        while (batch.Count < BatchSize)
        {
            Marshal.SetLastPInvokeError(0);
            var ent = readdir(dir.DangerousGetHandle());
            if (ent == null)
            {
                var err = Marshal.GetLastPInvokeError();
                if (err != 0)
                    throw Errno.Exception(err, "Listing", directory.DisplayPath);
                break;
            }
            var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(ent->d_name);
            if (name.SequenceEqual("."u8) || name.SequenceEqual(".."u8))
                continue;
            var fileName = FileName.FromBytes(name);
            var cName = NativePath.Terminate(name);
            FileEntry entry;
            if (TryStatAt(fd, cName, follow: false, out var st, out var errno))
                entry = ToEntry(fileName, st, fd, cName);
            else if (errno == Errno.ENOENT)
                continue; // removed between readdir and stat
            else
                entry = new FileEntry { Name = fileName, Kind = KindFromDType(ent->d_type) };
            batch.Add(entry);
        }
        return batch;
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var path = NativePath.Of(parent, name);
            if (!TryStatAt(AT_FDCWD, path, follow: false, out var st, out var errno))
                throw Errno.Exception(errno, "Stat", NativePath.Display(parent, name));
            return ToEntry(name, st, AT_FDCWD, path);
        }, cancellationToken);

    public Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.Run<Stream>(() =>
        {
            var handle = OpenHandle(NativePath.Of(parent, name), O_RDONLY | O_CLOEXEC, 0, "Opening", NativePath.Display(parent, name));
            return new FileStream(handle, FileAccess.Read, 64 * 1024);
        }, cancellationToken);

    public Task<Stream> OpenAppendAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.Run<Stream>(() =>
        {
            var handle = OpenHandle(NativePath.Of(parent, name), O_WRONLY | O_APPEND | O_CLOEXEC, 0, "Opening for append", NativePath.Display(parent, name));
            return new FileStream(handle, FileAccess.Write, 64 * 1024);
        }, cancellationToken);

    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken) =>
        Task.Run<IWriteSession>(() => LocalWriteSession.Create(parent, name, options), cancellationToken);

    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.Run(() => Check(PathCall(NativePath.Of(parent, name), static p => mkdir(p, 0x1FF)), "Creating directory", parent, name), cancellationToken);

    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) =>
        Task.Run(() => Rename(NativePath.Of(sourceParent, sourceName), NativePath.Of(targetParent, targetName), overwrite,
            NativePath.Display(sourceParent, sourceName)), cancellationToken);

    internal static void Rename(byte[] source, byte[] target, bool overwrite, string displaySource)
    {
        fixed (byte* s = source)
        fixed (byte* t = target)
        {
            if (renameat2(AT_FDCWD, s, AT_FDCWD, t, overwrite ? 0 : RENAME_NOREPLACE) == 0)
                return;
            var errno = Marshal.GetLastPInvokeError();
            if (overwrite || errno is not (Errno.EINVAL or Errno.ENOSYS))
                throw Errno.Exception(errno, "Renaming", displaySource);
            // file system without RENAME_NOREPLACE: link + unlink keeps the no-clobber guarantee for files
            if (link(s, t) != 0)
                throw Errno.Last("Renaming", displaySource);
            if (unlink(s) != 0)
                throw Errno.Last("Renaming", displaySource);
        }
    }

    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var path = NativePath.Of(parent, name);
            if (!TryStatAt(AT_FDCWD, path, follow: false, out var st, out var errno))
                throw Errno.Exception(errno, "Deleting", NativePath.Display(parent, name));
            var isDir = (st.stx_mode & S_IFMT) == S_IFDIR;
            Check(PathCall(path, isDir ? static p => rmdir(p) : static p => unlink(p)), "Deleting", parent, name);
        }, cancellationToken);

    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var path = NativePath.Of(parent, name);
            var t = NativePath.Terminate(target.Span);
            fixed (byte* pp = path)
            fixed (byte* tp = t)
            {
                var rc = kind == LinkKind.Symbolic ? symlink(tp, pp) : link(tp, pp);
                if (rc != 0)
                    throw Errno.Last("Creating link", NativePath.Display(parent, name));
            }
        }, cancellationToken);

    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var path = NativePath.Of(parent, name);
            var display = NativePath.Display(parent, name);
            // an immutable or append-only flag blocks the other changes: clear first, set last
            if (change.InodeFlagsClear != 0)
                InodeFlags.Change(parent, name, 0, change.InodeFlagsClear);
            fixed (byte* p = path)
            {
                if (change.Uid != null || change.Gid != null)
                {
                    if (fchownat(AT_FDCWD, p, change.Uid ?? uint.MaxValue, change.Gid ?? uint.MaxValue, AT_SYMLINK_NOFOLLOW) != 0)
                        throw Errno.Last("Changing owner of", display);
                }
                if (change.Mode is { } mode && fchmodat(AT_FDCWD, p, mode & 0xFFF, 0) != 0)
                    throw Errno.Last("Changing permissions of", display);
                if (change.Modified != null || change.Accessed != null)
                {
                    var times = stackalloc Timespec[2];
                    times[0] = ToTimespec(change.Accessed);
                    times[1] = ToTimespec(change.Modified);
                    if (utimensat(AT_FDCWD, p, times, AT_SYMLINK_NOFOLLOW) != 0)
                        throw Errno.Last("Changing times of", display);
                }
            }
            if (change.InodeFlagsSet != 0)
                InodeFlags.Change(parent, name, change.InodeFlagsSet, 0);
        }, cancellationToken);

    [Requirement("F05")]
    public Task<IReadOnlyList<ExtendedAttribute>> GetExtendedAttributesAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<ExtendedAttribute>>(() =>
        {
            var path = NativePath.Of(parent, name);
            var display = NativePath.Display(parent, name);
            fixed (byte* p = path)
            {
                var names = ReadSized(p, null, "Listing attributes of", display);
                var result = new List<ExtendedAttribute>();
                var start = 0;
                for (var i = 0; i < names.Length; i++)
                {
                    if (names[i] != 0)
                        continue;
                    if (i > start)
                    {
                        var key = new byte[i - start + 1];
                        names.AsSpan(start, i - start).CopyTo(key);
                        fixed (byte* k = key)
                        {
                            try
                            {
                                var value = ReadSized(p, k, "Reading attribute of", display);
                                result.Add(new ExtendedAttribute(System.Text.Encoding.UTF8.GetString(key, 0, key.Length - 1), value));
                            }
                            catch (FileSystemException ex) when (ex.Error is FileSystemError.AccessDenied or FileSystemError.Unknown)
                            {
                                // e.g. trusted.* without privileges, or removed meanwhile (ENODATA)
                            }
                        }
                    }
                    start = i + 1;
                }
                return result;
            }
        }, cancellationToken);

    [Requirement("F05")]
    public Task SetExtendedAttributeAsync(Location parent, FileName name, ExtendedAttribute attribute, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var path = NativePath.Of(parent, name);
            var key = System.Text.Encoding.UTF8.GetBytes(attribute.Name + "\0");
            fixed (byte* p = path)
            fixed (byte* k = key)
            fixed (byte* v = attribute.Value)
            {
                if (lsetxattr(p, k, v, attribute.Value.Length, 0) != 0)
                    throw Errno.Last($"Setting attribute {attribute.Name} of", NativePath.Display(parent, name));
            }
        }, cancellationToken);

    /// <summary>
    /// The size-then-read pattern of the xattr calls: the name list when <paramref name="key"/> is null,
    /// otherwise that attribute's value. Retries when the data grew in between (ERANGE).
    /// </summary>
    private static byte[] ReadSized(byte* path, byte* key, string operation, string display)
    {
        while (true)
        {
            var size = key == null ? llistxattr(path, null, 0) : lgetxattr(path, key, null, 0);
            if (size < 0)
                throw Errno.Last(operation, display);
            if (size == 0)
                return [];
            var buffer = new byte[size];
            nint read;
            fixed (byte* b = buffer)
                read = key == null ? llistxattr(path, b, size) : lgetxattr(path, key, b, size);
            if (read >= 0)
                return read == size ? buffer : buffer[..(int)read];
            if (Marshal.GetLastPInvokeError() != Errno.ERANGE)
                throw Errno.Last(operation, display);
        }
    }

    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) =>
        Task.Run<SpaceInfo?>(() =>
        {
            var path = NativePath.Of(location);
            Statvfs vfs;
            fixed (byte* p = path)
            {
                if (statvfs(p, &vfs) != 0)
                    throw Errno.Last("Querying space of", location.DisplayPath);
            }
            var unit = (long)vfs.f_frsize;
            return new SpaceInfo((long)vfs.f_blocks * unit, (long)vfs.f_bfree * unit, (long)vfs.f_bavail * unit);
        }, cancellationToken);

    public IDirectoryWatch? Watch(Location directory)
    {
        if (!GetCapabilities(directory).HasFlag(ProviderCapabilities.Watch))
            return null;
        try
        {
            return new LocalDirectoryWatch(directory.DisplayPath);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- helpers ----

    internal static SafeFileHandle OpenHandle(byte[] path, int flags, uint mode, string operation, string display)
    {
        int fd;
        fixed (byte* p = path)
            fd = open(p, flags, mode);
        if (fd < 0)
            throw Errno.Last(operation, display);
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private delegate int PathFunc(byte* path);

    private static int PathCall(byte[] path, PathFunc func)
    {
        fixed (byte* p = path)
            return func(p) == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    private static void Check(int errno, string operation, Location parent, FileName name)
    {
        if (errno != 0)
            throw Errno.Exception(errno, operation, NativePath.Display(parent, name));
    }

    private static bool TryStatAt(int dirFd, byte[] path, bool follow, out Statx st, out int errno)
    {
        Statx buf;
        int rc;
        fixed (byte* p = path)
            rc = statx(dirFd, p, follow ? 0 : AT_SYMLINK_NOFOLLOW, STATX_BASIC_STATS, &buf);
        st = buf;
        errno = rc == 0 ? 0 : Marshal.GetLastPInvokeError();
        return rc == 0;
    }

    private static FileEntry ToEntry(FileName name, in Statx st, int dirFd, byte[] path)
    {
        var kind = KindFromMode(st.stx_mode);
        byte[]? linkTarget = null;
        FileKind? targetKind = null;
        if (kind == FileKind.SymbolicLink)
        {
            linkTarget = ReadLink(dirFd, path, (int)st.stx_size);
            if (TryStatAt(dirFd, path, follow: true, out var target, out _))
                targetKind = KindFromMode(target.stx_mode);
        }
        return new FileEntry
        {
            Name = name,
            Kind = kind,
            Size = (long)st.stx_size,
            Modified = ToTime(st.stx_mtime),
            Accessed = ToTime(st.stx_atime),
            Changed = ToTime(st.stx_ctime),
            Mode = (uint)(st.stx_mode & 0xFFF),
            Uid = st.stx_uid,
            Gid = st.stx_gid,
            LinkCount = st.stx_nlink,
            AllocatedBytes = (long)st.stx_blocks * 512,
            Identity = new FileIdentity(((ulong)st.stx_dev_major << 32) | st.stx_dev_minor, st.stx_ino),
            LinkTarget = linkTarget,
            LinkTargetKind = targetKind,
        };
    }

    private static byte[]? ReadLink(int dirFd, byte[] path, int sizeHint)
    {
        var size = Math.Max(sizeHint, 255) + 1;
        while (size <= 1 << 20)
        {
            var buf = new byte[size];
            nint n;
            fixed (byte* p = path)
            fixed (byte* b = buf)
                n = readlinkat(dirFd, p, b, size);
            if (n < 0)
                return null;
            if (n < size)
                return buf[..(int)n];
            size *= 2;
        }
        return null;
    }

    private static FileKind KindFromMode(ushort mode) => (mode & S_IFMT) switch
    {
        S_IFREG => FileKind.File,
        S_IFDIR => FileKind.Directory,
        S_IFLNK => FileKind.SymbolicLink,
        S_IFBLK => FileKind.BlockDevice,
        S_IFCHR => FileKind.CharacterDevice,
        S_IFIFO => FileKind.Fifo,
        S_IFSOCK => FileKind.Socket,
        _ => FileKind.Unknown,
    };

    private static FileKind KindFromDType(byte type) => type switch
    {
        8 => FileKind.File,
        4 => FileKind.Directory,
        10 => FileKind.SymbolicLink,
        6 => FileKind.BlockDevice,
        2 => FileKind.CharacterDevice,
        1 => FileKind.Fifo,
        12 => FileKind.Socket,
        _ => FileKind.Unknown,
    };

    private static DateTimeOffset ToTime(StatxTimestamp ts) =>
        DateTimeOffset.FromUnixTimeSeconds(ts.tv_sec).AddTicks(ts.tv_nsec / 100);

    private static Timespec ToTimespec(DateTimeOffset? time)
    {
        if (time is not { } t)
            return new Timespec { tv_sec = 0, tv_nsec = UTIME_OMIT };
        var ticks = t.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        var sec = Math.DivRem(ticks, TimeSpan.TicksPerSecond, out var rem);
        if (rem < 0)
        {
            sec--;
            rem += TimeSpan.TicksPerSecond;
        }
        return new Timespec { tv_sec = sec, tv_nsec = rem * 100 };
    }

    private sealed class DirHandle : SafeHandle
    {
        private DirHandle() : base(0, true) { }

        public override bool IsInvalid => handle == 0;

        public static DirHandle Open(Location location)
        {
            var path = NativePath.Of(location);
            nint dir;
            fixed (byte* p = path)
                dir = opendir(p);
            if (dir == 0)
                throw Errno.Last("Opening directory", location.DisplayPath);
            var h = new DirHandle();
            h.SetHandle(dir);
            return h;
        }

        protected override bool ReleaseHandle() => closedir(handle) == 0;
    }
}
