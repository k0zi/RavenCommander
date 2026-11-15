using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Panels;

/// <summary>One row of a panel: a listed entry, or the synthetic ".." row leading to the parent.</summary>
public sealed record PanelItem(FileEntry Entry, bool IsParentLink = false)
{
    public static PanelItem ParentLink { get; } = new(new FileEntry { Name = FileName.FromString(".."), Kind = FileKind.Directory }, true);

    public FileName Name => Entry.Name;
    public bool IsDirectoryLike => IsParentLink || Entry.IsDirectoryLike;

    /// <summary>The real entry: the origin of a virtual row, otherwise this name in <paramref name="directory"/>.</summary>
    public FileRef RefIn(Location directory) => Entry.Origin ?? new FileRef(directory, Name, Entry.Identity);
}
