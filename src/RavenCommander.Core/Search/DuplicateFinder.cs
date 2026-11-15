using System.Buffers;
using System.Security.Cryptography;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Search;

public sealed record DuplicateOptions
{
    /// <summary>Only files with the same name count as duplicates.</summary>
    public bool SameName { get; init; }
    /// <summary>Compare contents (SHA-256); otherwise name and size are enough.</summary>
    public bool CompareContent { get; init; } = true;
    /// <summary>After equal hashes, compare the bytes too (guards against collisions; slower).</summary>
    public bool VerifyBytes { get; init; }
    /// <summary>Smaller files are ignored (empty files are always equal).</summary>
    public long MinSize { get; init; } = 1;
}

/// <summary>
/// Files with the same content. <see cref="SameInode"/> marks a group whose members are hard links
/// of one file (deleting one does not free space).
/// </summary>
public sealed record DuplicateGroup(long Size, string? Hash, IReadOnlyList<SearchHit> Files, bool SameInode);

/// <summary>
/// S03: duplicates in three narrowing steps: equal size (and name), then equal SHA-256, then
/// optionally equal bytes. Hard links of one inode are counted once and reported separately.
/// </summary>
[Requirement("S03")]
public sealed class DuplicateFinder(ProviderRegistry providers)
{
    public async Task<IReadOnlyList<DuplicateGroup>> FindAsync(SearchQuery scope, DuplicateOptions options, CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        var files = new List<SearchHit>();
        await foreach (var hit in new FileSearch(providers).RunAsync(scope with { Kinds = SearchKinds.Files, Content = null }, cancellationToken).ConfigureAwait(false))
            if (hit.Entry.Kind == FileKind.File && hit.Entry.Size >= options.MinSize)
                files.Add(hit);

        var result = new List<DuplicateGroup>();
        var candidates = files.GroupBy(f => (f.Entry.Size, Name: options.SameName ? f.Entry.Name : default))
            .Where(g => g.Count() > 1);
        foreach (var bySize in candidates)
        {
            // hard links of one inode: one representative goes on, the links form their own group
            var byInode = bySize.GroupBy(f => f.Entry.Identity?.ToString() ?? f.File.DisplayPath).ToList();
            foreach (var links in byInode.Where(g => g.Count() > 1))
                result.Add(new DuplicateGroup(bySize.Key.Size, null, [.. links], SameInode: true));
            var distinct = byInode.Select(g => g.First()).ToList();
            if (distinct.Count < 2)
                continue;
            if (!options.CompareContent)
            {
                result.Add(new DuplicateGroup(bySize.Key.Size, null, distinct, false));
                continue;
            }
            var byHash = new Dictionary<string, List<SearchHit>>();
            foreach (var f in distinct)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(f.File.DisplayPath);
                if (await HashAsync(f.File, cancellationToken).ConfigureAwait(false) is not { } hash)
                    continue;
                if (!byHash.TryGetValue(hash, out var list))
                    byHash[hash] = list = [];
                list.Add(f);
            }
            foreach (var (hash, same) in byHash.Where(kv => kv.Value.Count > 1))
            {
                if (!options.VerifyBytes)
                {
                    result.Add(new DuplicateGroup(bySize.Key.Size, hash, same, false));
                    continue;
                }
                // split by real equality (a hash collision makes several groups)
                var groups = new List<List<SearchHit>>();
                foreach (var f in same)
                {
                    var home = (List<SearchHit>?)null;
                    foreach (var g in groups)
                        if (await SameBytesAsync(g[0].File, f.File, cancellationToken).ConfigureAwait(false))
                        {
                            home = g;
                            break;
                        }
                    if (home is null)
                        groups.Add([f]);
                    else
                        home.Add(f);
                }
                foreach (var g in groups.Where(g => g.Count > 1))
                    result.Add(new DuplicateGroup(bySize.Key.Size, hash, g, false));
            }
        }
        return [.. result.OrderByDescending(g => g.Size * (g.Files.Count - 1))];
    }

    private async Task<string?> HashAsync(FileRef file, CancellationToken ct)
    {
        try
        {
            var stream = await providers.Get(file.Parent).OpenReadAsync(file.Parent, file.Name, ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
                return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is FileSystemException or IOException)
        {
            return null; // unreadable: not reported as a duplicate
        }
    }

    internal async Task<bool> SameBytesAsync(FileRef a, FileRef b, CancellationToken ct)
    {
        var sa = await providers.Get(a.Parent).OpenReadAsync(a.Parent, a.Name, ct).ConfigureAwait(false);
        await using (sa.ConfigureAwait(false))
        {
            var sb = await providers.Get(b.Parent).OpenReadAsync(b.Parent, b.Name, ct).ConfigureAwait(false);
            await using (sb.ConfigureAwait(false))
                return await StreamsEqualAsync(sa, sb, ct).ConfigureAwait(false);
        }
    }

    public static async Task<bool> StreamsEqualAsync(Stream a, Stream b, CancellationToken ct)
    {
        const int size = 1 << 16;
        var ba = ArrayPool<byte>.Shared.Rent(size);
        var bb = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            while (true)
            {
                var na = await a.ReadAtLeastAsync(ba.AsMemory(0, size), size, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                var nb = await b.ReadAtLeastAsync(bb.AsMemory(0, size), size, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                if (na != nb || !ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb)))
                    return false;
                if (na == 0)
                    return true;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(ba);
            ArrayPool<byte>.Shared.Return(bb);
        }
    }
}
