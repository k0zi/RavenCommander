using System.Text;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Text;
using RavenCommander.Core.Tools;

namespace RavenCommander.Core.Tests;

public class FileListsTests
{
    [Fact, Requirement("F09")]
    public void Descriptions_read_quote_and_keep_other_lines()
    {
        var d = Descriptions.Parse("readme.txt Read me first\r\n\"my file.doc\" Contract draft\r\nstrange line without comment\r\n"u8);
        Assert.Equal("Read me first", d.Get("README.TXT"));
        Assert.Equal("Contract draft", d.Get("my file.doc"));
        d.Set("new one.txt", "árvíztűrő");
        d.Rename("readme.txt", "README");
        d.Set("my file.doc", "");
        var text = Encoding.UTF8.GetString(d.ToBytes());
        Assert.Contains("\"new one.txt\" árvíztűrő\r\n", text, StringComparison.Ordinal);
        Assert.Contains("README Read me first\r\n", text, StringComparison.Ordinal);
        Assert.Contains("strange line without comment\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Contract", text, StringComparison.Ordinal);
    }

    [Fact, Requirement("F09")]
    public void File_clipboard_uris_round_trip_raw_names()
    {
        var odd = Location.LocalFromPath("/tmp").Child(FileName.FromBytes([0x61, 0xFF, 0x20, 0x62]));
        var normal = Location.LocalFromPath("/home/x/árvíz #1.txt");
        Assert.Equal("file:///tmp/a%FF%20b", FileClipboard.ToUri(odd));
        Assert.Equal(odd, FileClipboard.FromUri(FileClipboard.ToUri(odd)));
        Assert.Equal(normal, FileClipboard.FromUri(FileClipboard.ToUri(normal)));
        Assert.Equal(normal, FileClipboard.FromUri("file://localhost/home/x/%C3%A1rv%C3%ADz%20%231.txt"));
        Assert.Null(FileClipboard.FromUri("file://otherhost/x"));
        var gnome = FileClipboard.GnomeCopiedFiles([odd, normal], cut: true);
        var (files, cut) = FileClipboard.Parse(gnome);
        Assert.True(cut);
        Assert.Equal([odd, normal], files);
        var (fromList, cut2) = FileClipboard.Parse("# comment\r\n" + FileClipboard.UriList([normal]) + "http://x/y\r\n");
        Assert.False(cut2);
        Assert.Equal([normal], fromList);
    }
}

public sealed class HtmlToMarkdownTests
{
    [Fact, Requirement("V02")]
    public void Html_becomes_readable_markdown()
    {
        const string html = """
            <html><head><title>x</title><style>p{color:red}</style></head><body>
            <h1>Cím &amp; alcím</h1>
            <p>Első <b>vastag</b> és <em>dőlt</em> szöveg, <a href="https://example.com/a b">link</a>.</p>
            <script>alert(1)</script>
            <ul><li>egy</li><li>kettő<ol><li>belső</li></ol></li></ul>
            <pre>  kód
              sor</pre>
            <table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2*3</td></tr></table>
            </body></html>
            """;
        var md = HtmlToMarkdown.Convert(html);
        Assert.Contains("# Cím & alcím\n", md, StringComparison.Ordinal);
        Assert.Contains("Első **vastag** és *dőlt* szöveg, [link](https://example.com/a%20b).", md, StringComparison.Ordinal);
        Assert.DoesNotContain("alert", md, StringComparison.Ordinal);
        Assert.DoesNotContain("color", md, StringComparison.Ordinal);
        Assert.Contains("- egy\n- kettő\n  1. belső", md, StringComparison.Ordinal);
        Assert.Contains("```\n  kód\n", md, StringComparison.Ordinal);
        Assert.Contains("| A | B |\n| --- | --- |\n| 1 | 2\\*3 |", md, StringComparison.Ordinal);
    }
}
