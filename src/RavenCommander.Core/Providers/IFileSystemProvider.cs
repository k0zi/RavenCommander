using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Providers;

/// <summary>
/// A file system backend. All operations are asynchronous and cancellable; they are called
/// off the UI thread. Errors are reported as <see cref="FileSystemException"/>.
/// </summary>
public interface IFileSystemProvider
{
    ProviderId Id { get; }

    ProviderCapabilities GetCapabilities(Location location);

    /// <summary>Lists a directory in batches (without "." and "..").</summary>
    IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory, CancellationToken cancellationToken);

    /// <summary>Metadata of one entry; symbolic links are not followed (the link itself is described).</summary>
    Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken);

    Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken);

    /// <summary>
    /// Starts writing <paramref name="name"/> in <paramref name="parent"/>. Nothing is visible at the
    /// target until <see cref="IWriteSession.CommitAsync"/> succeeds; disposing without commit discards the data.
    /// </summary>
    Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken);

    Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken);

    Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken);

    /// <summary>Deletes a file, a link or an empty directory (no recursion; recursion is planned by the operation layer).</summary>
    Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken);

    Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken);

    Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken);

    /// <summary>Space information of the volume holding <paramref name="location"/>, or null when unknown.</summary>
    Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken);

    /// <summary>Watches a directory; returns null when watching is not supported for this location.</summary>
    IDirectoryWatch? Watch(Location directory);
}

public interface IWriteSession : IAsyncDisposable
{
    Stream Stream { get; }

    /// <summary>Flushes the data to stable storage and makes it visible at the target name.</summary>
    Task CommitAsync(CancellationToken cancellationToken);
}

public sealed record WriteOptions
{
    public static readonly WriteOptions Default = new();
    /// <summary>When false, commit fails with <see cref="FileSystemError.AlreadyExists"/> if the target exists.</summary>
    public bool Overwrite { get; init; }
    /// <summary>Permission bits for the new file, or null for the backend default.</summary>
    public uint? Mode { get; init; }
    public long? ExpectedLength { get; init; }
}

public enum LinkKind
{
    Symbolic,
    Hard,
}

public sealed record MetadataChange
{
    public uint? Mode { get; init; }
    public uint? Uid { get; init; }
    public uint? Gid { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public DateTimeOffset? Accessed { get; init; }
    /// <summary>Linux inode flags (FS_IOC_SETFLAGS) to set and clear; providers without them throw <see cref="FileSystemError.NotSupported"/>.</summary>
    public uint InodeFlagsSet { get; init; }
    public uint InodeFlagsClear { get; init; }
}

public sealed record SpaceInfo(long Total, long Free, long Available);

public interface IDirectoryWatch : IDisposable
{
    /// <summary>Raised from a background thread; <c>true</c> means the change set is unknown (buffer overflow) and a full reload is required.</summary>
    event Action<WatchChange>? Changed;
}

public sealed record WatchChange(bool RequiresFullReload, FileName? Name);

/// <summary>An extended attribute (xattr); POSIX ACLs are the "system.posix_acl_*" ones.</summary>
public sealed record ExtendedAttribute(string Name, byte[] Value);

/// <summary>Optional provider capability: extended attributes of entries (links are not followed).</summary>
public interface IExtendedAttributeProvider
{
    Task<IReadOnlyList<ExtendedAttribute>> GetExtendedAttributesAsync(Location parent, FileName name, CancellationToken cancellationToken);

    Task SetExtendedAttributeAsync(Location parent, FileName name, ExtendedAttribute attribute, CancellationToken cancellationToken);
}

/// <summary>
/// Optional: a provider whose roots live inside a file of another provider (an archive). At such a root
/// ".." leads back to the directory of the outer file.
/// </summary>
public interface IContainerProvider
{
    /// <summary>The file a root location was opened from, or null.</summary>
    FileRef? OuterOf(Location root);
}

/// <summary>Optional: a provider that remembers listings (P08); a manual refresh (Ctrl+R) drops them first.</summary>
public interface ICachingProvider
{
    void Invalidate(Location directory);
}

/// <summary>
/// Optional: copying a file between two locations of the same backend without the data passing through
/// this machine (FTP FXP, server-side copy). A <see cref="FileSystemError.NotSupported"/> failure makes
/// the file operations fall back to an ordinary streamed copy.
/// </summary>
public interface IServerCopyProvider
{
    bool CanCopyDirect(Location sourceParent, Location targetParent);
    Task CopyDirectAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken);
}

/// <summary>
/// Optional: writing at the end of an existing file in place. Without it, resume and append rewrite the
/// target through a new temporary file (atomic, but the existing part is copied again).
/// </summary>
public interface IAppendProvider
{
    /// <summary>F02: a stream that writes at the end of an existing file (resume, append); not atomic.</summary>
    Task<Stream> OpenAppendAsync(Location parent, FileName name, CancellationToken cancellationToken);
}

/// <summary>
/// Optional: a provider that collects writes (archives are rewritten as a whole). File operations call
/// <see cref="FlushAsync"/> once for every location they wrote to or deleted from, after the last item.
/// </summary>
public interface IBatchingProvider
{
    Task FlushAsync(Location location, CancellationToken cancellationToken);
}
