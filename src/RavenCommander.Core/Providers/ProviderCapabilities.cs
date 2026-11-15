namespace RavenCommander.Core.Providers;

/// <summary>What a provider (or a given location of it) supports.</summary>
[Flags]
public enum ProviderCapabilities
{
    None = 0,
    ReadOnly = 1 << 0,
    AtomicRename = 1 << 1,
    Seekable = 1 << 2,
    Watch = 1 << 3,
    SymbolicLinks = 1 << 4,
    HardLinks = 1 << 5,
    PosixMetadata = 1 << 6,
    Trash = 1 << 7,
    Cancellable = 1 << 8,
    FreeSpace = 1 << 9,
}
