using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>One permission bit; null when the selected items differ (three-state checkbox).</summary>
public sealed partial class PermissionBit(uint mask, bool? initial, string? title = null) : ObservableObject
{
    public uint Mask { get; } = mask;
    public string? Title { get; } = title;
    public bool? Initial { get; } = initial;
    public bool AllowMixed { get; } = initial is null;

    [ObservableProperty]
    public partial bool? Value { get; set; } = initial;
}

/// <summary>
/// F05 properties of one or more items: information, permission bits, owner, group and time.
/// Only what the user changed is applied, so a recursive change keeps each file's other bits.
/// </summary>
[Requirement("F05")]
public sealed partial class PropertiesViewModel : ObservableObject
{
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    private readonly UserDirectory _users;
    private readonly string _initialOwner;
    private readonly string _initialGroup;
    private readonly string _initialModified;

    /// <param name="flags">Linux inode flags per item (chattr), null where the item has none.</param>
    public PropertiesViewModel(IReadOnlyList<(FileRef Ref, FileEntry Entry)> items, UserDirectory users, IReadOnlyList<uint?>? flags = null)
    {
        if (items.Count == 0)
            throw new ArgumentException("No items.", nameof(items));
        _users = users;
        Items = items;
        // order: user rwx, group rwx, other rwx, setuid, setgid, sticky
        uint[] masks = [0x100, 0x80, 0x40, 0x20, 0x10, 0x8, 0x4, 0x2, 0x1, 0x800, 0x400, 0x200];
        Bits = [.. masks.Select(m =>
        {
            var set = items.Count(i => (i.Entry.Mode & m) != 0);
            return new PermissionBit(m, set == 0 ? false : set == items.Count ? true : null);
        })];
        foreach (var b in Bits)
            b.PropertyChanged += (_, _) => OnPropertyChanged(nameof(OctalText));
        var first = items[0].Entry;
        _initialOwner = items.All(i => i.Entry.Uid == first.Uid) ? users.UserName(first.Uid) : string.Empty;
        _initialGroup = items.All(i => i.Entry.Gid == first.Gid) ? users.GroupName(first.Gid) : string.Empty;
        _initialModified = items.All(i => i.Entry.Modified == first.Modified)
            ? first.Modified.ToLocalTime().ToString(TimeFormat, CultureInfo.InvariantCulture) : string.Empty;
        Owner = _initialOwner;
        Group = _initialGroup;
        Modified = _initialModified;
        HasDirectories = items.Any(i => i.Entry.Kind == FileKind.Directory);
        CanChangeMode = items.Any(i => i.Entry.Kind != FileKind.SymbolicLink);
        var known = flags?.Where(f => f != null).Select(f => f!.Value).ToList() ?? [];
        if (known.Count > 0)
        {
            FlagBits = [.. InodeFlags.Known.Where(f => f.Editable).Select(f =>
            {
                var set = known.Count(v => (v & f.Bit) != 0);
                return new PermissionBit(f.Bit, set == 0 ? false : set == known.Count ? true : null, $"{f.Letter}  {f.Title}");
            })];
            FlagsText = known.Count == 1 || known.All(v => v == known[0]) ? InodeFlags.Format(known[0]) : Loc.T("(mixed)");
        }
    }

    /// <summary>F05: editable inode flags (chattr); empty when the file system has none.</summary>
    public IReadOnlyList<PermissionBit> FlagBits { get; } = [];
    public bool HasFlags => FlagBits.Count > 0;
    /// <summary>lsattr-style view of every flag.</summary>
    public string FlagsText { get; } = string.Empty;

    public IReadOnlyList<(FileRef Ref, FileEntry Entry)> Items { get; }
    public IReadOnlyList<PermissionBit> Bits { get; }
    public bool HasDirectories { get; }
    public bool CanChangeMode { get; }

