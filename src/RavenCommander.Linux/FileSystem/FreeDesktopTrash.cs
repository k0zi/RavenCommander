using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Linux.FileSystem;

/// <summary>An item in the trash: its name under files/, its original path and deletion time.</summary>
public sealed record TrashItem(FileName Name, Location OriginalLocation, DateTime? DeletedAt);

/// <summary>
/// The home trash of the FreeDesktop.org Trash specification ($XDG_DATA_HOME/Trash). An item is
/// moved by rename into files/, after its info/NAME.trashinfo was created exclusively (that
/// reserves the name). Items on another volume are refused with <see cref="FileSystemError.CrossDevice"/>:
/// moving them would mean copying, and the operation layer asks the user instead.
/// </summary>
[Requirement("F04")]
public sealed class FreeDesktopTrash : ITrash
{
    private const string InfoSuffix = ".trashinfo";
    private readonly LocalFileSystemProvider _fs;

    public FreeDesktopTrash(LocalFileSystemProvider fs, string? trashDirectory = null)
    {
        _fs = fs;
        TrashDirectory = Location.LocalFromPath(trashDirectory ?? DefaultHomeTrash());
    }

    public Location TrashDirectory { get; }
    public Location FilesDirectory => TrashDirectory.Child(FileName.FromString("files"));
    public Location InfoDirectory => TrashDirectory.Child(FileName.FromString("info"));

