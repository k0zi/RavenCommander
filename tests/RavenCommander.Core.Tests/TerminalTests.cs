using RavenCommander.Core.Commands;
using RavenCommander.Core.Terminal;

namespace RavenCommander.Core.Tests;

public class TerminalTests
{
    [Fact, Requirement("U03")]
    public void Text_wraps_scrolls_and_keeps_scrollback()
    {
        var s = new VtScreen(10, 3);
        s.Feed("hello\r\nworld\r\n0123456789AB");
        Assert.Equal(["world", "0123456789", "AB"], Enumerable.Range(0, 3).Select(s.RowText));
        Assert.Equal("hello", new string(s.Scrollback[0].Select(c => c.Char).ToArray()).TrimEnd());
        Assert.Equal((2, 2), (s.CursorRow, s.CursorColumn));
    }

    [Fact, Requirement("U03")]
    public void Cursor_erase_insert_and_utf8_split_across_chunks()
    {
        var s = new VtScreen(20, 5);
        s.Feed("abcdef\x1b[3D\x1b[K");      // back 3, erase to end
        Assert.Equal("abc", s.RowText(0));
        s.Feed("\x1b[2;5Hx\x1b[1@y");      // move, write, insert a blank, write
        Assert.Equal("    xy", s.RowText(1)[..6]);
        s.Feed("\x1b[2J\x1b[H");
        Assert.Equal(string.Empty, s.Text);
        var bytes = "árvíz"u8.ToArray();
        s.Feed(bytes.AsSpan(0, 1));      // "á" split in the middle
        s.Feed(bytes.AsSpan(1));
        Assert.Equal("árvíz", s.RowText(0));
    }

    [Fact, Requirement("U03")]
    public void Nerd_font_icons_take_one_cell_also_beyond_the_basic_plane()
    {
        var s = new VtScreen(20, 5);
        s.Feed("\uE0B0a\U000F0737b");
        Assert.Equal((0, 4), (s.CursorRow, s.CursorColumn));
        Assert.Equal('b', s[0, 3].Char);
        Assert.Equal("\uE0B0a\U000F0737b", s.RowText(0));
        s.Feed("\x1b[1;3Hx"); // overwriting the icon removes both halves
        Assert.Equal("\uE0B0axb", s.RowText(0));
    }

    [Fact, Requirement("U03")]
    public void Colors_alternate_screen_scroll_region_and_osc()
    {
        var s = new VtScreen(20, 6);
        string? dir = null;
        s.DirectoryChanged += d => dir = d;
        s.Feed("\x1b[1;31mR\x1b[38;5;123mX\x1b[38;2;1;2;3mY\x1b[0mz");
        Assert.Equal(1, s[0, 0].Foreground);
        Assert.True(s[0, 0].Style.HasFlag(CellStyle.Bold));
        Assert.Equal(123, s[0, 1].Foreground);
        Assert.Equal(0x1010203, s[0, 2].Foreground);
        Assert.Equal(-1, s[0, 3].Foreground);

        s.Feed("\x1b[?1049h\x1b[Hfull screen app");
        Assert.True(s.IsAlternateScreen);
        s.Feed("\x1b[?1049l");
        Assert.False(s.IsAlternateScreen);
        Assert.Equal("RXYz", s.RowText(0)); // the main screen came back

        s.Feed("\x1b]0;my title\a\x1b]7;file://host/tmp/a%20b\x1b\\");
        Assert.Equal("my title", s.Title);
        Assert.Equal("/tmp/a b", dir);

        s.Feed("\x1b[2;4r\x1b[2H1\r\n2\r\n3\r\n4"); // region rows 2–4: scrolling stays inside it
        Assert.Equal("RXYz", s.RowText(0));
        Assert.Equal(["2", "3", "4"], new[] { s.RowText(1), s.RowText(2), s.RowText(3) });
    }

    [Fact, Requirement("U03")]
    public void Keys_and_reports()
    {
        var s = new VtScreen(10, 5);
        Assert.Equal("\x1b[A", s.KeySequence("Up", false, false, false));
        Assert.Equal("\x1b[1;5C", s.KeySequence("Right", true, false, false));
        Assert.Equal("\x03", s.KeySequence("C", true, false, false));
        Assert.Equal("\x1bx", s.KeySequence("X", false, true, false));
        Assert.Null(s.KeySequence("A", false, false, false)); // plain text comes from text input
        s.Feed("\x1b[?1h");
        Assert.Equal("\x1bOA", s.KeySequence("Up", false, false, false));
        string? reply = null;
        s.Reply += r => reply = r;
        s.Feed("\x1b[3;4H\x1b[6n");
        Assert.Equal("\x1b[3;4R", reply);
    }

    [Fact, Requirement("U01")]
    public void Chords_wait_for_their_second_key()
    {
        var map = new KeyMap("mc", [new("Ctrl+X C", "file.properties", "panel"), new("Ctrl+X Ctrl+S", "file.editLink", "panel"), new("F5", "file.copy", "panel")]);
        var tracker = new KeySequenceTracker(map);
        Assert.Equal(KeyResolution.Pending, tracker.Feed("ctrl+x", "panel").Result);
        Assert.Equal("Ctrl+X", tracker.Pending);
        Assert.Equal((KeyResolution.Command, "file.properties"), tracker.Feed("C", "panel"));
        tracker.Feed("Ctrl+X", "panel");
        Assert.Equal((KeyResolution.Command, "file.editLink"), tracker.Feed("Ctrl+S", "panel"));
        tracker.Feed("Ctrl+X", "panel");
        Assert.Equal(KeyResolution.Pending, tracker.Feed("Q", "panel").Result); // unknown second key: swallowed
        Assert.Null(tracker.Pending);
        Assert.Equal((KeyResolution.Command, "file.copy"), tracker.Feed("F5", "panel"));
        Assert.Equal(KeyResolution.None, tracker.Feed("F12", "panel").Result);
        Assert.Equal(["Ctrl+X C"], map.GesturesOf("file.properties"));
        map.Remove("ctrl+x c", "panel");
        Assert.Empty(map.GesturesOf("file.properties"));
    }
}
