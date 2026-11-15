using System.Collections.Concurrent;
using RavenCommander.Core;
using RavenCommander.Core.Locations;

namespace RavenCommander.Network;

/// <summary>
/// P08: remembered directory listings of a slow remote connection (TC's FTP cache). Going back to a
/// directory shows it at once; changes made through RavenCommander drop the affected listings, Ctrl+R
/// drops the panel's one, and entries expire after <see cref="TimeToLive"/>. A listing that was being
/// read while the directory changed is not stored (version check).
/// </summary>
[Requirement("P08")]
public sealed class ListingCache
{
    private readonly ConcurrentDictionary<string, (long Version, DateTime Time, IReadOnlyList<FileEntry>? Entries)> _items = new(StringComparer.Ordinal);
    private long _clock;

    public TimeSpan TimeToLive { get; set; } = TimeSpan.FromMinutes(2);
    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    private static string Key(Location directory) => directory.Root + "\0/" + string.Join('/', directory.Segments.Select(s => s.Display));

    public bool TryGet(Location directory, out IReadOnlyList<FileEntry> entries)
    {
        if (_items.TryGetValue(Key(directory), out var item) && item.Entries is { } e && Now() - item.Time < TimeToLive)
        {
            entries = e;
            return true;
        }
        entries = [];
        return false;
    }

    /// <summary>Taken before listing; <see cref="Put"/> stores only when nothing changed meanwhile.</summary>
    public long Version(Location directory) => _items.TryGetValue(Key(directory), out var item) ? item.Version : 0;

    public void Put(Location directory, long version, IReadOnlyList<FileEntry> entries)
    {
        var key = Key(directory);
        var now = Now();
        _items.AddOrUpdate(key, _ => (version, now, entries), (_, old) => old.Version == version ? (version, now, entries) : old);
    }

    /// <summary>Drops the listing of <paramref name="directory"/> and of everything below it.</summary>
    public void Invalidate(Location directory)
    {
        var key = Key(directory);
        var prefix = key.EndsWith('/') ? key : key + "/";
        foreach (var k in _items.Keys)
            if (k == key || k.StartsWith(prefix, StringComparison.Ordinal))
                _items[k] = (Interlocked.Increment(ref _clock), default, null);
        _items.AddOrUpdate(key, _ => (Interlocked.Increment(ref _clock), default, null), (_, _) => (Interlocked.Increment(ref _clock), default, null));
    }

    /// <summary>A change of one entry: its directory's listing and (for a directory) its subtree.</summary>
    public void Changed(Location parent, FileName name)
    {
        Invalidate(parent);
        Invalidate(parent.Child(name));
    }

    public void Clear(string root)
    {
        foreach (var k in _items.Keys)
            if (k.StartsWith(root + "\0", StringComparison.Ordinal))
                _items.TryRemove(k, out _);
    }
}
