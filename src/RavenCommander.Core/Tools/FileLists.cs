using System.Globalization;
using System.Text;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Text;

namespace RavenCommander.Core.Tools;

/// <summary>
/// F09: file comments in a directory's descript.ion (TC/4DOS format: "name comment", names with spaces
/// in double quotes). Unknown lines are kept when the file is written back.
/// </summary>
[Requirement("F09")]
public sealed class Descriptions
{
    public const string FileName = "descript.ion";
    private readonly List<(string? Name, string Line)> _lines = [];

    public static Descriptions Parse(ReadOnlySpan<byte> data)
    {
        var result = new Descriptions();
        var (text, _) = TextDocument.Decode(data);
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0)
                continue;
            result._lines.Add((NameOf(line), line));
        }
        return result;
    }

    private static string? NameOf(string line)
    {
        if (line.StartsWith('"'))
        {
            var end = line.IndexOf('"', 1);
            return end > 1 ? line[1..end] : null;
        }
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        return space > 0 ? line[..space] : null;
    }

    private static string CommentOf(string line)
    {
        var start = line.StartsWith('"') ? line.IndexOf('"', 1) + 1 : line.IndexOf(' ', StringComparison.Ordinal);
        return start > 0 && start < line.Length ? line[start..].TrimStart() : string.Empty;
    }

    public string? Get(string name) =>
        _lines.Where(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)).Select(l => CommentOf(l.Line)).FirstOrDefault();

    /// <summary>Sets (or with an empty comment removes) the comment of a name.</summary>
    public void Set(string name, string? comment)
    {
        _lines.RemoveAll(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(comment))
        {
            var quoted = name.Contains(' ', StringComparison.Ordinal) ? $"\"{name}\"" : name;
            _lines.Add((name, quoted + " " + comment.Replace('\n', ' ').Trim()));
        }
    }

    /// <summary>A renamed or copied file keeps its comment (TC does this for operations in the same directory).</summary>
    public void Rename(string from, string to)
    {
        if (Get(from) is { } c)
        {
            Set(from, null);
            Set(to, c);
        }
    }

    public bool IsEmpty => _lines.Count == 0;

    public byte[] ToBytes() => Encoding.UTF8.GetBytes(string.Concat(_lines.Select(l => l.Line + "\r\n")));
}

public enum ListFormat
{
    Names,
    FullPaths,
    /// <summary>Tab separated: path, size, modification time (ISO), permissions.</summary>
    Details,
}

/// <summary>F09: file references as clipboard data and as exported lists.</summary>
[Requirement("F09")]
public static class FileClipboard
{
    /// <summary>A local path as a file:// URI; bytes outside the unreserved set are percent-encoded (so non-UTF-8 names survive).</summary>
    public static string ToUri(Location location)
    {
        var sb = new StringBuilder("file://");
        foreach (var b in location.ToPathBytes())
        {
            if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
                || b is (byte)'/' or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~')
                sb.Append((char)b);
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>The location of a file:// URI (percent-decoded to raw bytes); null for other schemes.</summary>
    public static Location? FromUri(string uri)
    {
        uri = uri.Trim();
        if (!uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = uri[7..];
        if (!rest.StartsWith('/'))
        {
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0 || rest[..slash] is not ("" or "localhost"))
                return null; // another host
            rest = rest[slash..];
        }
        var bytes = new List<byte>();
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] == '%' && i + 2 < rest.Length
                && byte.TryParse(rest.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(rest[i].ToString()));
            }
        }
        return Location.LocalFromPathBytes([.. bytes]);
    }

    /// <summary>text/uri-list: one URI per line, CRLF separated.</summary>
    public static string UriList(IEnumerable<Location> files) => string.Concat(files.Select(f => ToUri(f) + "\r\n"));

    /// <summary>x-special/gnome-copied-files (also read by KDE, Nautilus, Thunar): "copy" or "cut", then URIs.</summary>
    public static string GnomeCopiedFiles(IEnumerable<Location> files, bool cut) =>
        (cut ? "cut" : "copy") + string.Concat(files.Select(f => "\n" + ToUri(f)));

    /// <summary>Reads either format (comments and other schemes are skipped); <c>Cut</c> only from the GNOME format.</summary>
    public static (IReadOnlyList<Location> Files, bool Cut) Parse(string text)
    {
        var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var cut = lines.Length > 0 && lines[0] == "cut";
        var files = lines.Where(l => !l.StartsWith('#')).Select(FromUri).OfType<Location>().ToList();
        return (files, cut);
    }

    /// <summary>Names, full paths or details of the entries, one per line.</summary>
    public static string Format(IEnumerable<(FileRef Ref, FileEntry Entry)> items, ListFormat format)
    {
        var sb = new StringBuilder();
        foreach (var (reference, entry) in items)
        {
            switch (format)
            {
                case ListFormat.Names:
                    sb.Append(reference.Name.Display);
                    break;
                case ListFormat.FullPaths:
                    sb.Append(reference.DisplayPath);
                    break;
                default:
                    sb.Append(reference.DisplayPath).Append('\t')
                      .Append(entry.IsDirectoryLike ? "<DIR>" : entry.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(entry.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\t')
                      .Append(Convert.ToString(entry.Mode & 0xFFF, 8).PadLeft(4, '0'));
                    break;
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
