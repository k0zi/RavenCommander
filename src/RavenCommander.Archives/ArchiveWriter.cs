using RavenCommander.Core.Localization;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Archives;

/// <summary>Writes entries into a new archive (ZIP or the tar family) on any output stream.</summary>
internal interface IArchiveSink : IAsyncDisposable
{
    Task AddDirectoryAsync(string path, DateTimeOffset modified, uint mode, CancellationToken ct);
    Task AddFileAsync(string path, Stream data, DateTimeOffset modified, uint mode, CancellationToken ct);
    Task AddSymlinkAsync(string path, string target, DateTimeOffset modified, CancellationToken ct);
}

internal sealed class ZipSink(Stream output, CompressionLevel level) : IArchiveSink
{
    private readonly ZipArchive _zip = new(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);

    public Task AddDirectoryAsync(string path, DateTimeOffset modified, uint mode, CancellationToken ct)
    {
        var entry = _zip.CreateEntry(path + "/", CompressionLevel.NoCompression);
        entry.LastWriteTime = Clamp(modified);
        entry.ExternalAttributes = (int)((0x4000 | (mode & 0xFFF)) << 16);
        return Task.CompletedTask;
    }

    public async Task AddFileAsync(string path, Stream data, DateTimeOffset modified, uint mode, CancellationToken ct)
    {
        var entry = _zip.CreateEntry(path, level);
        entry.LastWriteTime = Clamp(modified);
        entry.ExternalAttributes = (int)((0x8000 | (mode & 0xFFF)) << 16);
        await using var target = await entry.OpenAsync(ct);
        await data.CopyToAsync(target, ct);
    }

    public async Task AddSymlinkAsync(string path, string target, DateTimeOffset modified, CancellationToken ct)
    {
        // Info-ZIP convention: a symlink is an entry with mode S_IFLNK whose data is the target
        var entry = _zip.CreateEntry(path, CompressionLevel.NoCompression);
        entry.LastWriteTime = Clamp(modified);
        entry.ExternalAttributes = (0xA000 | 0x1FF) << 16;
        await using var stream = await entry.OpenAsync(ct);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(target), ct);
    }

    /// <summary>ZIP times start in 1980.</summary>
    private static DateTimeOffset Clamp(DateTimeOffset t) => t.Year < 1980 ? new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero) : t;

    public ValueTask DisposeAsync()
    {
        _zip.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal sealed class TarSink : IArchiveSink
{
    private readonly Stream _compressed;
    private readonly TarWriter _tar;

    public TarSink(Stream output, ArchiveFormat format, CompressionLevel level)
    {
        _compressed = ArchiveFormats.Compress(output, format, level);
        _tar = new TarWriter(_compressed, TarEntryFormat.Pax, leaveOpen: true);
    }

    public Task AddDirectoryAsync(string path, DateTimeOffset modified, uint mode, CancellationToken ct) =>
        _tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, path + "/") { ModificationTime = modified, Mode = (UnixFileMode)(mode & 0xFFF) }, ct);

    public async Task AddFileAsync(string path, Stream data, DateTimeOffset modified, uint mode, CancellationToken ct)
    {
        // a tar header holds the size first: an unseekable source is buffered in a temporary file
        Stream? buffer = null;
        if (!data.CanSeek)
        {
            buffer = new FileStream(Path.Combine(Path.GetTempPath(), $"rc-tar-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            await data.CopyToAsync(buffer, ct);
            buffer.Position = 0;
        }
        try
        {
            await _tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, path)
            {
                ModificationTime = modified,
                Mode = (UnixFileMode)(mode & 0xFFF),
                DataStream = buffer ?? data,
            }, ct);
        }
        finally
        {
            if (buffer != null)
                await buffer.DisposeAsync();
        }
    }

    public Task AddSymlinkAsync(string path, string target, DateTimeOffset modified, CancellationToken ct) =>
        _tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, path) { ModificationTime = modified, LinkName = target, Mode = (UnixFileMode)0x1FF }, ct);

    public async ValueTask DisposeAsync()
    {
        await _tar.DisposeAsync();
        await _compressed.DisposeAsync();
    }
}

/// <summary>
/// A02: packs files (recursively) into a new archive. The archive is written through
/// <see cref="IFileSystemProvider.BeginWriteAsync"/>: it appears only when complete.
/// </summary>
[Requirement("A02")]
public sealed class ArchiveWriter(ProviderRegistry providers)
{
    internal static IArchiveSink Sink(Stream output, ArchiveFormat format, CompressionLevel level) =>
        format == ArchiveFormat.Zip ? new ZipSink(output, level) : new TarSink(output, format, level);

    public async Task CreateAsync(IReadOnlyList<FileRef> sources, Location targetDirectory, FileName name, ArchiveFormat format,
        CompressionLevel level, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!ArchiveFormats.Info(format).CanWrite)
            throw new NotSupportedException(Loc.F("Cannot write to {0} format.", ArchiveFormats.Info(format).Name));
        var target = providers.Get(targetDirectory);
        var session = await target.BeginWriteAsync(targetDirectory, name, WriteOptions.Default, cancellationToken).ConfigureAwait(false);
        await using (session.ConfigureAwait(false))
        {
            var sink = Sink(session.Stream, format, level);
            await using (sink.ConfigureAwait(false))
            {
                foreach (var source in sources)
                {
                    var entry = await providers.Get(source.Parent).StatAsync(source.Parent, source.Name, cancellationToken).ConfigureAwait(false);
                    await AddAsync(sink, source, entry, source.Name.Display, progress, cancellationToken).ConfigureAwait(false);
                }
            }
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task AddAsync(IArchiveSink sink, FileRef file, FileEntry entry, string path, IProgress<string>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(path);
        var provider = providers.Get(file.Parent);
        switch (entry.Kind)
        {
            case FileKind.Directory:
                await sink.AddDirectoryAsync(path, entry.Modified, entry.Mode, ct).ConfigureAwait(false);
                var dir = file.AsLocation();
                var children = new List<FileEntry>();
                await foreach (var batch in provider.ListAsync(dir, ct).ConfigureAwait(false))
                    children.AddRange(batch);
                foreach (var child in children.OrderBy(c => c.Name))
                    await AddAsync(sink, new FileRef(dir, child.Name), child, path + "/" + child.Name.Display, progress, ct).ConfigureAwait(false);
                break;
            case FileKind.SymbolicLink:
                await sink.AddSymlinkAsync(path, Encoding.UTF8.GetString(entry.LinkTarget ?? []), entry.Modified, ct).ConfigureAwait(false);
                break;
            case FileKind.File:
                var stream = await provider.OpenReadAsync(file.Parent, file.Name, ct).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                    await sink.AddFileAsync(path, stream, entry.Modified, entry.Mode, ct).ConfigureAwait(false);
                break;
            default:
                throw new FileSystemException(FileSystemError.NotSupported, Loc.F("Special file cannot be packed: {0}", file.DisplayPath));
        }
    }
}
