using RavenCommander.Core.Localization;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Archives;

/// <summary>An extfs script and the files it handles.</summary>
public sealed record ExtfsHandler(string Mask, string Script);

/// <summary>
/// A04: Midnight Commander extfs scripts as file systems: "script list archive" prints an ls -l style listing,
/// "copyout archive name target" extracts, "copyin archive name source" stores, "rm", "mkdir", "rmdir" change.
/// Extracted files live in a cache directory that is removed when the archive is closed.
/// </summary>
[Requirement("A04")]
public sealed partial class ExtfsProvider : IFileSystemProvider, IContainerProvider, IDisposable
{
    public static readonly ProviderId ProviderKey = new("extfs");
    private readonly ProviderRegistry _providers;
    private readonly string _cache;
    private readonly ConcurrentDictionary<string, Mount> _mounts = new();

    public ExtfsProvider(ProviderRegistry providers, IReadOnlyList<ExtfsHandler> handlers, string? cacheDirectory = null)
    {
        _providers = providers;
        Handlers = handlers;
        _cache = cacheDirectory ?? Path.Combine(Path.GetTempPath(), $"ravencommander-extfs-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(_cache);
    }

    public ProviderId Id => ProviderKey;
    public IReadOnlyList<ExtfsHandler> Handlers { get; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The scripts MC installs, for the formats our archive provider does not read itself.</summary>
    public static IReadOnlyList<ExtfsHandler> Discover(IEnumerable<string>? directories = null)
    {
        directories ??=
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "RavenCommander", "extfs.d"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "mc", "extfs.d"),
            "/usr/lib/mc/extfs.d",
            "/usr/libexec/mc/extfs.d",
        ];
        (string Mask, string Name)[] known =
        [
            ("*.deb", "deb"), ("*.rpm", "rpm"), ("*.iso", "iso9660"), ("*.a", "ua"), ("*.lha;*.lzh", "ulha"), ("*.arj", "uarj"),
            ("*.cpio", "ucpio"), ("*.ace", "uace"), ("*.arc", "uarc"), ("*.zoo", "uzoo"), ("*.cab", "ucab"), ("*.ha", "uha"),
            ("*.patch;*.diff", "patchfs"), ("*.trpm", "trpm"),
        ];
        var result = new List<ExtfsHandler>();
        foreach (var dir in directories.Where(Directory.Exists))
        {
            foreach (var (mask, name) in known)
            {
                var script = Path.Combine(dir, name);
                if (File.Exists(script) && !result.Any(h => h.Mask == mask))
                    result.Add(new ExtfsHandler(mask, script));
            }
            // our own scripts: "<extension>" files in our extfs.d handle "*.<extension>"
            if (dir.Contains("RavenCommander", StringComparison.Ordinal))
                foreach (var file in Directory.EnumerateFiles(dir))
                    result.Insert(0, new ExtfsHandler("*." + Path.GetFileName(file), file));
        }
        return result;
    }

    public ExtfsHandler? HandlerFor(FileName name) => Handlers.FirstOrDefault(h => new FileMask(h.Mask).IsMatch(name));

    private sealed class Mount
    {
        public required FileRef Outer { get; init; }
        public required string Script { get; init; }
        public required string ArchivePath { get; init; }
        public required string CacheDirectory { get; init; }
        public bool OwnsArchiveCopy { get; init; }
        public required ArchiveCatalog Catalog { get; set; }
    }

    public async Task<Location> MountAsync(FileRef outer, CancellationToken cancellationToken)
    {
        var root = outer.DisplayPath + "#extfs";
        if (_mounts.ContainsKey(root))
            return new Location(ProviderKey, root, []);
        var handler = HandlerFor(outer.Name) ?? throw new FileSystemException(FileSystemError.NotSupported, Loc.F("No extfs script for: {0}", outer.Name.Display));
        var cache = Path.Combine(_cache, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cache);
        string archive;
        var owns = false;
        if (outer.Parent.Provider == ProviderId.Local)
            archive = outer.DisplayPath;
        else
        {
            archive = Path.Combine(cache, "archive" + Path.GetExtension(outer.Name.Display));
            var input = await _providers.Get(outer.Parent).OpenReadAsync(outer.Parent, outer.Name, cancellationToken).ConfigureAwait(false);
            await using (input.ConfigureAwait(false))
            await using (var file = File.Create(archive))
                await input.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            owns = true;
        }
        var mount = new Mount { Outer = outer, Script = handler.Script, ArchivePath = archive, CacheDirectory = cache, OwnsArchiveCopy = owns, Catalog = null! };
        mount.Catalog = await ListAsync(mount, cancellationToken).ConfigureAwait(false);
        _mounts[root] = mount;
        return new Location(ProviderKey, root, []);
    }

