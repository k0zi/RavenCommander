namespace RavenCommander.Core.Locations;

public enum FileKind
{
    Unknown,
    File,
    Directory,
    SymbolicLink,
    BlockDevice,
    CharacterDevice,
    Fifo,
    Socket,
}

/// <summary>Metadata of one directory entry as listed by a provider.</summary>
public sealed record FileEntry
{
    public required FileName Name { get; init; }
    public required FileKind Kind { get; init; }
    public long Size { get; init; }
    public DateTimeOffset Modified { get; init; }
    public DateTimeOffset Accessed { get; init; }
    public DateTimeOffset Changed { get; init; }
    /// <summary>POSIX mode bits (permissions and special bits, without the type bits).</summary>
    public uint Mode { get; init; }
    public uint Uid { get; init; }
    public uint Gid { get; init; }
    public ulong LinkCount { get; init; }
    /// <summary>Bytes actually allocated on disk, or null when unknown; less than <see cref="Size"/> for a sparse file.</summary>
    public long? AllocatedBytes { get; init; }

    /// <summary>A regular file with holes (fewer allocated bytes than its length).</summary>
    public bool IsSparse => Kind == FileKind.File && AllocatedBytes is { } a && a < Size;
    public FileIdentity? Identity { get; init; }
    /// <summary>P10: in a virtual listing (search results, file lists) the real entry this row stands for.</summary>
    public FileRef? Origin { get; init; }

    /// <summary>For symbolic links: the raw link target.</summary>
    public byte[]? LinkTarget { get; init; }
    /// <summary>For symbolic links: the kind of the final target, or null when the link is broken or looping.</summary>
    public FileKind? LinkTargetKind { get; init; }

    public bool IsSymbolicLink => Kind == FileKind.SymbolicLink;
    public bool IsBrokenLink => IsSymbolicLink && LinkTargetKind is null;

    /// <summary>A directory, or a symbolic link pointing to one: something you can enter.</summary>
    public bool IsDirectoryLike => Kind == FileKind.Directory || LinkTargetKind == FileKind.Directory;

    public bool IsHidden => Name.IsHiddenDotFile;
}
