using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Search;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

public sealed class SearchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-search-").FullName;
    private readonly ProviderRegistry _providers = new();

    public SearchTests() => _providers.Register(new LocalFileSystemProvider());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);

    private string Put(string content, params string[] parts)
    {
        var p = P(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    private async Task<List<SearchHit>> Search(SearchQuery q, List<FileSystemException>? errors = null)
    {
        var hits = new List<SearchHit>();
        await foreach (var h in new FileSearch(_providers).RunAsync(q, Ct, onError: e => errors?.Add(e)))
            hits.Add(h);
        return hits;
    }

    private string Rel(SearchHit h) => Path.GetRelativePath(_root, h.File.DisplayPath);

    [Fact, Requirement("S01")]
    public async Task Finds_by_mask_depth_exclusion_size_and_date()
    {
        Put("x", "a.cs");
        Put("xx", "src", "b.cs");
        Put("xxx", "src", "deep", "c.cs");
        Put("", "src", "bin", "d.cs");
        Put("", "src", ".hidden.cs");
        Put("", "notes.txt");
        File.SetLastWriteTimeUtc(P("a.cs"), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var q = new SearchQuery { Roots = [L(_root)], NamePattern = "*.cs", ExcludeDirectories = "bin;obj" };

        Assert.Equal(["a.cs", "src/.hidden.cs", "src/b.cs", "src/deep/c.cs"], (await Search(q)).Select(Rel));
        Assert.Equal(["a.cs", "src/b.cs"], (await Search(q with { MaxDepth = 1, IncludeHidden = false })).Select(Rel));
        Assert.Equal(["src/b.cs", "src/deep/c.cs"], (await Search(q with { MinSize = 2 })).Select(Rel));
        Assert.Equal(["a.cs"], (await Search(q with { ModifiedBefore = new DateTimeOffset(2010, 1, 1, 0, 0, 0, TimeSpan.Zero) })).Select(Rel));
        Assert.Equal(["src", "src/deep"], (await Search(new SearchQuery { Roots = [L(_root)], Kinds = SearchKinds.Directories, ExcludeDirectories = "bin" })).Select(Rel));
        // without wildcards: names containing the text; regex
        Assert.Equal(["notes.txt"], (await Search(new SearchQuery { Roots = [L(_root)], NamePattern = "OTE" })).Select(Rel));
        Assert.Equal(["src/b.cs", "src/deep/c.cs"], (await Search(new SearchQuery { Roots = [L(_root)], NamePattern = "^[bc]\\.cs$", NameIsRegex = true })).Select(Rel));
    }

    [Fact, Requirement("S02")]
    public async Task Finds_content_as_text_word_regex_hex_encoding_and_inverted()
    {
        Put("first line\nsecond Árvíztűrő line\nthird", "u.txt");
        File.WriteAllBytes(P("l2.txt"), Encoding.Latin1.GetBytes("x\ny\nnaïve café\n"));
        File.WriteAllBytes(P("bin.dat"), [0, 1, 0x4D, 0x5A, 0x90, 0]);
        Put("the cats sat", "w.txt");
        var root = new SearchQuery { Roots = [L(_root)], Kinds = SearchKinds.Files };

        var hit = Assert.Single(await Search(root with { Content = new ContentQuery("árvíz") }));
        Assert.Equal("u.txt", Rel(hit));
        Assert.Equal(2, hit.LineNumber);
        Assert.Equal("second Árvíztűrő line", hit.LineText);
        Assert.Empty(await Search(root with { Content = new ContentQuery("árvíz") { CaseSensitive = true } }));
        Assert.Equal(["w.txt"], (await Search(root with { Content = new ContentQuery("cats") })).Select(Rel));
        Assert.Empty(await Search(root with { Content = new ContentQuery("cat", ContentMode.WholeWord) }));
        Assert.Equal(3, Assert.Single(await Search(root with { Content = new ContentQuery("^third$", ContentMode.Regex) })).LineNumber);
        Assert.Equal(2, Assert.Single(await Search(root with { Content = new ContentQuery("4d 5a 90", ContentMode.Hex) })).ByteOffset);
        Assert.Equal("l2.txt", Rel(Assert.Single(await Search(root with { Content = new ContentQuery("café") { Encoding = "iso-8859-1" } }))));
        Assert.Equal(["bin.dat", "l2.txt", "u.txt"], (await Search(root with { Content = new ContentQuery("cats") { Invert = true } })).Select(Rel));
        Assert.NotNull(new SearchQuery { Roots = [L(_root)], Content = new ContentQuery("(", ContentMode.Regex) }.Validate());
    }

    [Fact, Requirement("S02")]
    public async Task Content_matches_across_block_boundaries_in_constant_memory()
    {
        var big = new StringBuilder();
        for (var i = 0; i < 20000; i++)
            big.Append("filler line number ").Append(i).Append('\n');
        var text = big.ToString();
        // the needle straddles the first 64 KiB block boundary
        var at = ContentMatcher.BlockSize - 3;
        text = text[..at] + "NEEDLE" + text[at..];
        Put(text, "big.txt");
        var hit = Assert.Single(await Search(new SearchQuery { Roots = [L(_root)], Content = new ContentQuery("needle") }));
        Assert.Equal(text[..at].Count(c => c == '\n') + 1, hit.LineNumber);
    }

    [Fact, Requirement("S01")]
    public async Task Followed_links_do_not_loop_and_unreadable_directories_are_reported()
    {
        Put("", "d", "f.txt");
        File.CreateSymbolicLink(P("d", "loop"), "..");
        Directory.CreateDirectory(P("locked"));
        File.SetUnixFileMode(P("locked"), UnixFileMode.None);
        try
        {
            var errors = new List<FileSystemException>();
            var hits = await Search(new SearchQuery { Roots = [L(_root)], NamePattern = "f.txt", FollowLinks = true }, errors);
            Assert.Equal(["d/f.txt"], hits.Select(Rel));
            if (Environment.UserName != "root")
                Assert.Contains(errors, e => e.Error == FileSystemError.AccessDenied);
        }
        finally
        {
            File.SetUnixFileMode(P("locked"), (UnixFileMode)0x1ED);
        }
    }

    [Fact, Requirement("S03")]
    public async Task Duplicates_by_content_with_hard_links_apart()
    {
        Put("same content", "a", "1.txt");
        Put("same content", "b", "2.txt");
        Put("same length!", "c", "3.txt"); // same size, other bytes
        Put("other", "d", "4.txt");
        File.CreateSymbolicLink(P("d", "sym"), "../a/1.txt"); // links are not files
        await new LocalFileSystemProvider().MakeLinkAsync(L(P("d")), FileName.FromString("hard"), Core.Providers.LinkKind.Hard,
            L(P("a", "1.txt")).ToPathBytes(), Ct);
        var finder = new DuplicateFinder(_providers);
        var groups = await finder.FindAsync(new SearchQuery { Roots = [L(_root)] }, new DuplicateOptions { VerifyBytes = true }, Ct);

        var content = Assert.Single(groups, g => !g.SameInode);
        Assert.Equal(2, content.Files.Count);
        Assert.Contains(content.Files, f => Rel(f) == "b/2.txt");
        var links = Assert.Single(groups, g => g.SameInode);
        Assert.Equal(["a/1.txt", "d/hard"], links.Files.Select(Rel).Order());

        var byName = await finder.FindAsync(new SearchQuery { Roots = [L(_root)] }, new DuplicateOptions { SameName = true }, Ct);
        Assert.DoesNotContain(byName, g => !g.SameInode);
    }

    [Fact, Requirement("S04")]
    public async Task Compare_directories_marks_newer_and_missing()
    {
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var @new = old.AddDays(1);
        Put("same", "l", "same.txt"); Put("same", "r", "same.txt");
        Put("v1", "l", "changed.txt"); Put("v2", "r", "changed.txt");
        Put("x", "l", "only-left.txt"); Put("y", "r", "only-right.txt");
        Put("abc", "l", "touched.txt"); Put("abc", "r", "touched.txt");
        foreach (var f in new[] { "same.txt", "touched.txt" })
        {
            File.SetLastWriteTimeUtc(P("l", f), old);
            File.SetLastWriteTimeUtc(P("r", f), f == "touched.txt" ? @new : old);
        }
        File.SetLastWriteTimeUtc(P("l", "changed.txt"), @new);
        File.SetLastWriteTimeUtc(P("r", "changed.txt"), old);
        var comparer = new DirectoryComparer(_providers);

        var byTime = await comparer.CompareAsync(L(P("l")), L(P("r")), CompareMode.NameAndTime, Ct);
        Assert.Equal(["changed.txt", "only-left.txt"], byTime.MarkLeft.Select(n => n.Display).Order());
        Assert.Equal(["only-right.txt", "touched.txt"], byTime.MarkRight.Select(n => n.Display).Order());

        var byContent = await comparer.CompareAsync(L(P("l")), L(P("r")), CompareMode.Content, Ct);
        Assert.DoesNotContain(byContent.MarkRight, n => n.Display == "touched.txt"); // same bytes, other time
        Assert.Contains(byContent.MarkLeft, n => n.Display == "changed.txt");
        Assert.Equal(2, byContent.Equal);
    }

    [Fact, Requirement("P10")]
    public async Task Result_list_lists_real_files_and_drops_deleted_ones()
    {
        Put("1", "x", "a.txt");
        Put("2", "y", "a.txt");
        var results = new ResultListProvider(_providers);
        _providers.Register(results);
        var hits = await Search(new SearchQuery { Roots = [L(_root)], NamePattern = "a.txt" });
        var list = results.Create("a.txt", hits.Select(h => (h.File, h.Entry)), L(_root));

        var rows = new List<FileEntry>();
        await foreach (var b in results.ListAsync(list, Ct))
            rows.AddRange(b);
        Assert.Equal(["x∕a.txt", "y∕a.txt"], rows.Select(r => r.Name.Display));
        Assert.Equal(P("y", "a.txt"), rows[1].Origin!.DisplayPath);
        using (var s = await results.OpenReadAsync(list, rows[1].Name, Ct))
            Assert.Equal('2', (char)s.ReadByte());
        await Assert.ThrowsAsync<FileSystemException>(() => results.MkdirAsync(list, FileName.FromString("n"), Ct));

        File.Delete(P("x", "a.txt"));
        rows.Clear();
        await foreach (var b in results.ListAsync(list, Ct))
            rows.AddRange(b);
        Assert.Equal(["y∕a.txt"], rows.Select(r => r.Name.Display));
    }
}