    private async Task<ArchiveCatalog> ListAsync(Mount mount, CancellationToken ct)
    {
        var output = await RunAsync(mount, ct, "list", mount.ArchivePath).ConfigureAwait(false);
        var entries = new List<RawEntry>();
        foreach (var line in output.Split('\n'))
            if (ParseListLine(line) is { } entry)
                entries.Add(entry);
        return ArchiveCatalog.Build(entries, ArchiveLimits.Default);
    }

    // "-rw-r--r-- 1 owner group 1234 Jan 31 12:00 path/name -> target"  (MC extfs; also "Jan 31 2023")
    // "-rw-r--r-- owner/group 1234 2024-01-31 12:00 path/name"         (tar tv)
    [GeneratedRegex(@"^(?<perm>[-dlcbps][-rwxsStTlL]{9})[.+@]?\s+(?:(?<links>\d+)\s+)?(?<owner>\S+)(?:\s+(?<group>\S+))?\s+(?<size>\d+)\s+(?<date>(?:\w{3}\s+\d{1,2}\s+(?:\d{1,2}:\d{2}|\d{4}))|(?:\d{4}-\d{2}-\d{2}(?:\s+\d{1,2}:\d{2}(?::\d{2})?)?))\s+(?<name>.+)$")]
    private static partial Regex ListLine();

