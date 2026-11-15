using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Viewer;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>
/// V05: hex editing. The file is paged like in the viewer; changed bytes are kept aside and written in
/// place only after confirmation (the file keeps its inode and size). Remote and archive files are edited
/// through a local copy that is written back after the original was checked to be unchanged.
/// </summary>
[Requirement("V05")]
public sealed partial class HexEditorViewModel : ObservableObject, IDisposable
{
    public const int Width = 16;
    private readonly ProviderRegistry _providers;
    private readonly SortedDictionary<long, byte> _changes = [];
    private WindowedFileReader? _reader;
    private string? _localPath;
    private FileEntry? _originalStat;
    private bool _nibbleLow;

    public HexEditorViewModel(ProviderRegistry providers, FileRef file)
    {
        _providers = providers;
        File = file;
    }

    public FileRef File { get; }
    public bool IsRemote => File.Parent.Provider != ProviderId.Local;
    public long Length => _reader?.Length ?? 0;
    public int PageRows { get; set; } = 24;
    public IReadOnlyDictionary<long, byte> Changes => _changes;

    [ObservableProperty] public partial long Top { get; private set; }
    [ObservableProperty] public partial long Cursor { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<string> Lines { get; private set; } = [];
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;

    public string Title => File.Name.Display + (_changes.Count > 0 ? " ●" : string.Empty) + Loc.T(" (hex edit)");

    /// <summary>Asks before writing. Set by the window.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    public async Task OpenAsync(CancellationToken ct = default)
    {
        var provider = _providers.Get(File.Parent);
        _originalStat = await provider.StatAsync(File.Parent, File.Name, ct);
        if (IsRemote)
        {
            _localPath = Path.Combine(Path.GetTempPath(), $"rc-hex-{Guid.NewGuid():N}-{File.Name.Display}");
            var input = await provider.OpenReadAsync(File.Parent, File.Name, ct);
            await using (input)
            await using (var output = new FileStream(_localPath, FileMode.CreateNew))
                await input.CopyToAsync(output, ct);
        }
        else
        {
            _localPath = File.DisplayPath;
        }
        _reader = new WindowedFileReader(new FileStream(_localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        Refresh();
    }

    public byte ByteAt(long offset) => _changes.TryGetValue(offset, out var b) ? b : _reader!.ReadByte(offset);

    public void Refresh()
    {
        if (_reader is null)
            return;
        var lines = new List<string>(PageRows);
        for (var r = 0; r < PageRows; r++)
        {
            var offset = Top + r * Width;
            if (offset >= Length)
                break;
            var sb = new StringBuilder();
            sb.Append(offset.ToString("X10", CultureInfo.InvariantCulture)).Append("  ");
            var text = new StringBuilder();
            for (var i = 0; i < Width; i++)
            {
                var o = offset + i;
                if (o < Length)
                {
                    var b = ByteAt(o);
                    var mark = o == Cursor ? '[' : _changes.ContainsKey(o) ? '*' : ' ';
                    sb.Append(mark).Append(b.ToString("X2", CultureInfo.InvariantCulture));
                    text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
                }
                else
                {
                    sb.Append("   ");
                }
                if (i == 7)
                    sb.Append(' ');
            }
            lines.Add(sb.Append("  ").Append(text).ToString());
        }
        Lines = lines;
        StatusText = string.Format(CultureInfo.CurrentCulture, Loc.T("0x{0:X} / 0x{1:X} · {2:N0} modified bytes{3}"), Cursor, Length, _changes.Count,
            IsRemote ? Loc.T(" · remote file: editing a local copy") : string.Empty);
        OnPropertyChanged(nameof(Title));
    }

    public void Move(long delta)
    {
        Cursor = Math.Clamp(Cursor + delta, 0, Math.Max(0, Length - 1));
        _nibbleLow = false;
        if (Cursor < Top)
            Top = Cursor - Cursor % Width;
        else if (Cursor >= Top + PageRows * Width)
            Top = Cursor - Cursor % Width - (PageRows - 1) * Width;
        Refresh();
    }

    /// <summary>A hex digit typed at the cursor: high nibble first, then the low one (and the cursor moves on).</summary>
    public bool TypeHex(char digit)
    {
        if (_reader is null || Length == 0 || !Uri.IsHexDigit(digit))
            return false;
        var value = Convert.ToInt32(digit.ToString(), 16);
        var current = ByteAt(Cursor);
        var next = _nibbleLow ? (byte)((current & 0xF0) | value) : (byte)((value << 4) | (current & 0x0F));
        SetByte(Cursor, next);
        if (_nibbleLow)
            Move(1);
        else
        {
            _nibbleLow = true;
            Refresh();
        }
        return true;
    }

    public void SetByte(long offset, byte value)
    {
        if (_reader!.ReadByte(offset) == value)
            _changes.Remove(offset);
        else
            _changes[offset] = value;
    }

    public void Undo()
    {
        _changes.Clear();
        Refresh();
    }

    /// <summary>Writes the changed bytes in place (after confirmation); a remote original is checked first and uploaded.</summary>
    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        if (_changes.Count == 0 || _reader is null || _localPath is null)
            return false;
        if (!await Confirm(Loc.T("Hex save"), string.Format(CultureInfo.CurrentCulture,
                Loc.T("Overwriting {0:N0} bytes in the file ({1}). This cannot be undone. Continue?"), _changes.Count, File.DisplayPath)))
            return false;
        var provider = _providers.Get(File.Parent);
        var now = await provider.StatAsync(File.Parent, File.Name, ct);
        if (_originalStat is { } before && (now.Size != before.Size || now.Modified != before.Modified)
            && !await Confirm(Loc.T("External change"), Loc.F("“{0}” has changed since you opened it. Overwrite the modified bytes anyway?", File.Name.Display)))
            return false;
        await using (var stream = new FileStream(_localPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            foreach (var (offset, value) in _changes)
            {
                stream.Position = offset;
                stream.WriteByte(value);
            }
            stream.Flush(flushToDisk: true);
        }
        if (IsRemote)
        {
            var session = await provider.BeginWriteAsync(File.Parent, File.Name, new WriteOptions { Overwrite = true, Mode = now.Mode }, ct);
            await using (session)
            {
                await using (var data = System.IO.File.OpenRead(_localPath))
                    await data.CopyToAsync(session.Stream, ct);
                await session.CommitAsync(ct);
            }
            if (provider is IBatchingProvider batching)
                await batching.FlushAsync(File.Parent, ct); // an archive is rewritten now
        }
        _originalStat = await provider.StatAsync(File.Parent, File.Name, ct);
        _changes.Clear();
        _reader.Dispose();
        _reader = new WindowedFileReader(new FileStream(_localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        Refresh();
        return true;
    }

    public void Dispose()
    {
        _reader?.Dispose();
        if (IsRemote && _localPath != null)
        {
            try
            {
                System.IO.File.Delete(_localPath);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>
/// V05: a remote (or archived) file edited with an external program through a local copy. When the copy
/// changes, the user is asked; the original is written back only when it did not change meanwhile.
/// </summary>
[Requirement("V05")]
public sealed class RemoteEditSession(ProviderRegistry providers, FileRef origin) : IDisposable
{
    public FileRef Origin { get; } = origin;
    public string LocalPath { get; private set; } = string.Empty;
    private FileEntry? _originStat;
    private DateTime _localWritten;

    public async Task<string> DownloadAsync(CancellationToken ct = default)
    {
        var provider = providers.Get(Origin.Parent);
        _originStat = await provider.StatAsync(Origin.Parent, Origin.Name, ct);
        var dir = Path.Combine(Path.GetTempPath(), $"rc-edit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        LocalPath = Path.Combine(dir, Origin.Name.Display);
        var input = await provider.OpenReadAsync(Origin.Parent, Origin.Name, ct);
        await using (input)
        await using (var output = new FileStream(LocalPath, FileMode.CreateNew))
            await input.CopyToAsync(output, ct);
        _localWritten = File.GetLastWriteTimeUtc(LocalPath);
        return LocalPath;
    }

    /// <summary>True once when the local copy was saved since the last check.</summary>
    public bool LocalChanged()
    {
        var now = File.GetLastWriteTimeUtc(LocalPath);
        if (now == _localWritten)
            return false;
        _localWritten = now;
        return true;
    }

    /// <summary>Whether the original is still as it was downloaded (a changed one must not be overwritten silently).</summary>
    public async Task<bool> OriginUnchangedAsync(CancellationToken ct = default)
    {
        var now = await providers.Get(Origin.Parent).StatAsync(Origin.Parent, Origin.Name, ct);
        return _originStat is { } before && now.Size == before.Size && now.Modified == before.Modified;
    }

    public async Task UploadAsync(CancellationToken ct = default)
    {
        var provider = providers.Get(Origin.Parent);
        var session = await provider.BeginWriteAsync(Origin.Parent, Origin.Name, new WriteOptions { Overwrite = true, Mode = _originStat?.Mode }, ct);
        await using (session)
        {
            await using (var data = File.OpenRead(LocalPath))
                await data.CopyToAsync(session.Stream, ct);
            await session.CommitAsync(ct);
        }
        await IBatchingFlush(provider, ct);
        _originStat = await provider.StatAsync(Origin.Parent, Origin.Name, ct);
    }

    /// <summary>Archives collect writes: apply them.</summary>
    private Task IBatchingFlush(IFileSystemProvider provider, CancellationToken ct) =>
        provider is IBatchingProvider batching ? batching.FlushAsync(Origin.Parent, ct) : Task.CompletedTask;

    public void Dispose()
    {
        try
        {
            if (LocalPath.Length > 0)
                Directory.Delete(Path.GetDirectoryName(LocalPath)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
