using System.Text;
using Avalonia.Input;
using Avalonia.Input.Platform;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Tools;

namespace RavenCommander.Desktop.Services;

/// <summary>
/// F09: file lists on the system clipboard in the formats file managers exchange: text/uri-list and
/// x-special/gnome-copied-files (copy or cut), plus the paths as plain text.
/// </summary>
public sealed class AvaloniaClipboardService(Func<IClipboard?> clipboard) : IClipboardService
{
    public static readonly DataFormat<byte[]> UriList = DataFormat.CreateBytesPlatformFormat("text/uri-list");
    public static readonly DataFormat<byte[]> GnomeFiles = DataFormat.CreateBytesPlatformFormat("x-special/gnome-copied-files");

    public async Task SetFilesAsync(IReadOnlyList<Location> files, bool cut)
    {
        if (clipboard() is not { } board)
            return;
        var item = new DataTransferItem();
        item.Set(UriList, Encoding.UTF8.GetBytes(FileClipboard.UriList(files)));
        item.Set(GnomeFiles, Encoding.UTF8.GetBytes(FileClipboard.GnomeCopiedFiles(files, cut)));
        item.SetText(string.Join('\n', files.Select(f => f.DisplayPath)));
        var data = new DataTransfer();
        data.Add(item);
        await board.SetDataAsync(data);
    }

    public async Task<(IReadOnlyList<Location> Files, bool Cut)> GetFilesAsync()
    {
        if (clipboard() is not { } board)
            return ([], false);
        if (await board.TryGetValueAsync(GnomeFiles) is { Length: > 0 } gnome)
            return FileClipboard.Parse(Encoding.UTF8.GetString(gnome));
        if (await board.TryGetValueAsync(UriList) is { Length: > 0 } uris)
            return FileClipboard.Parse(Encoding.UTF8.GetString(uris));
        if (await board.TryGetFilesAsync() is { Length: > 0 } items)
            return ([.. items.Select(i => i.Path.IsFile ? Location.LocalFromPath(i.Path.LocalPath) : null).OfType<Location>()], false);
        return ([], false);
    }

    public async Task SetTextAsync(string text)
    {
        if (clipboard() is { } board)
            await board.SetTextAsync(text);
    }

    public async Task<string?> GetTextAsync() => clipboard() is { } board ? await board.TryGetTextAsync() : null;
}
