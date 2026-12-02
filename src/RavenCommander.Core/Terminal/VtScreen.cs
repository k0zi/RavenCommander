using System.Globalization;
using System.Text;

namespace RavenCommander.Core.Terminal;

[Flags]
public enum CellStyle : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Inverse = 8,
    Dim = 16,
}

/// <summary>A screen cell: character and colors (-1 = default, 0–255 palette, ≥ 0x1000000 = 24-bit RGB + flag).</summary>
public struct Cell
{
    public char Char;
    /// <summary>The low surrogate when a pair shares the cell (private use planes, see <see cref="VtScreen"/>); otherwise '\0'.</summary>
    public char Low;
    public int Foreground;
    public int Background;
    public CellStyle Style;

    public static Cell Blank(int bg = -1) => new() { Char = ' ', Foreground = -1, Background = bg };
}

/// <summary>
/// U03: the screen of a VT100/xterm compatible terminal: a grid of cells with a cursor, scroll region,
/// alternate screen, scrollback, SGR colors (16, 256, 24-bit) and the usual cursor and erase sequences.
/// OSC 0/2 set the title, OSC 7 reports the shell's directory (used to follow it in the panels).
/// Private use characters of the planes 15–16 (Nerd Font icons) take one cell, as programs count them.
/// Input is UTF-8 bytes as the pty delivers them; partial sequences continue with the next chunk.
/// </summary>
[Requirement("U03")]
public sealed class VtScreen
{
    public const int MaxScrollback = 5000;

    private Cell[][] _main;
    private Cell[][]? _alternate;
    private Cell[][] _cells;
    private readonly List<Cell[]> _scrollback = [];
    private readonly Decoder _utf8 = new UTF8Encoding(false).GetDecoder();
    private readonly char[] _chars = new char[64 * 1024];
    private int _savedRow, _savedColumn;
    private int _top, _bottom; // scroll region, inclusive
    private int _fg = -1, _bg = -1;
    private CellStyle _style;
    private bool _wrapPending;
    private char _highSurrogate; // of a private use character, until its other half arrives
    private bool _autoWrap = true;
    private bool _originMode;

    // parser
    private enum State { Ground, Escape, Csi, Osc, OscEscape, Charset }
    private State _state;
    private readonly StringBuilder _params = new();
    private readonly StringBuilder _osc = new();
    private char _csiPrefix;

    public VtScreen(int columns, int rows)
    {
        Columns = Math.Max(2, columns);
        Rows = Math.Max(2, rows);
        _main = NewGrid(Columns, Rows);
        _cells = _main;
        _bottom = Rows - 1;
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public int CursorRow { get; private set; }
    public int CursorColumn { get; private set; }
    public bool CursorVisible { get; private set; } = true;
    public bool IsAlternateScreen => _alternate != null && ReferenceEquals(_cells, _alternate);
    /// <summary>Application cursor keys (DECCKM): arrows send ESC O A instead of ESC [ A.</summary>
    public bool ApplicationCursorKeys { get; private set; }
    public bool BracketedPaste { get; private set; }
    public string Title { get; private set; } = string.Empty;
    /// <summary>The shell's working directory from OSC 7 ("file://host/path"), or null.</summary>
    public string? WorkingDirectory { get; private set; }
    public IReadOnlyList<Cell[]> Scrollback => _scrollback;

    public event Action? Changed;
    public event Action<string>? DirectoryChanged;
    public event Action<string>? TitleChanged;
    public event Action? Bell;
    /// <summary>Answers the terminal must send back (cursor position reports, device attributes).</summary>
    public event Action<string>? Reply;

    public Cell this[int row, int column] => _cells[row][column];

    private static Cell[][] NewGrid(int columns, int rows)
    {
        var grid = new Cell[rows][];
        for (var r = 0; r < rows; r++)
            grid[r] = NewLine(columns);
        return grid;
    }

    private static Cell[] NewLine(int columns, int bg = -1)
    {
        var line = new Cell[columns];
        Array.Fill(line, Cell.Blank(bg));
        return line;
    }

    /// <summary>The text of a row (trailing spaces removed).</summary>
    public string RowText(int row)
    {
        var text = new StringBuilder(Columns);
        foreach (var cell in _cells[row])
        {
            text.Append(cell.Char);
            if (cell.Low != '\0')
                text.Append(cell.Low);
        }
        return text.ToString().TrimEnd();
    }

    /// <summary>All visible text, one line per row.</summary>
    public string Text => string.Join('\n', Enumerable.Range(0, Rows).Select(RowText)).TrimEnd('\n');

    public void Resize(int columns, int rows)
    {
        columns = Math.Max(2, columns);
        rows = Math.Max(2, rows);
        if (columns == Columns && rows == Rows)
            return;
        Cell[][] Fit(Cell[][] grid)
        {
            var result = NewGrid(columns, rows);
            // keep the bottom rows (where the prompt is)
            var shift = Math.Max(0, CursorRow + 1 - rows);
            for (var r = 0; r < rows && r + shift < grid.Length; r++)
                Array.Copy(grid[r + shift], result[r], Math.Min(columns, grid[r + shift].Length));
            return result;
        }
        var alternateActive = IsAlternateScreen;
        _main = Fit(_main);
        if (_alternate != null)
            _alternate = Fit(_alternate);
        _cells = alternateActive && _alternate != null ? _alternate : _main;
        CursorRow = Math.Min(Math.Max(0, CursorRow - Math.Max(0, CursorRow + 1 - rows)), rows - 1);
        CursorColumn = Math.Min(CursorColumn, columns - 1);
        Columns = columns;
        Rows = rows;
        _top = 0;
        _bottom = rows - 1;
        _wrapPending = false;
        Changed?.Invoke();
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            var take = Math.Min(data.Length, _chars.Length / 2);
            var count = _utf8.GetChars(data[..take], _chars, flush: false);
            for (var i = 0; i < count; i++)
                Process(_chars[i]);
            data = data[take..];
        }
        Changed?.Invoke();
    }

