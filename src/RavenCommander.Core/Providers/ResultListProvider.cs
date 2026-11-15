using RavenCommander.Core.Localization;
using System.Collections.Concurrent;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Providers;

/// <summary>
/// P10: virtual, read-only directories holding found or listed files from anywhere (search results,
/// a loaded file list, the output of an external command). Each row keeps its real place in
/// <see cref="FileEntry.Origin"/>, so file operations work on the real files; a new listing drops
/// rows whose file is gone.
/// </summary>
[Requirement("P10")]
public sealed class ResultListProvider(ProviderRegistry providers) : IFileSystemProvider
{
    public static readonly ProviderId ProviderKey = new("results");
    private readonly ConcurrentDictionary<string, List<FileEntry>> _lists = new();
    private int _counter;

    public ProviderId Id => ProviderKey;

    /// <summary>A new list; the rows are named by their path relative to <paramref name="relativeTo"/> when below it.</summary>
    public Location Create(string title, IEnumerable<(FileRef Ref, FileEntry Entry)> items, Location? relativeTo = null)
    {
        var root = $"⟨{Interlocked.Increment(ref _counter)}: {title}⟩";
        var used = new HashSet<FileName>();
        var rows = new List<FileEntry>();
        foreach (var (reference, entry) in items)
        {
            var name = RowName(reference, relativeTo);
            for (var n = 2; !used.Add(name); n++)
                name = FileName.FromString($"{RowName(reference, relativeTo).Display} ({n})");
            rows.Add(entry with { Name = name, Origin = reference });
        }
        _lists[root] = rows;
        return new Location(ProviderKey, root, []);
    }

    /// <summary>Separates the path parts of a row name ('/' cannot be part of a name): U+2215 DIVISION SLASH.</summary>
    public const string Separator = "∕";

    private static FileName RowName(FileRef reference, Location? relativeTo)
    {
        var full = reference.AsLocation();
        var start = relativeTo is { } r && full.IsSameOrDescendantOf(r) && full.Segments.Length > r.Segments.Length ? r.Segments.Length : 0;
        var bytes = new List<byte>();
        if (start == 0 && full.Root != "/")
            bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(full.Root.Replace("/", Separator, StringComparison.Ordinal)));
        foreach (var s in full.Segments.AsSpan()[start..])
        {
            if (bytes.Count > 0 || start == 0)
                bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(Separator));
            bytes.AddRange(s.Bytes);
        }
        return FileName.FromBytes([.. bytes]);
    }

    /// <summary>The rows of a list as (real reference, entry), e.g. to search within the results.</summary>
    public IReadOnlyList<FileRef> Origins(Location list) =>
        _lists.TryGetValue(list.Root, out var rows) ? [.. rows.Select(r => r.Origin!)] : [];

    public ProviderCapabilities GetCapabilities(Location location) => ProviderCapabilities.ReadOnly;

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!directory.IsRoot || !_lists.TryGetValue(directory.Root, out var rows))
            throw new FileSystemException(FileSystemError.NotFound, Loc.F("The list no longer exists: {0}", directory.DisplayPath));
        // refresh: current metadata, and gone files leave the list
        var fresh = new List<FileEntry>(rows.Count);
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var origin = row.Origin!;
            try
            {
                var entry = await providers.Get(origin.Parent).StatAsync(origin.Parent, origin.Name, cancellationToken).ConfigureAwait(false);
                fresh.Add(entry with { Name = row.Name, Origin = origin });
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
            {
            }
        }
        _lists[directory.Root] = fresh;
        yield return fresh;
    }

    private FileEntry Row(Location parent, FileName name) =>
        _lists.TryGetValue(parent.Root, out var rows) && rows.FirstOrDefault(r => r.Name == name) is { } row
            ? row
            : throw new FileSystemException(FileSystemError.NotFound, Loc.F("No such row: {0}", name.Display));

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Task.FromResult(Row(parent, name));

    public Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var origin = Row(parent, name).Origin!;
        return providers.Get(origin.Parent).OpenReadAsync(origin.Parent, origin.Name, cancellationToken);
    }

    private static FileSystemException ReadOnly() =>
        new(FileSystemError.ReadOnly, Loc.T("The result list is read-only; operations run on the real files."));

    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken) => throw ReadOnly();
    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw ReadOnly();
    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) => throw ReadOnly();
    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw ReadOnly();
    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) => throw ReadOnly();
    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) => throw ReadOnly();
    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(null);
    public IDirectoryWatch? Watch(Location directory) => null;

    /// <summary>Forgets a list (e.g. when its tab is closed).</summary>
    public void Remove(Location list) => _lists.TryRemove(list.Root, out _);
}
