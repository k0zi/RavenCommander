using System.Security.Cryptography;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.Interop;
using static RavenCommander.Linux.Interop.LibC;

namespace RavenCommander.Linux.FileSystem;

/// <summary>
/// Writes into a temporary file in the target directory; commit fsyncs it and renames it to the
/// target (no-clobber unless overwrite is requested), then fsyncs the directory. Disposing an
/// uncommitted session removes the temporary file, so a failed write never leaves a partial target.
/// </summary>
internal sealed class LocalWriteSession : IWriteSession
{
    private readonly Location _parent;
    private readonly FileName _name;
    private readonly WriteOptions _options;
    private readonly byte[] _tempPath;
    private readonly FileStream _stream;
    private bool _committed;

    private LocalWriteSession(Location parent, FileName name, WriteOptions options, byte[] tempPath, FileStream stream)
    {
        _parent = parent;
        _name = name;
        _options = options;
        _tempPath = tempPath;
        _stream = stream;
    }

    public Stream Stream => _stream;

    internal byte[] TempPath => _tempPath;

    public static LocalWriteSession Create(Location parent, FileName name, WriteOptions options)
    {
        for (var attempt = 0; ; attempt++)
        {
            var tempName = FileName.FromString($".{TrimForTemp(name.Display)}.rc-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}.tmp");
            var tempPath = NativePath.Of(parent, tempName);
            try
            {
                var handle = LocalFileSystemProvider.OpenHandle(tempPath, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC,
                    options.Mode ?? 0x1B6 /* 0666, umask applies */, "Creating", NativePath.Display(parent, name));
                var stream = new FileStream(handle, FileAccess.Write, 64 * 1024);
                return new LocalWriteSession(parent, name, options, tempPath, stream);
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.AlreadyExists && attempt < 8)
            {
            }
        }
    }

    private static string TrimForTemp(string display)
    {
        var s = display.Replace('�', '_');
        return s.Length > 40 ? s[..40] : s;
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_committed, this);
        cancellationToken.ThrowIfCancellationRequested();
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        _stream.Flush(flushToDisk: true);
        await _stream.DisposeAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        LocalFileSystemProvider.Rename(_tempPath, NativePath.Of(_parent, _name), _options.Overwrite, NativePath.Display(_parent, _name));
        _committed = true;
        SyncDirectory();
    }

    private unsafe void SyncDirectory()
    {
        var dir = NativePath.Of(_parent);
        int fd;
        fixed (byte* p = dir)
            fd = open(p, O_RDONLY | O_DIRECTORY | O_CLOEXEC, 0);
        if (fd < 0)
            return;
        fsync(fd);
        close(fd);
    }

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
        if (!_committed)
        {
            RemoveTemp();
            _committed = true;
        }
    }

    private unsafe void RemoveTemp()
    {
        fixed (byte* p = _tempPath)
            unlink(p);
    }
}
