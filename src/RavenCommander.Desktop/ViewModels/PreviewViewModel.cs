using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Desktop.ViewModels;

public enum PreviewMode
{
    /// <summary>MC-style information about the cursor item and its volume.</summary>
    Info,
    /// <summary>The beginning of the cursor file as text or hex (TC Ctrl+Q).</summary>
    QuickView,
}

/// <summary>
/// P04: shown instead of a file list on the passive side; follows the cursor of the active panel.
/// Updates are computed in the background and the newest one wins.
/// </summary>
[Requirement("P04")]
public sealed partial class PreviewViewModel(PreviewMode mode, ProviderRegistry providers, FileOperations operations,
    Action<Action> post, Func<UserDirectory> users) : ObservableObject, IDisposable
{
    public const int TextLimit = 64 * 1024;
    public const int HexLimit = 4 * 1024;
    private CancellationTokenSource? _cts;

    public PreviewMode Mode { get; } = mode;

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Text { get; private set; } = string.Empty;

    /// <summary>Raised on the UI thread after <see cref="Text"/> was set for an item (used by tests).</summary>
    public event Action? Updated;

    public string Caption => Mode == PreviewMode.Info ? Loc.T("Information") : Loc.T("Quick view");

    /// <summary>Extra fields of content plugins for a local file (WDX).</summary>
    public Func<string, Task<IReadOnlyList<(string Field, string Value)>>>? PluginFields { get; init; }

    public void Show(Location directory, PanelItem? item)
    {
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _cts, cts)?.Cancel();
        var ct = cts.Token;
        // a row of a result list stands for a file elsewhere
        if (item is { IsParentLink: false, Entry.Origin: { } origin })
            directory = origin.Parent;
        _ = Task.Run(async () =>
        {
            string title, text;
            try
            {
                (title, text) = item is null || item.IsParentLink
                    ? (directory.DisplayPath, Mode == PreviewMode.Info ? await DirectoryInfoAsync(directory, ct).ConfigureAwait(false) : string.Empty)
                    : Mode == PreviewMode.Info
                        ? (item.Name.Display, await InfoAsync(directory, item, ct).ConfigureAwait(false))
                        : (item.Name.Display, await QuickViewAsync(directory, item, ct).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (FileSystemException ex)
            {
                (title, text) = (item?.Name.Display ?? directory.DisplayPath, ex.Message);
            }
            post(() =>
            {
                if (ct.IsCancellationRequested)
                    return;
                Title = title;
                Text = text;
                Updated?.Invoke();
            });
        }, CancellationToken.None);
    }

    private async Task<string> QuickViewAsync(Location directory, PanelItem item, CancellationToken ct)
    {
        var c = CultureInfo.CurrentCulture;
        if (item.IsDirectoryLike)
        {
            var size = await operations.MeasureAsync(item.RefIn(directory).AsLocation(), ct).ConfigureAwait(false);
            return string.Format(c, Loc.T("Directory\n\n{0:N0} files, {1:N0} subdirectories\n{2:N0} bytes ({3})"),
                size.Files, size.Directories, size.Bytes, PanelViewModel.FormatSize(size.Bytes));
        }
        if (item.Entry.Kind != FileKind.File)
            return Loc.T("Not a regular file; its contents cannot be displayed.");
        var buffer = new byte[TextLimit];
        var read = 0;
        var real = item.RefIn(directory);
        var stream = await providers.Get(real.Parent).OpenReadAsync(real.Parent, real.Name, ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            int n;
            while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false)) > 0)
                read += n;
        }
        return Render(buffer.AsSpan(0, read), item.Entry.Size);
    }

    /// <summary>Text when the data has no NUL bytes in its first 8 KiB, otherwise a hex dump of the beginning.</summary>
    internal static string Render(ReadOnlySpan<byte> data, long totalSize)
    {
        var c = CultureInfo.CurrentCulture;
        var binary = data[..Math.Min(data.Length, 8192)].Contains((byte)0);
        var sb = new StringBuilder();
        if (binary)
        {
            var shown = data[..Math.Min(data.Length, HexLimit)];
            for (var offset = 0; offset < shown.Length; offset += 16)
            {
                var row = shown.Slice(offset, Math.Min(16, shown.Length - offset));
                sb.Append(offset.ToString("X8", CultureInfo.InvariantCulture)).Append("  ");
                for (var i = 0; i < 16; i++)
                {
                    sb.Append(i < row.Length ? row[i].ToString("X2", CultureInfo.InvariantCulture) : "  ");
                    sb.Append(i == 7 ? "  " : " ");
                }
                sb.Append(' ');
                foreach (var b in row)
                    sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
                sb.Append('\n');
            }
            if (totalSize > shown.Length)
                sb.Append(string.Format(c, Loc.T("… binary file, first {0:N0} of {1:N0} bytes"), shown.Length, totalSize));
            return sb.ToString();
        }
        sb.Append(Encoding.UTF8.GetString(data));
        if (totalSize > data.Length)
            sb.Append(string.Format(c, Loc.T("\n… (first {0} of {1})"), PanelViewModel.FormatSize(data.Length), PanelViewModel.FormatSize(totalSize)));
        return sb.ToString();
    }

    private async Task<string> InfoAsync(Location directory, PanelItem item, CancellationToken ct)
    {
        var c = CultureInfo.CurrentCulture;
        var e = item.Entry;
        var u = users();
        var sb = new StringBuilder();
        var real = item.RefIn(directory);
        sb.AppendLine(Loc.T("Name: ") + real.Name.Display);
        sb.AppendLine(Loc.T("Location: ") + directory.DisplayPath);
        sb.AppendLine(Loc.T("Type: ") + KindText(e));
        if (e.Kind == FileKind.File)
            sb.AppendLine(string.Format(c, Loc.T("Size: {0:N0} bytes ({1})"), e.Size, PanelViewModel.FormatSize(e.Size)));
        if (e.LinkTarget is { } t)
            sb.AppendLine(Loc.T("Link target: ") + Encoding.UTF8.GetString(t) + (e.IsBrokenLink ? Loc.T(" (broken)") : string.Empty));
        sb.AppendLine(string.Format(c, Loc.T("Permissions: {0} ({1})"), ModeString(e), Convert.ToString(e.Mode & 0xFFF, 8).PadLeft(4, '0')));
        sb.AppendLine(string.Format(c, Loc.T("Owner: {0} / {1}"), u.UserName(e.Uid), u.GroupName(e.Gid)));
        sb.AppendLine(string.Format(c, Loc.T("Links: {0}  ·  Inode: {1}  ·  Device: {2}"), e.LinkCount, e.Identity?.Inode, e.Identity?.Device));
        sb.AppendLine(Loc.T("Modified: ") + Time(e.Modified));
        sb.AppendLine(Loc.T("Accessed: ") + Time(e.Accessed));
        sb.AppendLine(Loc.T("Status changed: ") + Time(e.Changed));
        if (directory.Provider == ProviderId.Local && e.Kind is FileKind.File or FileKind.Directory
            && InodeFlags.TryGet(real.Parent, real.Name) is { } flags)
            sb.AppendLine(Loc.T("Attributes: ") + InodeFlags.Format(flags));
        if (PluginFields != null && real.Parent.Provider == ProviderId.Local && e.Kind == FileKind.File)
            foreach (var (field, value) in await PluginFields(real.DisplayPath).ConfigureAwait(false))
                sb.AppendLine($"{field}: {value}");
        sb.Append(await DirectoryInfoAsync(directory, ct).ConfigureAwait(false));
        return sb.ToString();
    }

    private async Task<string> DirectoryInfoAsync(Location directory, CancellationToken ct)
    {
        var c = CultureInfo.CurrentCulture;
        var sb = new StringBuilder();
        sb.AppendLine();
        if (directory.Provider == ProviderId.Local)
        {
            var mount = MountTable.Read()
                .Where(m => directory.IsSameOrDescendantOf(Location.LocalFromPath(m.MountPoint)))
                .MaxBy(m => m.MountPoint.Length);
            if (mount != null)
                sb.AppendLine(string.Format(c, Loc.T("Volume: {0} ({1}, {2})"), mount.MountPoint, mount.FileSystemType, mount.Source));
        }
        if (await providers.Get(directory).GetSpaceAsync(directory, ct).ConfigureAwait(false) is { } space)
            sb.AppendLine(string.Format(c, Loc.T("Free space: {0} / {1} ({2:P0} free)"), PanelViewModel.FormatSize(space.Available),
                PanelViewModel.FormatSize(space.Total), space.Total > 0 ? (double)space.Available / space.Total : 0));
        return sb.ToString();
    }

    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>ls-style mode string, e.g. "drwxr-xr-x".</summary>
    internal static string ModeString(FileEntry e)
    {
        var type = e.Kind switch
        {
            FileKind.Directory => 'd',
            FileKind.SymbolicLink => 'l',
            FileKind.BlockDevice => 'b',
            FileKind.CharacterDevice => 'c',
            FileKind.Fifo => 'p',
            FileKind.Socket => 's',
            _ => '-',
        };
        var m = e.Mode;
        var chars = new char[10];
        chars[0] = type;
        const string rwx = "rwx";
        for (var i = 0; i < 9; i++)
            chars[1 + i] = (m & (0x100u >> i)) != 0 ? rwx[i % 3] : '-';
        static char Special(char current, bool special, char withX, char withoutX) =>
            special ? (current == 'x' ? withX : withoutX) : current;
        chars[3] = Special(chars[3], (m & 0x800) != 0, 's', 'S');
        chars[6] = Special(chars[6], (m & 0x400) != 0, 's', 'S');
        chars[9] = Special(chars[9], (m & 0x200) != 0, 't', 'T');
        return new string(chars);
    }

    private static string KindText(FileEntry e) => e.Kind switch
    {
        FileKind.File => Loc.T("file"),
        FileKind.Directory => Loc.T("directory"),
        FileKind.SymbolicLink => Loc.T("symbolic link"),
        FileKind.BlockDevice => Loc.T("block device"),
        FileKind.CharacterDevice => Loc.T("character device"),
        FileKind.Fifo => "FIFO",
        FileKind.Socket => Loc.T("socket"),
        _ => Loc.T("unknown"),
    };

    public void Dispose() => Interlocked.Exchange(ref _cts, null)?.Cancel();
}
