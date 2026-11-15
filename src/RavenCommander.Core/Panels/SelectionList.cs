using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Panels;

/// <summary>
/// P07: a saved selection as a text file, one name per line (raw bytes, so names that are not valid
/// UTF-8 survive). Names containing a line break cannot be stored and are reported back.
/// Loading also accepts full paths; only the last segment is used.
/// </summary>
[Requirement("P07")]
public static class SelectionList
{
    public static byte[] Write(IEnumerable<FileName> names, out int skipped)
    {
        var output = new List<byte>();
        skipped = 0;
        foreach (var name in names.Order())
        {
            if (name.Bytes.IndexOfAny((byte)'\n', (byte)'\r') >= 0)
            {
                skipped++;
                continue;
            }
            output.AddRange(name.Bytes);
            output.Add((byte)'\n');
        }
        return [.. output];
    }

    public static IReadOnlyList<FileName> Read(ReadOnlySpan<byte> data)
    {
        var names = new List<FileName>();
        while (!data.IsEmpty)
        {
            var end = data.IndexOf((byte)'\n');
            var line = end < 0 ? data : data[..end];
            data = end < 0 ? [] : data[(end + 1)..];
            if (!line.IsEmpty && line[^1] == '\r')
                line = line[..^1];
            while (!line.IsEmpty && line[^1] == '/')
                line = line[..^1]; // "dir/" as written by some tools
            var slash = line.LastIndexOf((byte)'/');
            if (slash >= 0)
                line = line[(slash + 1)..];
            if (!line.IsEmpty && !line.SequenceEqual(".."u8) && !line.SequenceEqual("."u8))
                names.Add(FileName.FromBytes(line));
        }
        return names;
    }
}