    public string Header => Items.Count == 1
        ? Items[0].Ref.DisplayPath
        : string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} items"), Items.Count);

    [ObservableProperty]
    public partial string Owner { get; set; }

    [ObservableProperty]
    public partial string Group { get; set; }

    [ObservableProperty]
    public partial string Modified { get; set; }

    [ObservableProperty]
    public partial bool Recursive { get; set; }

    /// <summary>A recursive permission change also applies to subdirectories.</summary>
    [ObservableProperty]
    public partial bool ModeOnDirectories { get; set; } = true;

    /// <summary>The mode in octal, or "?" positions where the items differ.</summary>
    public string OctalText
    {
        get
        {
            var sb = new StringBuilder();
            int[][] groups = [[9, 10, 11], [0, 1, 2], [3, 4, 5], [6, 7, 8]];
            foreach (var g in groups)
            {
                if (g.Any(i => Bits[i].Value is null))
                {
                    sb.Append('?');
                    continue;
                }
                var digit = 0;
                for (var k = 0; k < 3; k++)
                    if (Bits[g[k]].Value == true)
                        digit |= 4 >> k;
                sb.Append(digit.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }

    public string InfoText
    {
        get
        {
            var c = CultureInfo.CurrentCulture;
            if (Items.Count > 1)
            {
                var files = Items.Count(i => i.Entry.Kind != FileKind.Directory);
                return string.Format(c, Loc.T("{0:N0} files, {1:N0} directories · {2} (excluding directory contents)"),
                    files, Items.Count - files, PanelViewModel.FormatSize(Items.Where(i => i.Entry.Kind == FileKind.File).Sum(i => i.Entry.Size)));
            }
            var e = Items[0].Entry;
            var sb = new StringBuilder();
            sb.AppendLine(string.Format(c, Loc.T("Type: {0}"), KindText(e)));
            if (e.Kind == FileKind.File)
                sb.AppendLine(string.Format(c, Loc.T("Size: {0:N0} bytes ({1})"), e.Size, PanelViewModel.FormatSize(e.Size)));
            if (e.LinkTarget is { } t)
                sb.AppendLine(Loc.T("Link target: ") + Encoding.UTF8.GetString(t) + (e.IsBrokenLink ? Loc.T(" (broken)") : string.Empty));
            sb.AppendLine(string.Format(c, Loc.T("Modified: {0}  ·  Accessed: {1}  ·  Status changed: {2}"),
                Time(e.Modified), Time(e.Accessed), Time(e.Changed)));
            sb.Append(string.Format(c, Loc.T("Inode: {0}  ·  Device: {1}  ·  Link count: {2}"),
                e.Identity?.Inode, e.Identity?.Device, e.LinkCount));
            if (!Items[0].Ref.Name.IsValidUtf8)
                sb.Append(Loc.T("\nThe name is not valid UTF-8; the displayed name is an approximation."));
            return sb.ToString();
        }
    }

    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString(TimeFormat, CultureInfo.CurrentCulture);

    private static string KindText(FileEntry e) => e.Kind switch
    {
        FileKind.File => Loc.T("file"),
        FileKind.Directory => Loc.T("directory"),
        FileKind.SymbolicLink => Loc.T("symbolic link"),
        FileKind.BlockDevice => Loc.T("block device"),
        FileKind.CharacterDevice => Loc.T("character device"),
        FileKind.Fifo => Loc.T("FIFO (named pipe)"),
        FileKind.Socket => Loc.T("socket"),
        _ => Loc.T("unknown"),
    };

    /// <summary>The requested change; null with an error message when an input is invalid, or with no message when nothing changed.</summary>
    public AttributeChange? BuildChange(out string? error)
    {
        error = null;
        uint set = 0, clear = 0;
        foreach (var b in Bits)
        {
            if (b.Value == b.Initial || b.Value is null)
                continue;
            if (b.Value == true)
                set |= b.Mask;
            else
                clear |= b.Mask;
        }
        uint? uid = null, gid = null;
        if (Owner.Trim() != _initialOwner && Owner.Trim().Length > 0)
        {
            uid = _users.FindUser(Owner);
            if (uid is null)
            {
                error = Loc.F("Unknown user: {0}", Owner);
                return null;
            }
        }
        if (Group.Trim() != _initialGroup && Group.Trim().Length > 0)
        {
            gid = _users.FindGroup(Group);
            if (gid is null)
            {
                error = Loc.F("Unknown group: {0}", Group);
                return null;
            }
        }
        DateTimeOffset? modified = null;
        if (Modified.Trim() != _initialModified && Modified.Trim().Length > 0)
        {
            if (!DateTime.TryParseExact(Modified.Trim(), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t))
            {
                error = Loc.F("Invalid time (format: {0}): {1}", TimeFormat, Modified);
                return null;
            }
            modified = new DateTimeOffset(t);
        }
        uint flagsSet = 0, flagsClear = 0;
        foreach (var b in FlagBits)
        {
            if (b.Value == b.Initial || b.Value is null)
                continue;
            if (b.Value == true)
                flagsSet |= b.Mask;
            else
                flagsClear |= b.Mask;
        }
        if (set == 0 && clear == 0 && flagsSet == 0 && flagsClear == 0 && uid is null && gid is null && modified is null && !Recursive)
            return null;
        return new AttributeChange
        {
            ModeSet = set,
            ModeClear = clear,
            Uid = uid,
            Gid = gid,
            Modified = modified,
            Recursive = Recursive && HasDirectories,
            ModeOnDirectories = ModeOnDirectories,
            FlagsSet = flagsSet,
            FlagsClear = flagsClear,
        };
    }
}
