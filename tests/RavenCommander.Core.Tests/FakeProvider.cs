using System.Runtime.CompilerServices;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tests;

/// <summary>In-memory provider with controllable listing delays and failures.</summary>
internal sealed class FakeProvider : IFileSystemProvider
{
    public Dictionary<Location, List<FileEntry>> Directories { get; } = [];
    public Dictionary<Location, TaskCompletionSource> Gates { get; } = [];
    public HashSet<Location> Failing { get; } = [];

    public ProviderId Id => ProviderId.Local;

    public void AddDir(string path, params string[] names)
    {
        var l = Location.LocalFromPath(path);
        Directories[l] = names.Select(n => n.EndsWith('/')
            ? new FileEntry { Name = FileName.FromString(n.TrimEnd('/')), Kind = FileKind.Directory }
            : new FileEntry { Name = FileName.FromString(n), Kind = FileKind.File, Size = n.Length }).ToList();
    }

    public TaskCompletionSource Gate(string path)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Gates[Location.LocalFromPath(path)] = tcs;
        return tcs;
    }

    public ProviderCapabilities GetCapabilities(Location location) => ProviderCapabilities.None;

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Gates.TryGetValue(directory, out var gate))
            await gate.Task.WaitAsync(cancellationToken);
        if (Failing.Contains(directory))
            throw new FileSystemException(FileSystemError.AccessDenied, $"denied: {directory.DisplayPath}");
        if (!Directories.TryGetValue(directory, out var entries))
            throw new FileSystemException(FileSystemError.NotFound, $"missing: {directory.DisplayPath}");
        yield return entries;
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(new SpaceInfo(100, 50, 40));
    public IDirectoryWatch? Watch(Location directory) => null;
}
