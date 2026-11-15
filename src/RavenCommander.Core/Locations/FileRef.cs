namespace RavenCommander.Core.Locations;

/// <summary>Reference to one entry: its parent directory and raw name, plus the backend identity when known.</summary>
public sealed record FileRef(Location Parent, FileName Name, FileIdentity? Identity = null)
{
    public Location AsLocation() => Parent.Child(Name);
    public string DisplayPath => AsLocation().DisplayPath;
}

/// <summary>Backend identity of a file (device + inode on POSIX).</summary>
public readonly record struct FileIdentity(ulong Device, ulong Inode);
