using RavenCommander.Core.Localization;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace RavenCommander.Archives;

/// <summary>
/// A01–A03: archives as directories. An archive is mounted from its file (on any provider; nested archives
/// too) and gets a root location named after it ("…/file.zip#"). Reading goes through SharpCompress
/// (ZIP, tar family, 7z, RAR, single compressed files). Writable formats collect changes and are rewritten
/// as a whole into a temporary file that replaces the archive only when it is complete
/// (<see cref="IBatchingProvider.FlushAsync"/>, called by the file operations at their end).
/// </summary>
[Requirement("A01"), Requirement("A02"), Requirement("A03")]
public sealed class ArchiveProvider : IFileSystemProvider, IContainerProvider, IBatchingProvider, IDisposable
{
    public static readonly ProviderId ProviderKey = new("archive");
    private const long MemoryLimit = 4 << 20;

    private readonly ProviderRegistry _providers;
    private readonly string _temp;
    private readonly ConcurrentDictionary<string, Mount> _mounts = new();

    public ArchiveProvider(ProviderRegistry providers, string? tempDirectory = null)
    {
        _providers = providers;
        _temp = tempDirectory ?? Path.Combine(Path.GetTempPath(), $"ravencommander-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(_temp);
    }

    public ProviderId Id => ProviderKey;
    public ArchiveLimits Limits { get; init; } = ArchiveLimits.Default;

    /// <summary>Asked when an archive needs a password (null: cancelled). The password stays in memory only.</summary>
    public Func<FileRef, Task<string?>>? PasswordRequest { get; set; }

    private sealed class Mount
    {
        public required FileRef Outer { get; init; }
        public required ArchiveFormat Format { get; init; }
        /// <summary>A seekable copy of the archive data (the outer file itself when it is local).</summary>
        public required string DataPath { get; set; }
        public bool OwnsDataPath { get; set; }
        public string? Password { get; set; }
        public required ArchiveCatalog Catalog { get; set; }
        public bool Dirty { get; set; }
        public readonly Lock Gate = new();
        /// <summary>The open archive for extraction (SharpCompress is not thread safe: used under <see cref="ReadGate"/>).</summary>
        public IArchive? Archive { get; set; }
        public Dictionary<string, IArchiveEntry>? Entries { get; set; }
        public readonly Lock ReadGate = new();

        public void CloseArchive()
        {
            lock (ReadGate)
            {
                Archive?.Dispose();
                Archive = null;
                Entries = null;
            }
        }
    }

    // ---- mounting ----

    public static bool IsArchive(FileName name) => ArchiveFormats.Detect(name) != null;

    /// <summary>Opens an archive file; returns the root location of its contents.</summary>
    public async Task<Location> MountAsync(FileRef outer, CancellationToken cancellationToken)
    {
        var root = RootOf(outer);
        if (_mounts.ContainsKey(root))
            return new Location(ProviderKey, root, []);
        var format = ArchiveFormats.Detect(outer.Name) ?? throw new FileSystemException(FileSystemError.NotSupported, Loc.F("Unknown archive format: {0}", outer.Name.Display));
        var (path, owns) = await LocalDataAsync(outer, format, cancellationToken).ConfigureAwait(false);
        string? password = null;
        ArchiveCatalog catalog;
        while (true)
        {
            try
            {
                catalog = await Task.Run(() => ReadCatalog(path, format, outer, password), cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (NeedsPassword(ex) && PasswordRequest != null)
            {
                password = await PasswordRequest(outer).ConfigureAwait(false);
                if (password is null)
                {
                    if (owns)
                        File.Delete(path);
                    throw new FileSystemException(FileSystemError.AccessDenied, Loc.F("Cannot be opened without a password: {0}", outer.Name.Display));
                }
            }
        }
        _mounts[root] = new Mount { Outer = outer, Format = format, DataPath = path, OwnsDataPath = owns, Password = password, Catalog = catalog };
        return new Location(ProviderKey, root, []);
    }

    private static bool NeedsPassword(Exception ex) =>
        ex is CryptographicException || ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
        || ex.GetType().Name.Contains("Crypt", StringComparison.Ordinal) || ex.InnerException is { } inner && NeedsPassword(inner);

    /// <summary>"/home/x/a.zip#" – nested archives keep the chain ("…/a.zip#/inner/b.tar#").</summary>
    private static string RootOf(FileRef outer) => outer.DisplayPath + "#";

    /// <summary>The archive data as a seekable local file: the outer file itself, or a copy (decompressed for the tar family).</summary>
    private async Task<(string Path, bool Owned)> LocalDataAsync(FileRef outer, ArchiveFormat format, CancellationToken ct)
    {
        var compressedTar = ArchiveFormats.IsTarFamily(format) && format != ArchiveFormat.Tar;
        if (ArchiveFormats.FirstVolumeBase(outer.Name.Display) != null && outer.Parent.Provider != ProviderId.Local)
            throw new FileSystemException(FileSystemError.NotSupported, Loc.F("Multi-volume archives can only be opened from a local disk: {0}", outer.Name.Display));
        if (outer.Parent.Provider == ProviderId.Local && !compressedTar && outer.Name.IsValidUtf8 && outer.Parent.Segments.All(s => s.IsValidUtf8))
            return (outer.DisplayPath, false);
        var path = Path.Combine(_temp, Guid.NewGuid().ToString("N"));
        var input = await _providers.Get(outer.Parent).OpenReadAsync(outer.Parent, outer.Name, ct).ConfigureAwait(false);
        await using (input.ConfigureAwait(false))
        {
            var data = compressedTar ? ArchiveFormats.Decompress(input, format) : input;
            try
            {
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                var buffer = new byte[1 << 16];
                long total = 0;
                int n;
                while ((n = await data.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > Limits.MaxTotalSize)
                        throw new InvalidDataException(Loc.T("Suspicious archive: the decompressed data exceeds the limit."));
                    await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            catch
            {
                File.Delete(path);
                throw;
            }
            finally
            {
                if (!ReferenceEquals(data, input))
                    await data.DisposeAsync().ConfigureAwait(false);
            }
        }
        return (path, true);
    }

    /// <summary>Data format of the local copy: a compressed tar was decompressed into a plain tar.</summary>
    private static ArchiveFormat DataFormat(ArchiveFormat format) => ArchiveFormats.IsTarFamily(format) ? ArchiveFormat.Tar : format;

    private IArchive OpenArchive(string path, string? password)
    {
        if (ArchiveFormats.FirstVolumeBase(path) is { } stem)
        {
            // A02: all volumes next to each other (a.7z.001, a.7z.002 …)
            var volumes = new List<FileInfo>();
            for (var i = 1; i < 10_000 && File.Exists($"{stem}.{i:D3}"); i++)
                volumes.Add(new FileInfo($"{stem}.{i:D3}"));
            var options = new ReaderOptions { Password = password!, LeaveStreamOpen = false };
            return stem.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
                ? SharpCompress.Archives.SevenZip.SevenZipArchive.OpenArchive(volumes, options)
                : ArchiveFactory.OpenArchive(volumes, options);
        }
        var stream = File.OpenRead(path);
        try
        {
            return ArchiveFactory.OpenArchive(stream, new ReaderOptions { Password = password!, LeaveStreamOpen = false });
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private ArchiveCatalog ReadCatalog(string path, ArchiveFormat format, FileRef outer, string? password)
    {
        if (ArchiveFormats.IsSingleFile(format))
        {
            var inner = outer.Name.Display[..outer.Name.Display.LastIndexOf('.')];
            return ArchiveCatalog.Build([new RawEntry(inner, false, -1, null, 0x1A4, null)], Limits);
        }
        if (ArchiveFormats.IsTarFamily(format))
            return ArchiveCatalog.Build(ReadTar(path), Limits);
        using var archive = OpenArchive(path, password);
        var entries = new List<RawEntry>();
        foreach (var e in archive.Entries)
        {
            uint? mode = null;
            int? attrib;
            try
            {
                attrib = e.Attrib;
            }
            catch (NotImplementedException)
            {
                attrib = null; // not stored by this format
            }
            if (attrib is { } a)
            {
                var unix = format == ArchiveFormat.Zip ? (uint)a >> 16 : 0;
                if (unix != 0)
                    mode = unix & 0xFFF;
                // Info-ZIP symlink: S_IFLNK with the target as data
                if (format == ArchiveFormat.Zip && (unix & 0xF000) == 0xA000 && e.LinkTarget is null && !e.IsDirectory && e.Size < 4096)
                {
                    using var s = e.OpenEntryStream();
                    using var reader = new StreamReader(s, Encoding.UTF8);
                    entries.Add(new RawEntry(e.Key ?? string.Empty, false, 0, e.LastModifiedTime, mode, reader.ReadToEnd()));
                    continue;
                }
            }
            if (e.IsEncrypted && password is null && archive.Type != SharpCompress.Common.ArchiveType.Zip)
                throw new CryptographicException("password required");
            entries.Add(new RawEntry(e.Key ?? string.Empty, e.IsDirectory, e.Size, e.LastModifiedTime, mode, e.LinkTarget));
        }
        // ZIP names are readable without the password, the data is not: ask now rather than at the first copy
        if (format == ArchiveFormat.Zip && password is null && archive.Entries.Any(e => e.IsEncrypted))
            throw new CryptographicException("password required");
        return ArchiveCatalog.Build(entries, Limits);
    }

    /// <summary>The entries of a plain tar file with the offsets of their data (System.Formats.Tar keeps modes and links).</summary>
    private IEnumerable<RawEntry> ReadTar(string path)
    {
        using var file = File.OpenRead(path);
        using var reader = new System.Formats.Tar.TarReader(file, leaveOpen: true);
        var list = new List<RawEntry>();
        System.Formats.Tar.TarEntry? entry;
        while ((entry = reader.GetNextEntry(copyData: false)) != null)
        {
            // on a seekable stream the reader has already skipped the data (padded to 512-byte blocks)
            var padded = (entry.Length + 511) / 512 * 512;
            var offset = file.Position - padded;
            switch (entry.EntryType)
            {
                case System.Formats.Tar.TarEntryType.Directory:
                    list.Add(new RawEntry(entry.Name, true, 0, entry.ModificationTime, (uint)entry.Mode & 0xFFF, null));
                    break;
                case System.Formats.Tar.TarEntryType.SymbolicLink:
                    list.Add(new RawEntry(entry.Name, false, 0, entry.ModificationTime, 0x1FF, entry.LinkName));
                    break;
                case System.Formats.Tar.TarEntryType.RegularFile or System.Formats.Tar.TarEntryType.V7RegularFile or System.Formats.Tar.TarEntryType.ContiguousFile:
                    list.Add(new RawEntry(entry.Name, false, entry.Length, entry.ModificationTime, (uint)entry.Mode & 0xFFF, null, offset));
                    break;
                case System.Formats.Tar.TarEntryType.GlobalExtendedAttributes:
                    break;
                default:
                    // hard links, devices, FIFOs: not extracted (they would need privileges or point at other entries)
                    list.Add(new RawEntry(entry.Name + "\0", false, 0, null, null, null)); // refused by name, reported
                    break;
            }
        }
        return list;
    }

    private Mount MountOf(Location location) =>
        _mounts.TryGetValue(location.Root, out var mount)
            ? mount
            : throw new FileSystemException(FileSystemError.NotFound, Loc.F("The archive is not open: {0}", location.Root));

    private ArchiveNode Node(Location parent, FileName? name = null)
    {
        var mount = MountOf(parent);
        lock (mount.Gate)
        {
            var path = name is { } n ? parent.Segments.Add(n) : parent.Segments;
            return mount.Catalog.Find(path) ?? throw new FileSystemException(FileSystemError.NotFound, Loc.F("No such entry: {0}", string.Join('/', path.Select(s => s.Display))));
        }
    }

    public FileRef? OuterOf(Location root) => _mounts.TryGetValue(root.Root, out var m) ? m.Outer : null;

    /// <summary>Entries refused when the archive was read (A03).</summary>
    public IReadOnlyList<string> Warnings(Location location) => _mounts.TryGetValue(location.Root, out var m) ? m.Catalog.Warnings : [];

    public ArchiveFormat? FormatOf(Location location) => _mounts.TryGetValue(location.Root, out var m) ? m.Format : null;

    // ---- reading ----

    public ProviderCapabilities GetCapabilities(Location location) =>
        _mounts.TryGetValue(location.Root, out var m) && CanModify(m) ? ProviderCapabilities.SymbolicLinks : ProviderCapabilities.ReadOnly;

    private static bool CanModify(Mount m) => ArchiveFormats.Info(m.Format).CanModify && m.Password is null && m.Outer.Parent.Provider == ProviderId.Local;

    private static FileEntry ToEntry(ArchiveNode n) => new()
    {
        Name = n.Name,
        Kind = n.Kind,
        Size = Math.Max(0, n.Size),
        Modified = n.Modified,
        Accessed = n.Modified,
        Changed = n.Modified,
        Mode = n.Mode,
        LinkCount = 1,
        LinkTarget = n.LinkTarget,
        LinkTargetKind = n.Kind == FileKind.SymbolicLink ? ResolveKind(n) : null,
    };

    private static FileKind? ResolveKind(ArchiveNode link)
    {
        var node = link.Parent;
        foreach (var part in Encoding.UTF8.GetString(link.LinkTarget!).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (node is null)
                return null;
            node = part switch
            {
                "." => node,
                ".." => node.Parent,
                _ => node.Children.GetValueOrDefault(FileName.FromString(part)),
            };
        }
        return node?.Kind is FileKind.SymbolicLink ? null : node?.Kind;
    }

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var mount = MountOf(directory);
        List<FileEntry> entries;
        lock (mount.Gate)
        {
            var node = mount.Catalog.Find(directory.Segments) ?? throw new FileSystemException(FileSystemError.NotFound, Loc.F("No such directory in the archive: {0}", directory.DisplayPath));
            if (!node.IsDirectory)
                throw new FileSystemException(FileSystemError.NotADirectory, Loc.F("Not a directory: {0}", node.Path));
            entries = [.. node.Children.Values.Select(ToEntry)];
        }
        yield return entries;
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.FromResult(ToEntry(Node(parent, name)));

    public async Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = MountOf(parent);
        var node = Node(parent, name);
        if (node.Kind != FileKind.File)
            throw new FileSystemException(FileSystemError.IsADirectory, Loc.F("Not a file: {0}", node.Path));
        if (node.StagedFile is { } staged)
            return File.OpenRead(staged);
        return await Task.Run(() => Extract(mount, node), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies one entry out (small ones into memory, large ones into a temporary file deleted on close).</summary>
    private Stream Extract(Mount mount, ArchiveNode node)
    {
        if (ArchiveFormats.IsSingleFile(mount.Format))
        {
            var raw = File.OpenRead(mount.DataPath);
            return new OwningStream(ArchiveFormats.Decompress(raw, mount.Format), raw);
        }
        if (node.DataOffset is { } offset)
        {
            var file = File.OpenRead(mount.DataPath);
            file.Position = offset;
            return new SliceStream(file, node.Size);
        }
        lock (mount.ReadGate)
        {
            mount.Archive ??= OpenArchive(mount.DataPath, mount.Password);
            mount.Entries ??= mount.Archive.Entries.GroupBy(e => e.Key ?? string.Empty).ToDictionary(g => g.Key, g => g.Last());
            if (node.EntryKey is null || !mount.Entries.TryGetValue(node.EntryKey, out var entry))
                throw new FileSystemException(FileSystemError.NotFound, Loc.F("The entry has disappeared from the archive: {0}", node.Path));
            using var source = entry.OpenEntryStream();
            Stream target = entry.Size is >= 0 and <= MemoryLimit
                ? new MemoryStream()
                : new FileStream(Path.Combine(_temp, Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            try
            {
                source.CopyTo(target);
            }
            catch (Exception ex) when (ex is not IOException and not FileSystemException)
            {
                target.Dispose();
                throw new FileSystemException(FileSystemError.Io, Loc.F("Corrupt entry: {0} ({1})", node.Path, ex.Message), 0, ex);
            }
            target.Position = 0;
            return target;
        }
    }



    /// <summary>A04 integrity test: reads every entry completely (the readers check the CRCs); returns the problems.</summary>
    public async Task<IReadOnlyList<string>> TestAsync(Location root, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var mount = MountOf(root);
        return await Task.Run(() =>
        {
            var problems = new List<string>();
            if (ArchiveFormats.IsSingleFile(mount.Format))
            {
                try
                {
                    using var raw = File.OpenRead(mount.DataPath);
                    using var data = ArchiveFormats.Decompress(raw, mount.Format);
                    data.CopyTo(Stream.Null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    problems.Add(ex.Message);
                }
                return (IReadOnlyList<string>)problems;
            }
            if (mount.Format == ArchiveFormat.Zip && mount.Password is null)
            {
                // every entry's data against the CRC-32 stored in the archive
                using var zip = ZipFile.OpenRead(mount.DataPath);
                var buffer = new byte[1 << 16];
                foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(entry.FullName);
                    try
                    {
                        using var s = entry.Open();
                        var crc = new Core.Tools.Crc32();
                        int n;
                        while ((n = s.Read(buffer)) > 0)
                            crc.Append(buffer.AsSpan(0, n));
                        if (crc.Value != entry.Crc32)
                            problems.Add(Loc.F("{0}: CRC error ({1:X8} ≠ {2:X8})", entry.FullName, crc.Value, entry.Crc32));
                    }
                    catch (InvalidDataException ex)
                    {
                        problems.Add($"{entry.FullName}: {ex.Message}");
                    }
                }
                return problems;
            }
            if (ArchiveFormats.IsTarFamily(mount.Format))
            {
                try
                {
                    using var file = File.OpenRead(mount.DataPath);
                    using var reader = new System.Formats.Tar.TarReader(file);
                    while (reader.GetNextEntry() is { } e)
                        e.DataStream?.CopyTo(Stream.Null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    problems.Add(ex.Message);
                }
                return problems;
            }
            using var archive = OpenArchive(mount.DataPath, mount.Password);
            foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(entry.Key ?? string.Empty);
                try
                {
                    using var s = entry.OpenEntryStream();
                    s.CopyTo(Stream.Null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    problems.Add($"{entry.Key}: {ex.Message}");
                }
            }
            return problems;
        }, cancellationToken).ConfigureAwait(false);
    }

    // ---- writing (collected, applied by FlushAsync) ----

    private Mount Writable(Location location)
    {
        var mount = MountOf(location);
        if (!CanModify(mount))
            throw new FileSystemException(FileSystemError.ReadOnly, mount.Password != null
                ? Loc.T("Password-protected archives cannot be modified.")
                : mount.Outer.Parent.Provider != ProviderId.Local
                    ? Loc.T("Nested or remote archives cannot be modified; unpack it first.")
                    : Loc.F("{0} archives cannot be modified (read-only format).", ArchiveFormats.Info(mount.Format).Name));
        return mount;
    }

    private ArchiveNode DirectoryNode(Mount mount, Location parent)
    {
        var node = mount.Catalog.Find(parent.Segments) ?? throw new FileSystemException(FileSystemError.NotFound, Loc.F("No such directory in the archive: {0}", parent.DisplayPath));
        return node.IsDirectory ? node : throw new FileSystemException(FileSystemError.NotADirectory, Loc.F("Not a directory: {0}", node.Path));
    }

    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken)
    {
        var mount = Writable(parent);
        lock (mount.Gate)
            _ = DirectoryNode(mount, parent);
        return Task.FromResult<IWriteSession>(new StagingSession(this, mount, parent, name, options, Path.Combine(_temp, Guid.NewGuid().ToString("N"))));
    }

    private sealed class StagingSession(ArchiveProvider owner, Mount mount, Location parent, FileName name, WriteOptions options, string path) : IWriteSession
    {
        private bool _committed;
        public Stream Stream { get; } = new FileStream(path, FileMode.CreateNew, FileAccess.Write);

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await Stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            var size = Stream.Length;
            await Stream.DisposeAsync().ConfigureAwait(false);
            lock (mount.Gate)
            {
                var dir = owner.DirectoryNode(mount, parent);
                if (dir.Children.TryGetValue(name, out var existing))
                {
                    if (!options.Overwrite)
                        throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", existing.Path));
                    if (existing.IsDirectory)
                        throw new FileSystemException(FileSystemError.IsADirectory, Loc.F("Is a directory: {0}", existing.Path));
                    if (existing.StagedFile is { } old)
                        File.Delete(old);
                }
                dir.Children[name] = new ArchiveNode
                {
                    Name = name,
                    Kind = FileKind.File,
                    Size = size,
                    Modified = DateTimeOffset.Now,
                    Mode = options.Mode ?? 0x1A4,
                    StagedFile = path,
                    Parent = dir,
                };
                mount.Dirty = true;
            }
            _committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            await Stream.DisposeAsync().ConfigureAwait(false);
            if (!_committed)
                File.Delete(path);
        }
    }

    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = Writable(parent);
        lock (mount.Gate)
        {
            var dir = DirectoryNode(mount, parent);
            if (dir.Children.ContainsKey(name))
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", name.Display));
            dir.Children[name] = new ArchiveNode { Name = name, Kind = FileKind.Directory, Modified = DateTimeOffset.Now, Mode = 0x1ED, Parent = dir };
            mount.Dirty = true;
        }
        return Task.CompletedTask;
    }

    /// <summary>Within an archive a move is copy + delete (the engine does that on CrossDevice).</summary>
    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken)
    {
        if (sourceParent.Root == targetParent.Root && sourceParent.Provider == targetParent.Provider)
        {
            var mount = Writable(sourceParent);
            lock (mount.Gate)
            {
                var from = DirectoryNode(mount, sourceParent);
                var to = DirectoryNode(mount, targetParent);
                if (!from.Children.TryGetValue(sourceName, out var node))
                    throw new FileSystemException(FileSystemError.NotFound, Loc.F("No such entry: {0}", sourceName.Display));
                if (to.Children.ContainsKey(targetName) && !overwrite)
                    throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", targetName.Display));
                for (var p = to; p != null; p = p.Parent)
                    if (p == node)
                        throw new FileSystemException(FileSystemError.InvalidArgument, Loc.T("A directory cannot be moved into itself."));
                from.Children.Remove(sourceName);
                var moved = Clone(node, targetName, to);
                to.Children[targetName] = moved;
                mount.Dirty = true;
            }
            return Task.CompletedTask;
        }
        throw new FileSystemException(FileSystemError.CrossDevice, Loc.T("To another archive or out of the archive: copy and delete."));
    }

    private static ArchiveNode Clone(ArchiveNode node, FileName name, ArchiveNode parent)
    {
        var copy = new ArchiveNode
        {
            Name = name,
            Kind = node.Kind,
            Size = node.Size,
            Modified = node.Modified,
            Mode = node.Mode,
            LinkTarget = node.LinkTarget,
            EntryKey = node.EntryKey,
            StagedFile = node.StagedFile,
            Parent = parent,
        };
        foreach (var child in node.Children.Values)
            copy.Children[child.Name] = Clone(child, child.Name, copy);
        return copy;
    }

    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = Writable(parent);
        lock (mount.Gate)
        {
            var dir = DirectoryNode(mount, parent);
            if (!dir.Children.TryGetValue(name, out var node))
                throw new FileSystemException(FileSystemError.NotFound, Loc.F("No such entry: {0}", name.Display));
            if (node.IsDirectory && node.Children.Count > 0)
                throw new FileSystemException(FileSystemError.DirectoryNotEmpty, Loc.F("Directory not empty: {0}", node.Path));
            dir.Children.Remove(name);
            if (node.StagedFile is { } staged)
                File.Delete(staged);
            mount.Dirty = true;
        }
        return Task.CompletedTask;
    }

    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken)
    {
        if (kind == LinkKind.Hard)
            throw new FileSystemException(FileSystemError.NotSupported, Loc.T("Hard links cannot be created in an archive."));
        var mount = Writable(parent);
        lock (mount.Gate)
        {
            var dir = DirectoryNode(mount, parent);
            if (dir.Children.ContainsKey(name))
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", name.Display));
            dir.Children[name] = new ArchiveNode { Name = name, Kind = FileKind.SymbolicLink, LinkTarget = target.ToArray(), Modified = DateTimeOffset.Now, Mode = 0x1FF, Parent = dir };
            mount.Dirty = true;
        }
        return Task.CompletedTask;
    }

    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken)
    {
        var mount = Writable(parent);
        lock (mount.Gate)
        {
            var node = mount.Catalog.Find(parent.Segments.Add(name)) ?? throw new FileSystemException(FileSystemError.NotFound, name.Display);
            if (change.Mode is { } mode)
                node.Mode = mode & 0xFFF;
            if (change.Modified is { } t)
                node.Modified = t;
            if (change.Uid != null || change.Gid != null || (change.InodeFlagsSet | change.InodeFlagsClear) != 0)
                throw new FileSystemException(FileSystemError.NotSupported, Loc.T("The archive does not store owner and attributes."));
            mount.Dirty = true;
        }
        return Task.CompletedTask;
    }

    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(null);
    public IDirectoryWatch? Watch(Location directory) => null;

    /// <summary>
    /// Writes the archive again with the collected changes: into a temporary file next to it that replaces it
    /// only after it was written completely; then reads it back.
    /// </summary>
    public async Task FlushAsync(Location location, CancellationToken cancellationToken)
    {
        if (!_mounts.TryGetValue(location.Root, out var mount) || !mount.Dirty)
            return;
        var outer = mount.Outer;
        var provider = _providers.Get(outer.Parent);
        var session = await provider.BeginWriteAsync(outer.Parent, outer.Name, new WriteOptions { Overwrite = true }, cancellationToken).ConfigureAwait(false);
        await using (session.ConfigureAwait(false))
        {
            var sink = ArchiveWriter.Sink(session.Stream, mount.Format, CompressionLevel.Optimal);
            await using (sink.ConfigureAwait(false))
            {
                await WriteNodeAsync(sink, mount.Catalog.Root, node => Extract(mount, node), cancellationToken).ConfigureAwait(false);
            }
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        // read the new archive back, so the listing shows what is really in it
        var staged = new List<string>();
        Collect(mount.Catalog.Root, staged);
        mount.CloseArchive();
        if (mount.OwnsDataPath)
            File.Delete(mount.DataPath);
        var (path, owns) = await LocalDataAsync(outer, mount.Format, cancellationToken).ConfigureAwait(false);
        var catalog = ReadCatalog(path, mount.Format, outer, mount.Password);
        lock (mount.Gate)
        {
            mount.DataPath = path;
            mount.OwnsDataPath = owns;
            mount.Catalog = catalog;
            mount.Dirty = false;
        }
        foreach (var file in staged)
            File.Delete(file);
    }

    private static void Collect(ArchiveNode node, List<string> staged)
    {
        if (node.StagedFile is { } s)
            staged.Add(s);
        foreach (var child in node.Children.Values)
            Collect(child, staged);
    }

    private static async Task WriteNodeAsync(IArchiveSink sink, ArchiveNode node, Func<ArchiveNode, Stream> original, CancellationToken ct)
    {
        foreach (var child in node.Children.Values)
        {
            ct.ThrowIfCancellationRequested();
            var path = child.Path;
            switch (child.Kind)
            {
                case FileKind.Directory:
                    await sink.AddDirectoryAsync(path, child.Modified, child.Mode, ct).ConfigureAwait(false);
                    await WriteNodeAsync(sink, child, original, ct).ConfigureAwait(false);
                    break;
                case FileKind.SymbolicLink:
                    await sink.AddSymlinkAsync(path, Encoding.UTF8.GetString(child.LinkTarget!), child.Modified, ct).ConfigureAwait(false);
                    break;
                default:
                    Stream data;
                    if (child.StagedFile is { } staged)
                        data = File.OpenRead(staged);
                    else
                        data = original(child);
                    await using (data.ConfigureAwait(false))
                        await sink.AddFileAsync(path, data, child.Modified, child.Mode, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>Forgets an archive (its staged changes are lost).</summary>
    public void Unmount(Location location)
    {
        if (_mounts.TryRemove(location.Root, out var mount))
        {
            mount.CloseArchive();
            if (mount.OwnsDataPath)
                File.Delete(mount.DataPath);
        }
    }

    public void Dispose()
    {
        foreach (var root in _mounts.Keys.ToList())
            if (_mounts.TryRemove(root, out var m))
            {
                m.CloseArchive();
                if (m.OwnsDataPath)
                    File.Delete(m.DataPath);
            }
        try
        {
            System.IO.Directory.Delete(_temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>A stream that also disposes the stream it reads from.</summary>
internal sealed class OwningStream(Stream inner, Stream owned) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => inner.Read(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            owned.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>A read-only window of <c>length</c> bytes from the current position of a stream it owns.</summary>
internal sealed class SliceStream(Stream inner, long length) : Stream
{
    private readonly long _start = inner.Position;
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set
        {
            _position = Math.Clamp(value, 0, length);
            inner.Position = _start + _position;
        }
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var n = inner.Read(buffer[..(int)Math.Min(buffer.Length, length - _position)]);
        _position += n;
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var n = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, length - _position)], cancellationToken).ConfigureAwait(false);
        _position += n;
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => length + offset };
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}
