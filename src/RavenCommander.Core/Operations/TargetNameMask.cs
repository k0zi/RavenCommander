using System.Text;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Operations;

/// <summary>
/// Target name masks of copy and move (F01), Total Commander style: the mask is split at its last
/// dot into a name and an extension part; in each part '*' stands for the source's corresponding
/// part and '?' for the character at the same position. "*.*" and "*" keep the name unchanged.
/// </summary>
[Requirement("F01")]
public static class TargetNameMask
{
    public static bool IsMask(string text) => text.Contains('*', StringComparison.Ordinal) || text.Contains('?', StringComparison.Ordinal);

    public static FileName Apply(string mask, FileName source)
    {
        if (mask is "*" or "*.*" || string.IsNullOrEmpty(mask))
            return source;
        // a name that is not valid UTF-8 cannot be rebuilt from text without losing bytes
        if (!source.IsValidUtf8)
            return source;
        var (srcName, srcExt) = Split(source.Display);
        var dot = mask.LastIndexOf('.');
        string result;
        if (dot < 0)
        {
            result = Expand(mask, source.Display);
        }
        else
        {
            var name = Expand(mask[..dot], srcName);
            var ext = Expand(mask[(dot + 1)..], srcExt);
            result = ext.Length == 0 ? name : name + "." + ext;
        }
        return result.Length == 0 ? source : FileName.FromString(result);
    }

    private static (string Name, string Ext) Split(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? (name, string.Empty) : (name[..dot], name[(dot + 1)..]);
    }

    private static string Expand(string mask, string part)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < mask.Length; i++)
        {
            switch (mask[i])
            {
                case '*':
                    sb.Append(part);
                    break;
                case '?':
                    if (i < part.Length)
                        sb.Append(part[i]);
                    break;
                default:
                    sb.Append(mask[i]);
                    break;
            }
        }
        return sb.ToString();
    }
}
