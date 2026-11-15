using System.Globalization;
using RavenCommander.Core;

namespace RavenCommander.Linux.Platform;

/// <summary>
/// User and group names for the properties dialog (F05), read from /etc/passwd and /etc/group.
/// Accounts that only exist in a network directory (LDAP, SSSD) show as numbers.
/// </summary>
[Requirement("F05")]
public sealed class UserDirectory
{
    private readonly Dictionary<uint, string> _users = [];
    private readonly Dictionary<uint, string> _groups = [];

    public UserDirectory(IEnumerable<string> passwd, IEnumerable<string> group)
    {
        Load(passwd, _users);
        Load(group, _groups);
    }

    public static UserDirectory Load() => new(ReadLines("/etc/passwd"), ReadLines("/etc/group"));

    private static IEnumerable<string> ReadLines(string path)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Load(IEnumerable<string> lines, Dictionary<uint, string> into)
    {
        foreach (var line in lines)
        {
            var f = line.Split(':');
            if (f.Length >= 3 && uint.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                into.TryAdd(id, f[0]);
        }
    }

    public string UserName(uint uid) => _users.TryGetValue(uid, out var n) ? n : uid.ToString(CultureInfo.InvariantCulture);
    public string GroupName(uint gid) => _groups.TryGetValue(gid, out var n) ? n : gid.ToString(CultureInfo.InvariantCulture);

    public uint? FindUser(string text) => Find(_users, text);
    public uint? FindGroup(string text) => Find(_groups, text);

    public IEnumerable<string> UserNames => _users.Values.Order(StringComparer.Ordinal);
    public IEnumerable<string> GroupNames => _groups.Values.Order(StringComparer.Ordinal);

    private static uint? Find(Dictionary<uint, string> map, string text)
    {
        text = text.Trim();
        if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return id;
        foreach (var (k, v) in map)
            if (v == text)
                return k;
        return null;
    }
}
