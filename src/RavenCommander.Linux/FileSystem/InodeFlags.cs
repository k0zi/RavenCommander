using RavenCommander.Core.Localization;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Linux.Interop;
using static RavenCommander.Linux.Interop.LibC;

namespace RavenCommander.Linux.FileSystem;

/// <summary>One Linux inode flag as shown by lsattr / set by chattr.</summary>
public sealed record InodeFlag(char Letter, uint Bit, string Title, bool Editable);

/// <summary>F05: Linux inode flags (chattr/lsattr) through FS_IOC_GETFLAGS / FS_IOC_SETFLAGS.</summary>
[Requirement("F05")]
public static unsafe class InodeFlags
{
    public const uint Append = 0x20, Immutable = 0x10, NoDump = 0x40, NoAtime = 0x80, Compress = 0x4, NoCow = 0x800000, Sync = 0x8;

    /// <summary>The flags in lsattr order; the editable ones are those a file system commonly accepts from chattr.</summary>
    public static IReadOnlyList<InodeFlag> Known { get; } =
    [
        new('s', 0x1, Loc.T("Secure deletion"), false),
        new('u', 0x2, Loc.T("Undeletable"), false),
        new('S', Sync, Loc.T("Synchronous writes"), true),
        new('D', 0x10000, Loc.T("Synchronous directory updates"), false),
        new('i', Immutable, Loc.T("Immutable (root)"), true),
        new('a', Append, Loc.T("Append only (root)"), true),
        new('d', NoDump, Loc.T("No dump"), true),
        new('A', NoAtime, Loc.T("No access time updates"), true),
        new('c', Compress, Loc.T("Compressed"), true),
        new('C', NoCow, Loc.T("No copy-on-write"), true),
        new('e', 0x80000, "Extents", false),
        new('j', 0x4000, Loc.T("Data journaling"), false),
        new('I', 0x1000, Loc.T("Indexed directory"), false),
        new('t', 0x8000, Loc.T("No tail-merging"), false),
        new('T', 0x20000, Loc.T("Top of directory hierarchy"), false),
        new('E', 0x800, Loc.T("Encrypted"), false),
        new('F', 0x40000000, Loc.T("Case-insensitive"), false),
        new('P', 0x20000000, Loc.T("Inherit project ID"), false),
        new('V', 0x100000, Loc.T("Verity-protected"), false),
    ];

    /// <summary>lsattr-style text, e.g. "----i--A-----".</summary>
    public static string Format(uint flags) =>
        string.Concat(Known.Select(f => (flags & f.Bit) != 0 ? f.Letter : '-'));

    /// <summary>The flags of a file or directory, or null when the file system has none (or it is a link or special file).</summary>
    public static uint? TryGet(Location parent, FileName name)
    {
        var fd = Open(NativePath.Of(parent, name));
        if (fd < 0)
            return null;
        try
        {
            int flags;
            return ioctl(fd, FS_IOC_GETFLAGS, &flags) == 0 ? (uint)flags : null;
        }
        finally
        {
            close(fd);
        }
    }

    /// <summary>Sets and clears flags; throws <see cref="Core.Providers.FileSystemException"/> on failure.</summary>
    public static void Change(Location parent, FileName name, uint set, uint clear)
    {
        var display = NativePath.Display(parent, name);
        var fd = Open(NativePath.Of(parent, name));
        if (fd < 0)
            throw Errno.Last("Opening", display);
        try
        {
            int flags;
            if (ioctl(fd, FS_IOC_GETFLAGS, &flags) != 0)
                throw Errno.Last("Reading the attributes of", display);
            var next = (int)(((uint)flags & ~clear) | set);
            if (next != flags && ioctl(fd, FS_IOC_SETFLAGS, &next) != 0)
                throw Errno.Last("Changing the attributes of", display);
        }
        finally
        {
            close(fd);
        }
    }

    private static int Open(byte[] path)
    {
        fixed (byte* p = path)
            return open(p, O_RDONLY | O_NONBLOCK | O_NOFOLLOW | O_CLOEXEC, 0);
    }
}
