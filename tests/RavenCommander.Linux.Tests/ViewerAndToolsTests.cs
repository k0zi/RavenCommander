using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Text;
using RavenCommander.Core.Tools;
using RavenCommander.Core.Viewer;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

public sealed class ViewerAndToolsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-view-").FullName;
    private readonly ProviderRegistry _providers = new();

    public ViewerAndToolsTests() => _providers.Register(new LocalFileSystemProvider());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileName N(string name) => FileName.FromString(name);
    private FileRef R(params string[] parts) => new(L(Path.GetDirectoryName(P(parts))!), N(Path.GetFileName(P(parts))));

    [Fact, Requirement("V01")]
    public void Pages_lines_both_ways_and_finds_text()
    {
        var sb = new StringBuilder();
        for (var i = 1; i <= 5000; i++)
            sb.Append("line ").Append(i).Append(i == 4321 ? " árvíztűrő" : string.Empty).Append('\n');
        File.WriteAllText(P("t.txt"), sb.ToString());
        using var reader = new WindowedFileReader(File.OpenRead(P("t.txt")), cacheBlocks: 4);
        var utf8 = new UTF8Encoding(false);

        var first = reader.ReadLines(0, 3, utf8);
        Assert.Equal(["line 1", "line 2", "line 3"], first.Select(l => l.Text));
        var offset = reader.OffsetOfLine(4321, utf8, Ct)!.Value;
        Assert.Equal("line 4321 árvíztűrő", reader.ReadLines(offset, 1, utf8)[0].Text);
        // stepping back from the middle of a line lands on its start, then on the previous line
        var mid = reader.LineStart(offset + 4, utf8);
        Assert.Equal(offset, mid);
        Assert.Equal("line 4320", reader.ReadLines(reader.PreviousLineStart(offset, utf8), 1, utf8)[0].Text);
        var found = reader.FindText("ÁRVÍZ", 0, utf8, caseSensitive: false, cancellationToken: Ct)!.Value;
        Assert.Equal(offset + "line 4321 ".Length, found);
        Assert.Equal(found, reader.FindText("árvíz", reader.Length, utf8, caseSensitive: true, backward: true, cancellationToken: Ct));
        Assert.Null(reader.FindText("árvíz", found + 1, utf8, caseSensitive: true, cancellationToken: Ct));
        Assert.Equal(2, reader.FindBytes("ne"u8.ToArray(), 0, Ct));
        var hex = reader.ReadHex(16, 2);
        Assert.Equal(16, hex[0].Offset);
        Assert.Equal(16, hex[0].Bytes.Length);
    }

    [Fact, Requirement("V01")]
    public void Utf16_lines_and_long_lines_are_cut()
    {
        File.WriteAllBytes(P("u16.txt"), Encoding.Unicode.GetBytes("első\nmásodik\n"));
        using (var reader = new WindowedFileReader(File.OpenRead(P("u16.txt"))))
            Assert.Equal(["első", "második"], reader.ReadLines(0, 5, Encoding.Unicode).Select(l => l.Text));
        File.WriteAllText(P("long.txt"), new string('x', WindowedFileReader.MaxLineBytes * 2 + 10) + "\nend\n");
        using var r2 = new WindowedFileReader(File.OpenRead(P("long.txt")));
        var lines = r2.ReadLines(0, 5, Encoding.UTF8);
        Assert.Equal([WindowedFileReader.MaxLineBytes, WindowedFileReader.MaxLineBytes, 10, 3], lines.Select(l => l.Text.Length));
        Assert.Equal("end", lines[3].Text);
    }

    [Fact, Requirement("V04")]
    public void Text_keeps_encoding_bom_and_line_endings()
    {
        var data = "﻿egy\r\nkettő\r\n"u8.ToArray();
        var (text, format) = TextDocument.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("egy\r\nkettő\r\n")).ToArray());
        Assert.Equal("egy\nkettő\n", text);
        Assert.True(format.Bom);
        Assert.Equal(LineEnding.CrLf, format.LineEnding);
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("egy\r\nhárom\r\n")), TextDocument.Encode("egy\nhárom\n", format));

        var latin2 = TextEncodings.Get("iso-8859-2").GetBytes("őrült\n");
        var (t2, f2) = TextDocument.Decode(latin2, "iso-8859-2");
        Assert.Equal("őrült\n", t2);
        Assert.False(TextDocument.CanEncode("€", f2.Encoding));
        Assert.Equal("utf-8", TextDocument.Decode("árvíz"u8).Format.Encoding.WebName);
        Assert.NotEqual("utf-8", TextDocument.Decode(latin2).Format.Encoding.WebName); // not valid UTF-8
    }

    [Fact, Requirement("V03")]
    public void Editor_helpers()
    {
        Assert.Equal("// aaa bbb\n// ccc\n\nx", EditorText.WrapParagraphs("// aaa\n// bbb ccc\n\nx", 10));
        Assert.Equal(6, EditorText.MatchingBracket("f(a[1]) ", 1));
        Assert.Equal(1, EditorText.MatchingBracket("f(a[1]) ", 7)); // caret after ')'
        Assert.Equal(["counter", "count"], EditorText.Completions("count counter counter c", "cou"));
        Assert.Equal((2, 3), EditorText.Position("ab\ncd", 5));
        var tags = EditorText.FindTag(["!_TAG_FILE_FORMAT\t2", "Main\tsrc/Program.cs\t/^    static void Main()$/;\"\tm", "Foo\tfoo.c\t12;\"\tf"], "Main");
        Assert.Equal("src/Program.cs", tags[0].File);
        Assert.Equal(2, EditorText.ResolveTag(tags[0], "class P {\n    static void Main()\n}"));
        Assert.Equal(12, EditorText.FindTag(["Foo\tfoo.c\t12;\"\tf"], "Foo")[0].Line);
        Assert.Equal(("b-a b-a", 2), EditorText.ReplaceAll("a-b a-b", @"(\w)-(\w)", "$2-$1", regex: true, caseSensitive: true, wholeWord: false));
        Assert.Equal((4, 3), EditorText.FindNext("cat cat", "CAT", 1, regex: false, caseSensitive: false, wholeWord: true));
    }

    private (FileRef, FileEntry) Item(string name)
    {
        File.WriteAllText(P(name), name);
        File.SetLastWriteTime(P(name), new DateTime(2024, 3, 9, 8, 7, 6));
        return (R(name), new LocalFileSystemProvider().StatAsync(L(_root), N(name), Ct).GetAwaiter().GetResult());
    }

    [Fact, Requirement("F07")]
    public async Task Multi_rename_templates_preview_and_swap()
    {
        var items = new[] { Item("IMG_001.JPG"), Item("IMG_002.JPG") };
        var rule = new RenameRule { NameMask = "[d]_[N5-7]_[C:10:5:3]", ExtensionMask = "[E]", Case = NameCase.Lower };
        var preview = MultiRename.Preview(items, rule);
        Assert.Equal(["20240309_001_010.jpg", "20240309_002_015.jpg"], preview.Select(p => p.NewName!.Value.Display));
        Assert.Equal(["IMG-001.JPG", "IMG-002.JPG"], MultiRename.Preview(items, new RenameRule { Search = "_", Replace = "-" }).Select(p => p.NewName!.Value.Display));
        Assert.Equal(["001_IMG.JPG", "002_IMG.JPG"], MultiRename.Preview(items, new RenameRule { Search = @"(\w+)_(\d+)", Replace = "$2_$1", SearchIsRegex = true }).Select(p => p.NewName!.Value.Display));
        Assert.All(MultiRename.Preview(items, new RenameRule { NameMask = "same" }), p => Assert.NotNull(p.Error));
        Assert.NotNull(MultiRename.Preview(items, new RenameRule { NameMask = "[X]" })[0].Error);

        // a↔b swap through temporary names, then undo
        var swap = MultiRename.Preview(items, new RenameRule())
            .Select((p, i) => p with { NewName = items[1 - i].Item1.Name }).ToList();
        var engine = new MultiRename(_providers);
        var steps = await engine.ExecuteAsync(swap, Ct);
        Assert.Equal("IMG_002.JPG", File.ReadAllText(P("IMG_001.JPG")));
        Assert.Equal("IMG_001.JPG", File.ReadAllText(P("IMG_002.JPG")));
        await engine.UndoAsync(steps, Ct);
        Assert.Equal("IMG_001.JPG", File.ReadAllText(P("IMG_001.JPG")));
        Assert.Equal(2, Directory.GetFiles(_root).Length); // no temporary names left
    }

    [Fact, Requirement("F07")]
    public async Task Multi_rename_reverts_on_failure()
    {
        var items = new[] { Item("a.txt"), Item("b.txt") };
        File.WriteAllText(P("taken.txt"), "x");
        var plan = MultiRename.Preview(items, new RenameRule()).Select((p, i) => p with { NewName = N(i == 0 ? "c.txt" : "taken.txt") }).ToList();
        await Assert.ThrowsAsync<FileSystemException>(() => new MultiRename(_providers).ExecuteAsync(plan, Ct));
        Assert.Equal(["a.txt", "b.txt", "taken.txt"], Directory.GetFiles(_root).Select(Path.GetFileName).Order());
        // the preview catches it before running when it knows the directory
        var checkedPlan = MultiRename.Preview(items, new RenameRule { NameMask = "taken" }, _ => new HashSet<FileName> { N("taken.txt") });
        Assert.All(checkedPlan, p => Assert.NotNull(p.Error));
    }

    [Fact, Requirement("F08")]
    public async Task Split_merge_with_crc_and_checksum_manifest()
    {
        var data = new byte[250_000];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(P("big.bin"), data);
        Directory.CreateDirectory(P("parts"));
        var tools = new FileTools(_providers);
        var parts = await tools.SplitAsync(R("big.bin"), L(P("parts")), 100_000, null, Ct);
        Assert.Equal(["big.bin.001", "big.bin.002", "big.bin.003"], parts.Select(p => p.Display));
        Assert.Contains("size=250000", File.ReadAllText(P("parts", "big.bin.crc")), StringComparison.Ordinal);

        Directory.CreateDirectory(P("joined"));
        var (size, ok) = await tools.MergeAsync(R("parts", "big.bin.001"), L(P("joined")), null, null, Ct);
        Assert.Equal(250_000, size);
        Assert.True(ok);
        Assert.Equal(data, File.ReadAllBytes(P("joined", "big.bin")));

        File.Delete(P("parts", "big.bin.002"));
        await Assert.ThrowsAsync<FileSystemException>(() => tools.MergeAsync(R("parts", "big.bin.001"), L(P("joined")), N("again.bin"), null, Ct));
        Assert.False(File.Exists(P("joined", "again.bin")));

        await tools.CreateManifestAsync([R("big.bin"), R("parts", "big.bin.001")], ChecksumAlgorithm.Sha256, L(_root), N("files.sha256"), null, Ct);
        Assert.Contains("  parts/big.bin.001", File.ReadAllText(P("files.sha256")), StringComparison.Ordinal);
        File.WriteAllBytes(P("big.bin"), [1, 2, 3]);
        File.AppendAllText(P("files.sha256"), "0000000000000000000000000000000000000000000000000000000000000000  gone.bin\n");
        var results = await tools.VerifyManifestAsync(R("files.sha256"), null, Ct);
        Assert.Equal([ChecksumStatus.Mismatch, ChecksumStatus.Ok, ChecksumStatus.Missing], results.Select(r => r.Status));
    }

    [Fact, Requirement("F08")]
    public void Uue_xxe_and_base64_round_trip()
    {
        var data = Encoding.UTF8.GetBytes("Hello, RavenCommander! 0123456789 árvíztűrő tükörfúrógép " + new string('z', 100));
        var uue = FileTools.UuEncode(data, "x.txt");
        Assert.StartsWith("begin 644 x.txt\n", uue, StringComparison.Ordinal);
        var (name, decoded) = FileTools.UuDecode(uue);
        Assert.Equal("x.txt", name);
        Assert.Equal(data, decoded);
        Assert.Equal(data, FileTools.UuDecode(FileTools.UuEncode(data, "y", xx: true)).Data);
        Assert.Equal(data, FileTools.Base64Decode(FileTools.Base64Encode(data)));
        var crc = new Crc32();
        crc.Append("123456789"u8);
        Assert.Equal(0xCBF43926u, crc.Value);
    }

    [Fact, Requirement("F08")]
    public void Encoded_files_split_into_parts_and_join_again_ignoring_text_between()
    {
        var data = new byte[1000];
        new Random(5).NextBytes(data);
        foreach (var xx in new[] { false, true })
        {
            var parts = FileTools.SplitEncoded(FileTools.UuEncode(data, "d.bin", xx), 10);
            Assert.Equal(3, parts.Count); // begin + 23 data lines + terminator + end
            // mail programs put text between the parts
            var joined = string.Join("\nsection 2 of 3 of file d.bin < uuencode by Mailer >\n\n", parts);
            Assert.Equal(data, FileTools.UuDecode(joined).Data);
        }
        var b64 = FileTools.SplitEncoded(FileTools.Base64Encode(data), 5);
        Assert.Equal(data, FileTools.Base64Decode(string.Concat(b64)));
        Assert.Single(FileTools.SplitEncoded("a\nb\n", 0));

        Assert.Equal(["d.bin.uue", "d.bin.u02", "d.bin.u03"], Enumerable.Range(1, 3).Select(i => FileTools.PartName("d.bin", ".uue", i)));
        var existing = new HashSet<string> { "d.bin.uue", "d.bin.u02", "d.bin.u03", "d.bin.u05" };
        Assert.Equal(["d.bin.u02", "d.bin.u03"], FileTools.FollowUpParts("d.bin.uue", existing.Contains));
    }
}

