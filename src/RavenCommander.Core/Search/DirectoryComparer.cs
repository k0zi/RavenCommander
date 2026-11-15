using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Search;

public enum CompareMode
{
    /// <summary>Newer modification time wins; equal times are equal.</summary>
    NameAndTime,
    /// <summary>Different size or time counts as different; the newer one is marked.</summary>
    NameTimeAndSize,
    /// <summary>Equal size and bytes are equal regardless of time; otherwise the newer one is marked.</summary>
    Content,
}

/// <summary>Names to mark on each side: the newer one of a different pair, and what the other side lacks.</summary>
public sealed record ComparisonResult(IReadOnlyList<FileName> MarkLeft, IReadOnlyList<FileName> MarkRight, int Equal);

/// <summary>
/// S04: compares the files of two directories by name (TC "Compare directories"). Directories are
/// compared by presence only. Times within <see cref="TimeTolerance"/> count as equal (FAT, network shares).
/// </summary>
[Requirement("S04")]
public sealed class DirectoryComparer(ProviderRegistry providers)
{
    public TimeSpan TimeTolerance { get; init; } = TimeSpan.FromSeconds(2);

    public async Task<ComparisonResult> CompareAsync(Location left, Location right, CompareMode mode, CancellationToken cancellationToken,
        bool caseSensitive = true)
    {
        var a = await ListAsync(left, cancellationToken).ConfigureAwait(false);
        var b = await ListAsync(right, cancellationToken).ConfigureAwait(false);
        var comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var bByName = b.ToDictionary(e => e.Name.Display, comparer);
        var aNames = a.Select(e => e.Name.Display).ToHashSet(comparer);
        var markLeft = new List<FileName>();
        var markRight = new List<FileName>();
        var equal = 0;
        foreach (var l in a)
        {
            if (!bByName.TryGetValue(l.Name.Display, out var r))
            {
                markLeft.Add(l.Name);
                continue;
            }
            if (l.IsDirectoryLike || r.IsDirectoryLike)
            {
                if (l.IsDirectoryLike == r.IsDirectoryLike)
                    equal++;
                continue;
            }
            var newer = Newer(l, r);
            var same = mode switch
            {
                CompareMode.NameAndTime => newer == 0,
                CompareMode.NameTimeAndSize => newer == 0 && l.Size == r.Size,
                _ => l.Size == r.Size && await SameContentAsync(new FileRef(left, l.Name), new FileRef(right, r.Name), cancellationToken).ConfigureAwait(false),
            };
            if (same)
            {
                equal++;
                continue;
            }
            // different: mark the newer one; with equal times (size differs) mark both
            if (newer >= 0)
                markLeft.Add(l.Name);
            if (newer <= 0)
                markRight.Add(r.Name);
        }
        markRight.AddRange(b.Where(e => !aNames.Contains(e.Name.Display)).Select(e => e.Name));
        return new ComparisonResult(markLeft, markRight, equal);
    }

    private int Newer(FileEntry l, FileEntry r)
    {
        var d = l.Modified - r.Modified;
        return d > TimeTolerance ? 1 : d < -TimeTolerance ? -1 : 0;
    }

    private Task<bool> SameContentAsync(FileRef a, FileRef b, CancellationToken ct) =>
        new DuplicateFinder(providers).SameBytesAsync(a, b, ct);

    private async Task<List<FileEntry>> ListAsync(Location dir, CancellationToken ct)
    {
        var list = new List<FileEntry>();
        await foreach (var batch in providers.Get(dir).ListAsync(dir, ct).ConfigureAwait(false))
            list.AddRange(batch);
        return list;
    }
}
