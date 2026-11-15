using RavenCommander.Core.Localization;
using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;

namespace RavenCommander.Archives;

/// <summary>A03: bounds against archive bombs and absurd archives; exceeding one refuses the archive.</summary>
public sealed record ArchiveLimits
{
    public static readonly ArchiveLimits Default = new();
    public int MaxEntries { get; init; } = 1_000_000;
    public int MaxDepth { get; init; } = 64;
    public long MaxTotalSize { get; init; } = 1L << 40; // 1 TiB unpacked
}

/// <summary>One entry of an archive as the panel shows it.</summary>
public sealed class ArchiveNode
{
    public required FileName Name { get; init; }
    public FileKind Kind { get; set; }
    public long Size { get; set; }
    public DateTimeOffset Modified { get; set; }
    public uint Mode { get; set; }
    /// <summary>Symbolic links: the stored target.</summary>
    public byte[]? LinkTarget { get; set; }
    /// <summary>The entry in the archive file (null: an implied directory, or added and not yet written).</summary>
    public string? EntryKey { get; set; }
    /// <summary>Tar: where the entry's data starts in the (uncompressed) tar file.</summary>
    public long? DataOffset { get; set; }
    /// <summary>Added content waiting for the next write of the archive.</summary>
    public string? StagedFile { get; set; }
    public ArchiveNode? Parent { get; set; }
    public SortedDictionary<FileName, ArchiveNode> Children { get; } = [];

    public bool IsDirectory => Kind == FileKind.Directory;

    public string Path
    {
        get
        {
            var parts = new List<string>();
            for (var n = this; n.Parent != null; n = n.Parent)
                parts.Add(n.Name.Display);
            parts.Reverse();
            return string.Join('/', parts);
        }
    }
}

/// <summary>An entry as read from the archive, before it is checked and placed in the tree.</summary>
public sealed record RawEntry(string Key, bool IsDirectory, long Size, DateTimeOffset? Modified, uint? Mode, string? LinkTarget, long? DataOffset = null);

/// <summary>
/// A03: builds the tree of an archive from its entries and refuses what could escape the target on
/// extraction: absolute names, ".." segments, entries below a symbolic link, links pointing outside the
/// archive, and names with NUL. Refused entries are listed in <see cref="Warnings"/>.
/// </summary>
[Requirement("A03")]
public sealed class ArchiveCatalog
{
    public ArchiveNode Root { get; } = new() { Name = FileName.FromString("root"), Kind = FileKind.Directory };
    public List<string> Warnings { get; } = [];
    public long TotalSize { get; private set; }
    public int Count { get; private set; }

    public static ArchiveCatalog Build(IEnumerable<RawEntry> entries, ArchiveLimits limits)
    {
        var catalog = new ArchiveCatalog();
        var links = new List<(ArchiveNode Node, string[] Path)>();
        foreach (var entry in entries)
        {
            if (++catalog.Count > limits.MaxEntries)
                throw new InvalidDataException(Loc.P("Suspicious archive: more than {0:N0} entry.|Suspicious archive: more than {0:N0} entries.", limits.MaxEntries, limits.MaxEntries));
            if (!entry.IsDirectory)
                catalog.TotalSize += Math.Max(0, entry.Size);
            if (catalog.TotalSize > limits.MaxTotalSize)
                throw new InvalidDataException(Loc.T("Suspicious archive: the unpacked size exceeds the limit."));
            if (Normalize(entry.Key) is not { } parts)
            {
                catalog.Warnings.Add(Loc.F("Skipped (dangerous name): {0}", entry.Key));
                continue;
            }
            if (parts.Length == 0)
                continue; // "./" itself
            if (parts.Length > limits.MaxDepth)
            {
                catalog.Warnings.Add(Loc.F("Skipped (nested too deep): {0}", entry.Key));
                continue;
            }
            if (catalog.Place(entry, parts) is { } node && node.Kind == FileKind.SymbolicLink)
                links.Add((node, parts));
        }
        // links that point outside the archive are refused (an extracted link must not lead out of the target)
        foreach (var (node, path) in links)
        {
            if (node.Parent is null || !node.Parent.Children.ContainsKey(node.Name))
                continue;
            if (!StaysInside(path, node.LinkTarget!))
            {
                node.Parent.Children.Remove(node.Name);
                catalog.Warnings.Add(Loc.F("Skipped (link points outside the archive): {0} → {1}", string.Join('/', path), Encoding.UTF8.GetString(node.LinkTarget!)));
            }
        }
        return catalog;
    }