/// <summary>Memory measurements are process-wide: these tests run alone, not next to allocating tests.</summary>
[CollectionDefinition(nameof(MemoryMeasurements), DisableParallelization = true)]
public sealed class MemoryMeasurements;

[Collection(nameof(MemoryMeasurements))]
public sealed class ViewerMemoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-mem-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    [Fact, Requirement("V01")]
    public void A_4_GiB_sparse_file_is_paged_without_growing_memory()
    {
        const long size = 4L << 30;
        using (var f = new FileStream(P("huge.bin"), FileMode.CreateNew))
        {
            f.SetLength(size);
            f.Position = size - 6;
            f.Write("tail\n!"u8);
        }
        using var reader = new WindowedFileReader(File.OpenRead(P("huge.bin")), cacheBlocks: 16);
        GC.Collect();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (long o = 0; o < size; o += size / 64)
            reader.ReadHex(o, 40);
        var rows = reader.ReadHex(size - 16, 1);
        Assert.Equal((byte)'!', rows[0].Bytes[^1]);
        var lastLine = reader.LineStart(size - 1, Encoding.UTF8);
        Assert.Equal(size - 1, lastLine);
        Assert.Equal("!", reader.ReadLines(lastLine, 1, Encoding.UTF8)[0].Text);
        GC.Collect();
        var growth = GC.GetTotalMemory(forceFullCollection: true) - before;
        Assert.True(growth < reader.CacheLimit + (8 << 20), $"memory grew by {growth:N0} bytes");
    }
}
