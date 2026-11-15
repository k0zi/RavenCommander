using System.Text;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Operations;

/// <summary>Link target text for symbolic links (F06).</summary>
[Requirement("F06")]
public static class LinkPaths
{
    /// <summary>
    /// The target of a link in <paramref name="linkDirectory"/> pointing to <paramref name="target"/>:
    /// absolute ("/a/b/c") or relative ("../b/c"), as raw bytes.
    /// </summary>
    public static byte[] Target(Location linkDirectory, Location target, bool relative)
    {
        if (!relative || linkDirectory.Provider != target.Provider || linkDirectory.Root != target.Root)
            return target.ToPathBytes();
        var a = linkDirectory.Segments;
        var b = target.Segments;
        var common = 0;
        while (common < a.Length && common < b.Length && a[common] == b[common])
            common++;
        var parts = new List<byte[]>();
        for (var i = common; i < a.Length; i++)
            parts.Add(".."u8.ToArray());
        for (var i = common; i < b.Length; i++)
            parts.Add(b[i].Bytes.ToArray());
        if (parts.Count == 0)
            return "."u8.ToArray();
        var result = new List<byte>();
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
                result.Add((byte)'/');
            result.AddRange(parts[i]);
        }
        return [.. result];
    }

    public static string Display(byte[] target) => Encoding.UTF8.GetString(target);
}