    public static string DefaultHomeTrash()
    {
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data) || !Path.IsPathRooted(data))
            data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(data, "Trash");
    }

    public async Task TrashAsync(FileRef item, CancellationToken cancellationToken)
    {
        if (item.Parent.Provider != ProviderId.Local)
            throw new FileSystemException(FileSystemError.NotSupported, Loc.F("Only local files can be moved to the trash: {0}", item.DisplayPath));
        if (TrashDirectory.IsSameOrDescendantOf(item.AsLocation()) || item.Parent.IsSameOrDescendantOf(TrashDirectory))
            throw new FileSystemException(FileSystemError.NotSupported, Loc.F("The trash and its contents cannot be moved to the trash: {0}", item.DisplayPath));

        await EnsureDirectoriesAsync(cancellationToken).ConfigureAwait(false);
        var entry = await _fs.StatAsync(item.Parent, item.Name, cancellationToken).ConfigureAwait(false);
        var files = await _fs.StatAsync(TrashDirectory, FileName.FromString("files"), cancellationToken).ConfigureAwait(false);
        if (entry.Identity?.Device != files.Identity?.Device)
            throw new FileSystemException(FileSystemError.CrossDevice, Loc.F("The trash is on a different volume, this item cannot be moved into it: {0}", item.DisplayPath), 18);

        var info = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"[Trash Info]\nPath={Escape(item.AsLocation().ToPathBytes())}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n"));
        for (var n = 1; ; n++)
        {
            var name = n == 1 ? item.Name : WithSuffix(item.Name, n);
            var infoName = FileName.FromBytes([.. name.Bytes, .. InfoSuffix.Select(c => (byte)c)]);
            try
            {
                await WriteNewAsync(InfoDirectory, infoName, info, cancellationToken).ConfigureAwait(false);
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.AlreadyExists)
            {
                continue;
            }
            try
            {
                await _fs.RenameAsync(item.Parent, item.Name, FilesDirectory, name, overwrite: false, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                await DeleteQuietlyAsync(InfoDirectory, infoName).ConfigureAwait(false);
                if (ex is FileSystemException { Error: FileSystemError.AlreadyExists })
                    continue; // a stray file without info uses this name
                throw;
            }
        }
    }

    public async Task<IReadOnlyList<TrashItem>> ListAsync(CancellationToken cancellationToken)
    {
        var result = new List<TrashItem>();
        List<FileEntry> infos = [];
        try
        {
            await foreach (var batch in _fs.ListAsync(InfoDirectory, cancellationToken).ConfigureAwait(false))
                infos.AddRange(batch);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
        {
            return result;
        }
        foreach (var info in infos)
        {
            if (!info.Name.Bytes.EndsWith(InfoSuffix.Select(c => (byte)c).ToArray()) || info.Name.Length == InfoSuffix.Length)
                continue;
            var name = FileName.FromBytes(info.Name.Bytes[..^InfoSuffix.Length]);
            if (await ReadInfoAsync(info.Name, cancellationToken).ConfigureAwait(false) is { } parsed)
                result.Add(new TrashItem(name, parsed.Location, parsed.DeletedAt));
        }
        return result;
    }

    /// <summary>Moves the item back to its original place; fails with AlreadyExists when the place is taken.</summary>
    public async Task RestoreAsync(TrashItem item, CancellationToken cancellationToken)
    {
        var original = item.OriginalLocation;
        if (original.Parent is not { } parent || original.Name is not { } name)
            throw new FileSystemException(FileSystemError.InvalidArgument, Loc.T("Invalid original location."));
        await _fs.RenameAsync(FilesDirectory, item.Name, parent, name, overwrite: false, cancellationToken).ConfigureAwait(false);
        await DeleteQuietlyAsync(InfoDirectory, InfoName(item.Name)).ConfigureAwait(false);
    }

    /// <summary>Deletes one item from the trash for good.</summary>
    public async Task DeleteAsync(TrashItem item, CancellationToken cancellationToken)
    {
        await DeleteTreeAsync(FilesDirectory, item.Name, cancellationToken).ConfigureAwait(false);
        await DeleteQuietlyAsync(InfoDirectory, InfoName(item.Name)).ConfigureAwait(false);
    }

    public async Task EmptyAsync(CancellationToken cancellationToken)
    {
        foreach (var item in await ListAsync(cancellationToken).ConfigureAwait(false))
            await DeleteAsync(item, cancellationToken).ConfigureAwait(false);
    }

    private static FileName InfoName(FileName name) => FileName.FromBytes([.. name.Bytes, .. InfoSuffix.Select(c => (byte)c)]);

    private async Task<(Location Location, DateTime? DeletedAt)?> ReadInfoAsync(FileName infoName, CancellationToken cancellationToken)
    {
        string text;
        try
        {
            var stream = await _fs.OpenReadAsync(InfoDirectory, infoName, cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (FileSystemException)
        {
            return null;
        }
        byte[]? path = null;
        DateTime? deleted = null;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("Path=", StringComparison.Ordinal))
                path = Unescape(line[5..].Trim());
            else if (line.StartsWith("DeletionDate=", StringComparison.Ordinal)
                     && DateTime.TryParseExact(line[13..].Trim(), "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
                deleted = d;
        }
        if (path is null || path.Length == 0 || path[0] != (byte)'/')
            return null; // relative paths belong to per-volume trash directories, not supported here
        return (Location.LocalFromPathBytes(path), deleted);
    }

    private async Task EnsureDirectoriesAsync(CancellationToken cancellationToken)
    {
        var current = Location.LocalFromPath("/");
        foreach (var segment in FilesDirectory.Segments)
        {
            await MkdirIfMissingAsync(current, segment, cancellationToken).ConfigureAwait(false);
            current = current.Child(segment);
        }
        await MkdirIfMissingAsync(TrashDirectory, FileName.FromString("info"), cancellationToken).ConfigureAwait(false);
    }

    private async Task MkdirIfMissingAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        try
        {
            await _fs.MkdirAsync(parent, name, cancellationToken).ConfigureAwait(false);
            if (parent.IsSameOrDescendantOf(TrashDirectory) || parent.Child(name) == TrashDirectory)
                await _fs.SetMetadataAsync(parent, name, new MetadataChange { Mode = 0x1C0 /* 0700 */ }, cancellationToken).ConfigureAwait(false);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.AlreadyExists)
        {
        }
    }

    private async Task WriteNewAsync(Location parent, FileName name, byte[] content, CancellationToken cancellationToken)
    {
        var session = await _fs.BeginWriteAsync(parent, name, new WriteOptions { Mode = 0x180 /* 0600 */ }, cancellationToken).ConfigureAwait(false);
        await using (session.ConfigureAwait(false))
        {
            await session.Stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DeleteTreeAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        var entry = await _fs.StatAsync(parent, name, cancellationToken).ConfigureAwait(false);
        if (entry.Kind == FileKind.Directory)
        {
            var dir = parent.Child(name);
            var children = new List<FileEntry>();
            await foreach (var batch in _fs.ListAsync(dir, cancellationToken).ConfigureAwait(false))
                children.AddRange(batch);
            foreach (var child in children)
                await DeleteTreeAsync(dir, child.Name, cancellationToken).ConfigureAwait(false);
        }
        await _fs.DeleteAsync(parent, name, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteQuietlyAsync(Location parent, FileName name)
    {
        try
        {
            await _fs.DeleteAsync(parent, name, CancellationToken.None).ConfigureAwait(false);
        }
        catch (FileSystemException)
        {
        }
    }

    private static FileName WithSuffix(FileName name, int n)
    {
        var bytes = name.Bytes;
        var dot = bytes.LastIndexOf((byte)'.');
        if (dot <= 0)
            dot = bytes.Length;
        var suffix = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $".{n}"));
        return FileName.FromBytes([.. bytes[..dot], .. suffix, .. bytes[dot..]]);
    }

    /// <summary>Percent-encodes a path as the spec requires (RFC 2396 escaping of the raw bytes).</summary>
    internal static string Escape(ReadOnlySpan<byte> path)
    {
        var sb = new StringBuilder(path.Length);
        foreach (var b in path)
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '~' or '!' or '*' or '\'' or '(' or ')'))
                sb.Append(c);
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    internal static byte[] Unescape(string text)
    {
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 2 < text.Length
                && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(text[i].ToString()));
            }
        }
        return [.. bytes];
    }
}
