using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text.Json.Nodes;
using RavenCommander.Archives;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Plugins;

/// <summary>A plugin found in the plugins directory ("&lt;dir&gt;/plugin.json": {"assembly": "X.dll"}).</summary>
public sealed record PluginDescriptor(string Directory, string Assembly);

/// <summary>Finds and starts plugins; each gets its own host process.</summary>
public sealed class PluginManager(string hostExecutable) : IDisposable
{
    private readonly List<PluginProcess> _plugins = [];

    public IReadOnlyList<PluginProcess> Plugins => _plugins;

    public static IReadOnlyList<PluginDescriptor> Discover(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
            return [];
        var result = new List<PluginDescriptor>();
        foreach (var dir in System.IO.Directory.GetDirectories(directory))
        {
            var manifest = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifest))
                continue;
            try
            {
                var assembly = JsonNode.Parse(File.ReadAllText(manifest))?["assembly"]?.GetValue<string>();
                if (assembly != null && File.Exists(Path.Combine(dir, assembly)))
                    result.Add(new PluginDescriptor(dir, Path.Combine(dir, assembly)));
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }
        return result;
    }

    public PluginProcess Add(string assembly)
    {
        var plugin = new PluginProcess(hostExecutable, assembly);
        _plugins.Add(plugin);
        return plugin;
    }

    /// <summary>Starts every plugin once to learn its roles; failing ones are reported and left out.</summary>
    public async Task<IReadOnlyList<string>> InitializeAsync()
    {
        var problems = new List<string>();
        foreach (var p in _plugins.ToList())
        {
            try
            {
                await p.HelloAsync().ConfigureAwait(false);
            }
            catch (PluginException ex)
            {
                problems.Add($"{Path.GetFileName(p.PluginAssembly)}: {ex.Message}");
                _plugins.Remove(p);
                p.Dispose();
            }
        }
        return problems;
    }

    /// <summary>WDX: the fields of every content plugin for a file (failing plugins are skipped).</summary>
    public async Task<IReadOnlyList<(string Field, string Value)>> FieldsAsync(string path)
    {
        var result = new List<(string, string)>();
        foreach (var p in _plugins.Where(p => p.Info?.Has("content") == true && !p.IsDisabled))
        {
            foreach (var field in p.Info!.Fields)
            {
                try
                {
                    if ((await p.CallAsync("content.get", new JsonObject { ["path"] = path, ["field"] = field }).ConfigureAwait(false))?.GetValue<string>() is { } value)
                        result.Add(($"{p.Info.Name}: {field}", value));
                }
                catch (PluginException)
                {
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>WLX: a viewer plugin's text for a file, or null.</summary>
    public async Task<string?> RenderAsync(string path)
    {
        foreach (var p in _plugins.Where(p => p.Info?.Has("viewer") == true && !p.IsDisabled))
        {
            try
            {
                if ((await p.CallAsync("viewer.canView", new JsonObject { ["path"] = path }).ConfigureAwait(false))?.GetValue<bool>() == true)
                    return (await p.CallAsync("viewer.render", new JsonObject { ["path"] = path }).ConfigureAwait(false))?.GetValue<string>();
            }
            catch (PluginException)
            {
            }
        }
        return null;
    }

    public void Dispose()
    {
        foreach (var p in _plugins)
            p.Dispose();
    }
}

internal static class PluginEntries
{
    public static IReadOnlyList<RawEntry> Parse(JsonNode? node) =>
        node is JsonArray array
            ? [.. array.Select(e => new RawEntry(
                e!["path"]!.GetValue<string>(),
                e["dir"]!.GetValue<bool>(),
                e["size"]!.GetValue<long>(),
                DateTimeOffset.Parse(e["modified"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                null, null))]
            : [];

    public static FileSystemException Error(PluginException ex) => new(FileSystemError.Io, ex.Message, 0, ex);
}

/// <summary>WFX: a file system plugin as a read-only provider ("plugin://name").</summary>
public sealed class PluginFileSystemProvider(PluginProcess plugin) : IFileSystemProvider
{
    public ProviderId Id { get; } = new("plugin-fs:" + Path.GetFileNameWithoutExtension(plugin.PluginAssembly));
    public Location Root => new(Id, $"plugin://{plugin.Info?.DisplayName ?? Path.GetFileNameWithoutExtension(plugin.PluginAssembly)}", []);

    private static string PathOf(Location l) => "/" + string.Join('/', l.Segments.Select(s => s.Display));

    public ProviderCapabilities GetCapabilities(Location location) => ProviderCapabilities.ReadOnly;

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        JsonNode? result;
        try
        {
            result = await plugin.CallAsync("fs.list", new JsonObject { ["path"] = PathOf(directory) }).ConfigureAwait(false);
        }
        catch (PluginException ex)
        {
            throw PluginEntries.Error(ex);
        }
        yield return [.. PluginEntries.Parse(result).Select(e => new FileEntry
        {
            Name = FileName.FromString(e.Key.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1]),
            Kind = e.IsDirectory ? FileKind.Directory : FileKind.File,
            Size = e.Size,
            Modified = e.Modified ?? DateTimeOffset.UnixEpoch,
            Mode = e.IsDirectory ? 0x1EDu : 0x1A4u,
            LinkCount = 1,
        })];
    }

    public async Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        await foreach (var batch in ListAsync(parent, cancellationToken).ConfigureAwait(false))
            if (batch.FirstOrDefault(e => e.Name == name) is { } entry)
                return entry;
        throw new FileSystemException(FileSystemError.NotFound, name.Display);
    }

    public async Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        try
        {
            var data = await plugin.CallAsync("fs.read", new JsonObject { ["path"] = PathOf(parent.Child(name)) }).ConfigureAwait(false);
            return new MemoryStream(Convert.FromBase64String(data!.GetValue<string>()), writable: false);
        }
        catch (PluginException ex)
        {
            throw PluginEntries.Error(ex);
        }
    }

    private static FileSystemException ReadOnly() => new(FileSystemError.ReadOnly, Loc.T("The plugin file system is read-only."));
    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken) => throw ReadOnly();
    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw ReadOnly();
    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) => throw ReadOnly();
    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw ReadOnly();
    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) => throw ReadOnly();
    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) => throw ReadOnly();
    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(null);
    public IDirectoryWatch? Watch(Location directory) => null;
}