    public void Feed(string text) => Feed(Encoding.UTF8.GetBytes(text));

    private void Process(char c)
    {
        switch (_state)
        {
            case State.Ground:
                Ground(c);
                break;
            case State.Escape:
                Escape(c);
                break;
            case State.Csi:
                if (c is >= '0' and <= '9' or ';' or ':')
                    _params.Append(c);
                else if (c is '?' or '>' or '!' or '=' && _params.Length == 0)
                    _csiPrefix = c;
                else if (c is >= ' ' and <= '/')
                    _params.Append(c); // intermediate bytes: kept, mostly ignored
                else if (c >= '@')
                {
                    _state = State.Ground;
                    Csi(c);
                }
                break;
            case State.Osc:
                if (c == '\a')
                    EndOsc();
                else if (c == '\x1b')
                    _state = State.OscEscape;
                else if (_osc.Length < 4096)
                    _osc.Append(c);
                break;
            case State.OscEscape:
                if (c == '\\')
                    EndOsc();
                else
                {
                    _state = State.Escape;
                    Escape(c);
                }
                break;
            case State.Charset:
                _state = State.Ground; // character set designation: ignored (UTF-8 everywhere)
                break;
        }
    }

    private void Ground(char c)
    {
        switch (c)
        {
            case '\x1b':
                _state = State.Escape;
                return;
            case '\r':
                CursorColumn = 0;
                _wrapPending = false;
                return;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                return;
            case '\b':
                if (CursorColumn > 0)
                    CursorColumn--;
                _wrapPending = false;
                return;
            case '\t':
                CursorColumn = Math.Min(Columns - 1, (CursorColumn / 8 + 1) * 8);
                return;
            case '\a':
                Bell?.Invoke();
                return;
            case < ' ' or '\x7f':
                return;
            case >= '\uDB80' and <= '\uDBFF': // high surrogates of U+F0000 and above
                _highSurrogate = c;
                return;
        }
        var low = '\0';
        if (_highSurrogate != '\0')
        {
            if (char.IsLowSurrogate(c))
                (c, low) = (_highSurrogate, c);
            _highSurrogate = '\0';
        }
        if (_wrapPending)
        {
            CursorColumn = 0;
            LineFeed();
            _wrapPending = false;
        }
        _cells[CursorRow][CursorColumn] = new Cell { Char = c, Low = low, Foreground = _fg, Background = _bg, Style = _style };
        if (CursorColumn == Columns - 1)
            _wrapPending = _autoWrap;
        else
            CursorColumn++;
    }

    private void Escape(char c)
    {
        _state = State.Ground;
        switch (c)
        {
            case '[':
                _params.Clear();
                _csiPrefix = '\0';
                _state = State.Csi;
                break;
            case ']':
                _osc.Clear();
                _state = State.Osc;
                break;
            case '(' or ')' or '*' or '+':
                _state = State.Charset;
                break;
            case '7':
                (_savedRow, _savedColumn) = (CursorRow, CursorColumn);
                break;
            case '8':
                (CursorRow, CursorColumn) = (_savedRow, _savedColumn);
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                CursorColumn = 0;
                LineFeed();
                break;
            case 'M':
                ReverseLineFeed();
                break;
            case 'c':
                Reset();
                break;
        }
    }

