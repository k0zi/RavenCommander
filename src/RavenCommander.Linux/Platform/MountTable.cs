using System.Text;
using RavenCommander.Core;

namespace RavenCommander.Linux.Platform;

/// <summary>A mounted file system as listed in /proc/self/mountinfo.</summary>
public sealed record MountInfo(string MountPoint, string Source, string FileSystemType);

/// <summary>P02 volume switcher: the user-relevant mounts (no proc, sysfs, cgroup, snaps, ...).</summary>
[Requirement("P02")]
public static class MountTable
{
    private static readonly HashSet<string> PseudoTypes = new(StringComparer.Ordinal)
    {
        "proc", "sysfs", "devtmpfs", "devpts", "securityfs", "cgroup", "cgroup2", "pstore", "bpf", "autofs",
        "mqueue", "hugetlbfs", "debugfs", "tracefs", "fusectl", "configfs", "binfmt_misc", "nsfs", "squashfs",
        "efivarfs", "ramfs", "rpc_pipefs", "selinuxfs", "overlay", "fuse.portal", "fuse.gvfsd-fuse",
    };

    public static IReadOnlyList<MountInfo> Read(string path = "/proc/self/mountinfo")
    {
        try
        {
            return Parse(File.ReadAllLines(path));
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<MountInfo> Parse(IEnumerable<string> lines)
    {
        var result = new List<MountInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var fields = line.Split(' ');
            var dash = Array.IndexOf(fields, "-");
            if (fields.Length < 7 || dash < 6 || dash + 2 >= fields.Length)
                continue;
            var mountPoint = Unescape(fields[4]);
            var type = fields[dash + 1];
            var source = Unescape(fields[dash + 2]);
            if (PseudoTypes.Contains(type) || !IsUserVisible(mountPoint) || !seen.Add(mountPoint))
                continue;
            result.Add(new MountInfo(mountPoint, source, type));
        }
        result.Sort((a, b) => string.CompareOrdinal(a.MountPoint, b.MountPoint));
        return result;
    }

    private static bool IsUserVisible(string mountPoint)
    {
        string[] hidden = ["/proc", "/sys", "/dev", "/snap", "/var/snap", "/var/lib/docker", "/boot/efi"];
        if (hidden.Any(h => mountPoint == h || mountPoint.StartsWith(h + "/", StringComparison.Ordinal)))
            return false;
        if (mountPoint == "/run" || mountPoint.StartsWith("/run/", StringComparison.Ordinal))
            return mountPoint.StartsWith("/run/media/", StringComparison.Ordinal)
                   || (mountPoint.StartsWith("/run/user/", StringComparison.Ordinal) && mountPoint.Contains("/gvfs", StringComparison.Ordinal));
        return true;
    }

    /// <summary>mountinfo escapes space, tab, newline and backslash as \ooo octal.</summary>
    internal static string Unescape(string field)
    {
        if (!field.Contains('\\', StringComparison.Ordinal))
            return field;
        var bytes = new List<byte>();
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && i + 3 < field.Length
                && field.Substring(i + 1, 3).All(c => c is >= '0' and <= '7'))
            {
                bytes.Add(Convert.ToByte(field.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(field[i].ToString()));
            }
        }
        return Encoding.UTF8.GetString([.. bytes]);
    }
}