    internal static RawEntry? ParseListLine(string line)
    {
        var m = ListLine().Match(line.TrimEnd('\r'));
        if (!m.Success)
            return null;
        var perm = m.Groups["perm"].Value;
        var name = m.Groups["name"].Value;
        string? target = null;
        if (perm[0] == 'l' && name.IndexOf(" -> ", StringComparison.Ordinal) is var arrow and > 0)
        {
            target = name[(arrow + 4)..];
            name = name[..arrow];
        }
        if (name.StartsWith("./", StringComparison.Ordinal))
            name = name[2..];
        var date = m.Groups["date"].Value;
        DateTimeOffset? modified = null;
        string[] formats = ["MMM d HH:mm", "MMM d yyyy", "MMM dd HH:mm", "MMM dd yyyy", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"];
        var normalized = Regex.Replace(date, @"\s+", " ");
        if (DateTime.TryParseExact(normalized, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
            modified = new DateTimeOffset(d);
        uint mode = 0;
        for (var i = 0; i < 9; i++)
            if (perm[1 + i] is not ('-' or 'S' or 'T'))
                mode |= 0x100u >> i;
        return new RawEntry(name, perm[0] == 'd', long.Parse(m.Groups["size"].Value, CultureInfo.InvariantCulture), modified, mode, target);
    }

    /// <summary>Runs the script (no shell) and returns its standard output; a failure becomes a FileSystemException.</summary>
    private async Task<string> RunAsync(Mount mount, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo(mount.Script)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = mount.CacheDirectory,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["MC_EXT_ONLYTAGS"] = string.Empty;
        using var process = Process.Start(psi) ?? throw new FileSystemException(FileSystemError.Io, Loc.F("Cannot start: {0}", mount.Script));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new FileSystemException(FileSystemError.Io, Loc.F("The extfs script did not respond: {0} {1}", Path.GetFileName(mount.Script), args[0]));
        }
        if (process.ExitCode != 0)
            throw new FileSystemException(args[0] is "copyin" or "rm" or "mkdir" or "rmdir" ? FileSystemError.ReadOnly : FileSystemError.Io,
                $"{Path.GetFileName(mount.Script)} {args[0]}: {(await errors.ConfigureAwait(false)).Trim()}");
        return await output.ConfigureAwait(false);
    }

    private Mount MountOf(Location l) =>
        _mounts.TryGetValue(l.Root, out var m) ? m : throw new FileSystemException(FileSystemError.NotFound, Loc.F("Not open: {0}", l.Root));

    private static string Stored(Location parent, FileName name) => string.Join('/', parent.Segments.Add(name).Select(s => s.Display));

    public FileRef? OuterOf(Location root) => _mounts.TryGetValue(root.Root, out var m) ? m.Outer : null;

    public ProviderCapabilities GetCapabilities(Location location) => ProviderCapabilities.None;

    private static FileEntry ToEntry(ArchiveNode n) => new()
    {
        Name = n.Name,
        Kind = n.Kind,
        Size = n.Size,
        Modified = n.Modified,
        Accessed = n.Modified,
        Changed = n.Modified,
        Mode = n.Mode,
        LinkCount = 1,
        LinkTarget = n.LinkTarget,
    };

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var node = MountOf(directory).Catalog.Find(directory.Segments) ?? throw new FileSystemException(FileSystemError.NotFound, directory.DisplayPath);
        yield return [.. node.Children.Values.Select(ToEntry)];
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var node = MountOf(parent).Catalog.Find(parent.Segments.Add(name)) ?? throw new FileSystemException(FileSystemError.NotFound, name.Display);
        return Task.FromResult(ToEntry(node));
    }

    public async Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = MountOf(parent);
        var target = Path.Combine(mount.CacheDirectory, Guid.NewGuid().ToString("N"));
        await RunAsync(mount, cancellationToken, "copyout", mount.ArchivePath, Stored(parent, name), target).ConfigureAwait(false);
        return new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.DeleteOnClose);
    }

    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken)
    {
        var mount = MountOf(parent);
        var temp = Path.Combine(mount.CacheDirectory, Guid.NewGuid().ToString("N"));
        return Task.FromResult<IWriteSession>(new CopyInSession(this, mount, parent, name, temp));
    }

    private sealed class CopyInSession(ExtfsProvider owner, Mount mount, Location parent, FileName name, string temp) : IWriteSession
    {
        public Stream Stream { get; } = File.Create(temp);

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await Stream.DisposeAsync().ConfigureAwait(false);
            await owner.RunAsync(mount, cancellationToken, "copyin", mount.ArchivePath, Stored(parent, name), temp).ConfigureAwait(false);
            await owner.RefreshAsync(mount, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            await Stream.DisposeAsync().ConfigureAwait(false);
            File.Delete(temp);
        }
    }

    private async Task RefreshAsync(Mount mount, CancellationToken ct)
    {
        mount.Catalog = await ListAsync(mount, ct).ConfigureAwait(false);
        if (mount.OwnsArchiveCopy)
        {
            // a remote archive: the changed copy goes back
            var provider = _providers.Get(mount.Outer.Parent);
            var session = await provider.BeginWriteAsync(mount.Outer.Parent, mount.Outer.Name, new WriteOptions { Overwrite = true }, ct).ConfigureAwait(false);
            await using (session.ConfigureAwait(false))
            {
                await using (var data = File.OpenRead(mount.ArchivePath))
                    await data.CopyToAsync(session.Stream, ct).ConfigureAwait(false);
                await session.CommitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    public async Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = MountOf(parent);
        await RunAsync(mount, cancellationToken, "mkdir", mount.ArchivePath, Stored(parent, name)).ConfigureAwait(false);
        await RefreshAsync(mount, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = MountOf(parent);
        var node = mount.Catalog.Find(parent.Segments.Add(name));
        await RunAsync(mount, cancellationToken, node?.IsDirectory == true ? "rmdir" : "rm", mount.ArchivePath, Stored(parent, name)).ConfigureAwait(false);
        await RefreshAsync(mount, cancellationToken).ConfigureAwait(false);
    }

    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) =>
        throw new FileSystemException(FileSystemError.CrossDevice, Loc.T("In extfs, rename means copy and delete."));

    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) =>
        throw new FileSystemException(FileSystemError.NotSupported, Loc.T("extfs cannot create links."));

    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) =>
        throw new FileSystemException(FileSystemError.NotSupported, Loc.T("extfs cannot set permissions."));

    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(null);
    public IDirectoryWatch? Watch(Location directory) => null;

    /// <summary>Closes an archive and removes its cache.</summary>
    public void Unmount(Location root)
    {
        if (_mounts.TryRemove(root.Root, out var m))
            Directory.Delete(m.CacheDirectory, recursive: true);
    }

    public void Dispose()
    {
        _mounts.Clear();
        try
        {
            Directory.Delete(_cache, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