    private void Reset()
    {
        _cells = _main = NewGrid(Columns, Rows);
        _alternate = null;
        CursorRow = CursorColumn = 0;
        _top = 0;
        _bottom = Rows - 1;
        _fg = _bg = -1;
        _style = CellStyle.None;
        _autoWrap = true;
        _originMode = false;
    }

    private void LineFeed()
    {
        if (CursorRow == _bottom)
            ScrollUp(1);
        else if (CursorRow < Rows - 1)
            CursorRow++;
    }

    private void ReverseLineFeed()
    {
        if (CursorRow == _top)
            ScrollDown(1);
        else if (CursorRow > 0)
            CursorRow--;
    }

    private void ScrollUp(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var leaving = _cells[_top];
            if (_top == 0 && !IsAlternateScreen)
            {
                _scrollback.Add(leaving);
                if (_scrollback.Count > MaxScrollback)
                    _scrollback.RemoveAt(0);
            }
            for (var r = _top; r < _bottom; r++)
                _cells[r] = _cells[r + 1];
            _cells[_bottom] = NewLine(Columns, _bg);
        }
    }

    private void ScrollDown(int count)
    {
        for (var i = 0; i < count; i++)
        {
            for (var r = _bottom; r > _top; r--)
                _cells[r] = _cells[r - 1];
            _cells[_top] = NewLine(Columns, _bg);
        }
    }

    private int[] Params(int fallback)
    {
        var text = _params.ToString().TrimEnd(' ', '!', '"', '$', '\'');
        if (text.Length == 0)
            return [fallback];
        return [.. text.Split(';').Select(p => int.TryParse(p.Split(':')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : fallback)];
    }

    private void Csi(char final)
    {
        var p = Params(0);
        int P(int i, int d = 1) => i < p.Length && p[i] > 0 ? p[i] : d;
        if (_csiPrefix == '?')
        {
            if (final is 'h' or 'l')
                foreach (var mode in p)
                    PrivateMode(mode, final == 'h');
            return;
        }
        if (_csiPrefix == '>')
        {
            if (final == 'c')
                Reply?.Invoke("\x1b[>0;0;0c");
            return;
        }
        _wrapPending = false;
        switch (final)
        {
            case 'A': CursorRow = Math.Max(_originMode ? _top : 0, CursorRow - P(0)); break;
            case 'B': CursorRow = Math.Min(_originMode ? _bottom : Rows - 1, CursorRow + P(0)); break;
            case 'C': CursorColumn = Math.Min(Columns - 1, CursorColumn + P(0)); break;
            case 'D': CursorColumn = Math.Max(0, CursorColumn - P(0)); break;
            case 'E': CursorRow = Math.Min(Rows - 1, CursorRow + P(0)); CursorColumn = 0; break;
            case 'F': CursorRow = Math.Max(0, CursorRow - P(0)); CursorColumn = 0; break;
            case 'G': case '`': CursorColumn = Math.Clamp(P(0) - 1, 0, Columns - 1); break;
            case 'd': CursorRow = Math.Clamp(P(0) - 1 + (_originMode ? _top : 0), 0, Rows - 1); break;
            case 'H':
            case 'f':
                CursorRow = Math.Clamp(P(0) - 1 + (_originMode ? _top : 0), 0, Rows - 1);
                CursorColumn = Math.Clamp(P(1) - 1, 0, Columns - 1);
                break;
            case 'J': EraseDisplay(p[0]); break;
            case 'K': EraseLine(p[0]); break;
            case 'L': InsertLines(P(0)); break;
            case 'M': DeleteLines(P(0)); break;
            case '@': InsertChars(P(0)); break;
            case 'P': DeleteChars(P(0)); break;
            case 'X': EraseChars(P(0)); break;
            case 'S': ScrollUp(P(0)); break;
            case 'T': ScrollDown(P(0)); break;
            case 'm': Sgr(p); break;
            case 'r':
                _top = Math.Clamp(P(0) - 1, 0, Rows - 1);
                _bottom = Math.Clamp(P(1, Rows) - 1, _top, Rows - 1);
                CursorRow = _originMode ? _top : 0;
                CursorColumn = 0;
                break;
            case 's': (_savedRow, _savedColumn) = (CursorRow, CursorColumn); break;
            case 'u': (CursorRow, CursorColumn) = (_savedRow, _savedColumn); break;
            case 'n':
                if (p[0] == 6)
                    Reply?.Invoke(string.Create(CultureInfo.InvariantCulture, $"\x1b[{CursorRow + 1};{CursorColumn + 1}R"));
                else if (p[0] == 5)
                    Reply?.Invoke("\x1b[0n");
                break;
            case 'c': Reply?.Invoke("\x1b[?62;22c"); break;
        }
    }

    private void PrivateMode(int mode, bool on)
    {
        switch (mode)
        {
            case 1: ApplicationCursorKeys = on; break;
            case 6: _originMode = on; break;
            case 7: _autoWrap = on; break;
            case 25: CursorVisible = on; break;
            case 2004: BracketedPaste = on; break;
            case 47:
            case 1047:
            case 1049:
                if (on && !IsAlternateScreen)
                {
                    if (mode == 1049)
                        (_savedRow, _savedColumn) = (CursorRow, CursorColumn);
                    _alternate = NewGrid(Columns, Rows);
                    _cells = _alternate;
                    CursorRow = CursorColumn = 0;
                }
                else if (!on && IsAlternateScreen)
                {
                    _cells = _main;
                    _alternate = null;
                    if (mode == 1049)
                        (CursorRow, CursorColumn) = (_savedRow, _savedColumn);
                }
                _top = 0;
                _bottom = Rows - 1;
                break;
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var r = CursorRow + 1; r < Rows; r++)
                    _cells[r] = NewLine(Columns, _bg);
                break;
            case 1:
                EraseLine(1);
                for (var r = 0; r < CursorRow; r++)
                    _cells[r] = NewLine(Columns, _bg);
                break;
            case 2:
            case 3:
                for (var r = 0; r < Rows; r++)
                    _cells[r] = NewLine(Columns, _bg);
                if (mode == 3)
                    _scrollback.Clear();
                break;
        }
    }

    private void EraseLine(int mode)
    {
        var line = _cells[CursorRow];
        var (from, to) = mode switch { 0 => (CursorColumn, Columns), 1 => (0, CursorColumn + 1), _ => (0, Columns) };
        for (var c = from; c < to; c++)
            line[c] = Cell.Blank(_bg);
    }

    private void EraseChars(int n)
    {
        for (var c = CursorColumn; c < Math.Min(Columns, CursorColumn + n); c++)
            _cells[CursorRow][c] = Cell.Blank(_bg);
    }

    private void InsertChars(int n)
    {
        var line = _cells[CursorRow];
        n = Math.Min(n, Columns - CursorColumn);
        Array.Copy(line, CursorColumn, line, CursorColumn + n, Columns - CursorColumn - n);
        for (var c = CursorColumn; c < CursorColumn + n; c++)
            line[c] = Cell.Blank(_bg);
    }

    private void DeleteChars(int n)
    {
        var line = _cells[CursorRow];
        n = Math.Min(n, Columns - CursorColumn);
        Array.Copy(line, CursorColumn + n, line, CursorColumn, Columns - CursorColumn - n);
        for (var c = Columns - n; c < Columns; c++)
            line[c] = Cell.Blank(_bg);
    }

    private void InsertLines(int n)
    {
        if (CursorRow < _top || CursorRow > _bottom)
            return;
        var top = _top;
        _top = CursorRow;
        ScrollDown(Math.Min(n, _bottom - CursorRow + 1));
        _top = top;
    }

    private void DeleteLines(int n)
    {
        if (CursorRow < _top || CursorRow > _bottom)
            return;
        var top = _top;
        _top = CursorRow;
        for (var i = 0; i < Math.Min(n, _bottom - CursorRow + 1); i++)
        {
            for (var r = _top; r < _bottom; r++)
                _cells[r] = _cells[r + 1];
            _cells[_bottom] = NewLine(Columns, _bg);
        }
        _top = top;
    }

    private void Sgr(int[] p)
    {
        for (var i = 0; i < p.Length; i++)
        {
            var v = p[i];
            switch (v)
            {
                case 0: _fg = _bg = -1; _style = CellStyle.None; break;
                case 1: _style |= CellStyle.Bold; break;
                case 2: _style |= CellStyle.Dim; break;
                case 3: _style |= CellStyle.Italic; break;
                case 4: _style |= CellStyle.Underline; break;
                case 7: _style |= CellStyle.Inverse; break;
                case 22: _style &= ~(CellStyle.Bold | CellStyle.Dim); break;
                case 23: _style &= ~CellStyle.Italic; break;
                case 24: _style &= ~CellStyle.Underline; break;
                case 27: _style &= ~CellStyle.Inverse; break;
                case >= 30 and <= 37: _fg = v - 30; break;
                case 39: _fg = -1; break;
                case >= 40 and <= 47: _bg = v - 40; break;
                case 49: _bg = -1; break;
                case >= 90 and <= 97: _fg = v - 90 + 8; break;
                case >= 100 and <= 107: _bg = v - 100 + 8; break;
                case 38 or 48:
                    int color;
                    if (i + 2 < p.Length && p[i + 1] == 5)
                    {
                        color = Math.Clamp(p[i + 2], 0, 255);
                        i += 2;
                    }
                    else if (i + 4 < p.Length && p[i + 1] == 2)
                    {
                        color = 0x1000000 | (p[i + 2] & 0xFF) << 16 | (p[i + 3] & 0xFF) << 8 | (p[i + 4] & 0xFF);
                        i += 4;
                    }
                    else
                        break;
                    if (v == 38)
                        _fg = color;
                    else
                        _bg = color;
                    break;
            }
        }
    }

    private void EndOsc()
    {
        _state = State.Ground;
        var text = _osc.ToString();
        var semicolon = text.IndexOf(';', StringComparison.Ordinal);
        if (semicolon < 0)
            return;
        var code = text[..semicolon];
        var value = text[(semicolon + 1)..];
        switch (code)
        {
            case "0":
            case "2":
                Title = value;
                TitleChanged?.Invoke(value);
                break;
            case "7":
                // file://host/path (percent-encoded)
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "file")
                {
                    WorkingDirectory = Uri.UnescapeDataString(uri.AbsolutePath);
                    DirectoryChanged?.Invoke(WorkingDirectory);
                }
                break;
        }
    }

    // ---- keys ----

    /// <summary>The bytes a key sends (arrows, function keys, ...); null for keys that produce text input instead.</summary>
    public string? KeySequence(string key, bool ctrl, bool alt, bool shift)
    {
        var mod = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
        string Cursor(char c) => mod > 1 ? $"\x1b[1;{mod}{c}" : ApplicationCursorKeys ? $"\x1bO{c}" : $"\x1b[{c}";
        string Tilde(int n) => mod > 1 ? $"\x1b[{n};{mod}~" : $"\x1b[{n}~";
        var seq = key switch
        {
            "Up" => Cursor('A'),
            "Down" => Cursor('B'),
            "Right" => Cursor('C'),
            "Left" => Cursor('D'),
            "Home" => Cursor('H'),
            "End" => Cursor('F'),
            "Insert" => Tilde(2),
            "Delete" => Tilde(3),
            "PageUp" => Tilde(5),
            "PageDown" => Tilde(6),
            "F1" => mod > 1 ? $"\x1b[1;{mod}P" : "\x1bOP",
            "F2" => mod > 1 ? $"\x1b[1;{mod}Q" : "\x1bOQ",
            "F3" => mod > 1 ? $"\x1b[1;{mod}R" : "\x1bOR",
            "F4" => mod > 1 ? $"\x1b[1;{mod}S" : "\x1bOS",
            "F5" => Tilde(15),
            "F6" => Tilde(17),
            "F7" => Tilde(18),
            "F8" => Tilde(19),
            "F9" => Tilde(20),
            "F10" => Tilde(21),
            "F11" => Tilde(23),
            "F12" => Tilde(24),
            "Enter" => "\r",
            "Backspace" => ctrl ? "\b" : "\x7f",
            "Tab" => shift ? "\x1b[Z" : "\t",
            "Escape" => "\x1b",
            _ => null,
        };
        if (seq != null)
            return alt && seq.Length == 1 ? "\x1b" + seq : seq;
        // Ctrl+letter → control character; Alt+key → ESC prefix
        if (key.Length == 1 && ctrl)
        {
            var c = char.ToUpperInvariant(key[0]);
            if (c is >= 'A' and <= 'Z')
                return (alt ? "\x1b" : string.Empty) + (char)(c - 'A' + 1);
            return c switch { ' ' or '2' => "\0", '[' or '3' => "\x1b", '\\' or '4' => "\x1c", ']' or '5' => "\x1d", _ => null };
        }
        if (key.Length == 1 && alt)
            return "\x1b" + (shift ? key : key.ToLowerInvariant());
        return null;
    }
}