    /// <summary>The path segments of an entry name, or null when it is unsafe.</summary>
    internal static string[]? Normalize(string key)
    {
        if (key.Contains('\0', StringComparison.Ordinal))
            return null;
        var text = key.Replace('\\', '/');
        if (text.StartsWith('/') || (text.Length >= 2 && text[1] == ':'))
            return null; // absolute (also "C:")
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        return parts.Any(p => p == "..") ? null : parts;
    }

    private static bool StaysInside(string[] linkPath, byte[] target)
    {
        var text = Encoding.UTF8.GetString(target);
        if (text.StartsWith('/'))
            return false;
        var depth = linkPath.Length - 1; // the link's directory
        foreach (var part in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            depth += part == ".." ? -1 : 1;
            if (depth < 0)
                return false;
        }
        return true;
    }

    private ArchiveNode? Place(RawEntry entry, string[] parts)
    {
        var dir = Root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var name = FileName.FromString(parts[i]);
            if (dir.Children.TryGetValue(name, out var existing))
            {
                if (existing.Kind == FileKind.SymbolicLink)
                {
                    Warnings.Add(Loc.F("Skipped (entry below a link): {0}", entry.Key));
                    return null;
                }
                if (existing.Kind != FileKind.Directory)
                {
                    Warnings.Add(Loc.F("Skipped (entry below a file): {0}", entry.Key));
                    return null;
                }
                dir = existing;
                continue;
            }
            var created = new ArchiveNode { Name = name, Kind = FileKind.Directory, Parent = dir, Mode = 0x1ED, Modified = entry.Modified ?? DateTimeOffset.UnixEpoch };
            dir.Children[name] = created;
            dir = created;
        }
        var leafName = FileName.FromString(parts[^1]);
        var kind = entry.LinkTarget is { Length: > 0 } ? FileKind.SymbolicLink : entry.IsDirectory ? FileKind.Directory : FileKind.File;
        if (dir.Children.TryGetValue(leafName, out var old))
        {
            if (old.Kind == FileKind.Directory && kind == FileKind.Directory)
            {
                old.EntryKey = entry.Key;
                old.Modified = entry.Modified ?? old.Modified;
                old.Mode = entry.Mode ?? old.Mode;
                return old;
            }
            if (old.Kind == FileKind.Directory && old.Children.Count > 0)
            {
                Warnings.Add(Loc.F("Skipped (entry named like a directory): {0}", entry.Key));
                return null;
            }
        }
        var node = new ArchiveNode
        {
            Name = leafName,
            Kind = kind,
            Size = kind == FileKind.File ? entry.Size : 0,
            Modified = entry.Modified ?? DateTimeOffset.UnixEpoch,
            Mode = entry.Mode ?? (kind == FileKind.Directory ? 0x1EDu : 0x1A4u),
            LinkTarget = kind == FileKind.SymbolicLink ? Encoding.UTF8.GetBytes(entry.LinkTarget!) : null,
            EntryKey = entry.Key,
            DataOffset = entry.DataOffset,
            Parent = dir,
        };
        dir.Children[leafName] = node; // a later entry of the same name wins (as tar does)
        return node;
    }

    public ArchiveNode? Find(IEnumerable<FileName> path)
    {
        var node = Root;
        foreach (var segment in path)
            if (!node.Children.TryGetValue(segment, out node!))
                return null;
        return node;
    }
}
