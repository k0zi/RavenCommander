using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Search;

/// <summary>
/// S01/S02: walks the roots (depth first, in name order) and streams the entries that satisfy the query.
/// Unreadable directories are reported through <c>onError</c> and skipped; cancelling stops at once.
/// </summary>
[Requirement("S01"), Requirement("S02")]
public sealed class FileSearch(ProviderRegistry providers)
{
    public async IAsyncEnumerable<SearchHit> RunAsync(SearchQuery query, [EnumeratorCancellation] CancellationToken cancellationToken,
        Action<Location>? directoryEntered = null, Action<FileSystemException>? onError = null)
    {
        if (query.Validate() is { } error)
            throw new ArgumentException(error);
        var names = NameMatcher(query);
        var excluded = query.ExcludeDirectories is { Length: > 0 } x ? new FileMask(x) : null;
        var content = query.Content is { } c ? new ContentMatcher(c) : null;

        if (query.Files is { } files)
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileEntry entry;
                try
                {
                    entry = await providers.Get(file.Parent).StatAsync(file.Parent, file.Name, cancellationToken).ConfigureAwait(false);
                }
                catch (FileSystemException ex)
                {
                    onError?.Invoke(ex);
                    continue;
                }
                if (await CheckAsync(query, names, content, file, entry, onError, cancellationToken).ConfigureAwait(false) is { } hit)
                    yield return hit;
            }
            yield break;
        }

        var visited = new HashSet<FileIdentity>();
        var pending = new Stack<(Location Dir, int Depth)>();
        foreach (var root in query.Roots.Reverse())
            pending.Push((root, 0));
        while (pending.TryPop(out var item))
        {
            cancellationToken.ThrowIfCancellationRequested();
            directoryEntered?.Invoke(item.Dir);
            var provider = providers.Get(item.Dir);
            var entries = new List<FileEntry>();
            try
            {
                await foreach (var batch in provider.ListAsync(item.Dir, cancellationToken).ConfigureAwait(false))
                    entries.AddRange(batch);
            }
            catch (FileSystemException ex)
            {
                onError?.Invoke(ex);
                continue;
            }
            entries.Sort((a, b) => a.Name.CompareTo(b.Name));
            var subdirectories = new List<Location>();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!query.IncludeHidden && entry.IsHidden)
                    continue;
                var isDir = entry.Kind == FileKind.Directory || (query.FollowLinks && entry.LinkTargetKind == FileKind.Directory);
                if (isDir && excluded?.IsMatch(entry.Name) == true)
                    continue;
                var reference = new FileRef(item.Dir, entry.Name, entry.Identity);
                if (await CheckAsync(query, names, content, reference, entry, onError, cancellationToken).ConfigureAwait(false) is { } hit)
                    yield return hit;
                if (isDir && (query.MaxDepth is null || item.Depth < query.MaxDepth))
                {
                    // a followed link may lead back up: never enter a directory that contains the link
                    if (entry.IsSymbolicLink)
                    {
                        if (item.Depth >= MaxLinkDepth || ResolveLink(item.Dir, entry.LinkTarget) is not { } target
                            || item.Dir.IsSameOrDescendantOf(target))
                            continue;
                    }
                    else if (entry.Identity is { } id && !visited.Add(id))
                    {
                        continue;
                    }
                    subdirectories.Add(item.Dir.Child(entry.Name));
                }
            }
            for (var i = subdirectories.Count - 1; i >= 0; i--)
                pending.Push((subdirectories[i], item.Depth + 1));
        }
    }

    /// <summary>Depth limit while following links (link chains can loop through other links).</summary>
    public const int MaxLinkDepth = 40;

    /// <summary>Where a local symbolic link in <paramref name="dir"/> points ("." and ".." resolved); null when unknown.</summary>
    public static Location? ResolveLinkPath(Location dir, byte[]? target) => ResolveLink(dir, target);

    /// <summary>The directory a link points to, with "." and ".." resolved; null for non-local or empty targets.</summary>
    internal static Location? ResolveLink(Location dir, byte[]? target)
    {
        if (target is not { Length: > 0 } || dir.Provider != ProviderId.Local)
            return null;
        var segments = target[0] == (byte)'/' ? [] : dir.Segments.ToList();
        foreach (var part in target.AsSpan().Split((byte)'/'))
        {
            var bytes = target.AsSpan()[part];
            if (bytes.IsEmpty || bytes.SequenceEqual("."u8))
                continue;
            if (bytes.SequenceEqual(".."u8))
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(FileName.FromBytes(bytes));
        }
        return new Location(ProviderId.Local, dir.Root, [.. segments]);
    }

    private static Func<FileName, bool> NameMatcher(SearchQuery q)
    {
        if (q.NameIsRegex)
        {
            var regex = new Regex(q.NamePattern, RegexOptions.CultureInvariant | (q.NameCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase));
            return n => regex.IsMatch(n.Display);
        }
        if (string.IsNullOrWhiteSpace(q.NamePattern) || q.NamePattern.Trim() is "*" or "*.*")
            return _ => true;
        var pattern = q.NamePattern.Trim();
        // a pattern without wildcards finds names containing it (as TC does)
        if (pattern.IndexOfAny(['*', '?', '[', ';', '|', ',']) < 0)
            pattern = "*" + pattern + "*";
        var mask = new FileMask(pattern, q.NameCaseSensitive);
        return n => mask.IsMatch(n);
    }

    private async Task<SearchHit?> CheckAsync(SearchQuery q, Func<FileName, bool> names, ContentMatcher? content, FileRef reference,
        FileEntry e, Action<FileSystemException>? onError, CancellationToken ct)
    {
        var isDir = e.IsDirectoryLike;
        if (q.Kinds == SearchKinds.Files && isDir || q.Kinds == SearchKinds.Directories && !isDir)
            return null;
        if (!names(e.Name))
            return null;
        if (!isDir && (q.MinSize is { } min && e.Size < min || q.MaxSize is { } max && e.Size > max))
            return null;
        if (q.ModifiedAfter is { } after && e.Modified < after || q.ModifiedBefore is { } before && e.Modified > before)
            return null;
        if ((e.Mode & q.AllModeBits) != q.AllModeBits || q.AnyModeBits != 0 && (e.Mode & q.AnyModeBits) == 0)
            return null;
        if (content is null)
            return new SearchHit(reference, e);
        if (e.Kind != FileKind.File && !(q.FollowLinks && e.LinkTargetKind == FileKind.File))
            return null;
        try
        {
            var stream = await providers.Get(reference.Parent).OpenReadAsync(reference.Parent, reference.Name, ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var m = await content.MatchAsync(stream, ct).ConfigureAwait(false);
                return m.Found ? new SearchHit(reference, e, m.LineNumber, m.LineText, m.ByteOffset) : null;
            }
        }
        catch (FileSystemException ex)
        {
            onError?.Invoke(ex);
            return null;
        }
        catch (IOException ex)
        {
            onError?.Invoke(new FileSystemException(FileSystemError.Io, $"{reference.DisplayPath}: {ex.Message}", ex.HResult, ex));
            return null;
        }
    }
}