/// <summary>WCX: archives opened by plugins (read only), with the same safety checks as built-in archives.</summary>
public sealed class PluginArchiveProvider(IReadOnlyList<PluginProcess> plugins) : IFileSystemProvider, IContainerProvider
{
    public static readonly ProviderId ProviderKey = new("plugin-archive");
    private readonly Dictionary<string, (FileRef Outer, PluginProcess Plugin, string Path, ArchiveCatalog Catalog)> _mounts = [];

    public ProviderId Id => ProviderKey;

    public PluginProcess? PluginFor(FileName name) =>
        plugins.FirstOrDefault(p => p.Info?.Has("archive") == true && !p.IsDisabled
            && p.Info.Extensions.Any(x => name.Display.EndsWith(x, StringComparison.OrdinalIgnoreCase)));

    public async Task<Location> MountAsync(FileRef outer, CancellationToken cancellationToken)
    {
        var plugin = PluginFor(outer.Name) ?? throw new FileSystemException(FileSystemError.NotSupported, Loc.F("No plugin for: {0}", outer.Name.Display));
        if (outer.Parent.Provider != ProviderId.Local)
            throw new FileSystemException(FileSystemError.NotSupported, Loc.T("Plugin archives can only be opened from local files."));
        try
        {
            var list = await plugin.CallAsync("archive.list", new JsonObject { ["archive"] = outer.DisplayPath }).ConfigureAwait(false);
            var catalog = ArchiveCatalog.Build(PluginEntries.Parse(list), ArchiveLimits.Default);
            var root = outer.DisplayPath + "#plugin";
            lock (_mounts)
                _mounts[root] = (outer, plugin, outer.DisplayPath, catalog);
            return new Location(ProviderKey, root, []);
        }
        catch (PluginException ex)
        {
            throw PluginEntries.Error(ex);
        }
    }

    private (FileRef Outer, PluginProcess Plugin, string Path, ArchiveCatalog Catalog) MountOf(Location l)
    {
        lock (_mounts)
            return _mounts.TryGetValue(l.Root, out var m) ? m : throw new FileSystemException(FileSystemError.NotFound, l.Root);
    }

    public FileRef? OuterOf(Location root)
    {
        lock (_mounts)
            return _mounts.TryGetValue(root.Root, out var m) ? m.Outer : null;
    }

    public ProviderCapabilities GetCapabilities(Location location) => ProviderCapabilities.ReadOnly;

    private static FileEntry ToEntry(ArchiveNode n) => new()
    {
        Name = n.Name, Kind = n.Kind, Size = n.Size, Modified = n.Modified, Accessed = n.Modified, Changed = n.Modified, Mode = n.Mode, LinkCount = 1,
    };

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var node = MountOf(directory).Catalog.Find(directory.Segments) ?? throw new FileSystemException(FileSystemError.NotFound, directory.DisplayPath);
        yield return [.. node.Children.Values.Select(ToEntry)];
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.FromResult(ToEntry(MountOf(parent).Catalog.Find(parent.Segments.Add(name)) ?? throw new FileSystemException(FileSystemError.NotFound, name.Display)));

    public async Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var mount = MountOf(parent);
        var node = mount.Catalog.Find(parent.Segments.Add(name)) ?? throw new FileSystemException(FileSystemError.NotFound, name.Display);
        try
        {
            var data = await mount.Plugin.CallAsync("archive.extract", new JsonObject { ["archive"] = mount.Path, ["entry"] = node.EntryKey }).ConfigureAwait(false);
            return new MemoryStream(Convert.FromBase64String(data!.GetValue<string>()), writable: false);
        }
        catch (PluginException ex)
        {
            throw PluginEntries.Error(ex);
        }
    }

    private static FileSystemException ReadOnly() => new(FileSystemError.ReadOnly, Loc.T("The plugin archive is read-only."));
    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken) => throw ReadOnly();
    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw ReadOnly();
    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) => throw ReadOnly();
    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw ReadOnly();
    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) => throw ReadOnly();
    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) => throw ReadOnly();
    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(null);
    public IDirectoryWatch? Watch(Location directory) => null;
}
