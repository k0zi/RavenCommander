using System.Text;

namespace RavenCommander.Core.Viewer;

/// <summary>One shown line: where it starts in the file, its byte length (without the line break) and its text.</summary>
public readonly record struct TextLine(long Offset, int ByteLength, string Text, bool EndsWithBreak);

/// <summary>Sixteen (or <c>width</c>) bytes of a hex view.</summary>
public readonly record struct HexRow(long Offset, byte[] Bytes);

/// <summary>
/// V01: reads a seekable file through a small block cache, so files of any size (multi-gigabyte, sparse)
/// are paged with constant memory. Lines are found by scanning for the encoding's line break around
/// the requested offset; a line longer than <see cref="MaxLineBytes"/> is cut into pieces.
/// </summary>
[Requirement("V01")]
public sealed class WindowedFileReader : IDisposable
{
    public const int BlockSize = 64 * 1024;
    public const int MaxLineBytes = 16 * 1024;
    private readonly Stream _stream;
    private readonly int _cacheBlocks;
    private readonly LinkedList<(long Index, byte[] Data, int Length)> _cache = new();
    private readonly Dictionary<long, LinkedListNode<(long Index, byte[] Data, int Length)>> _byIndex = [];

    public WindowedFileReader(Stream stream, int cacheBlocks = 32)
    {
        if (!stream.CanSeek)
            throw new ArgumentException("The viewer needs a seekable stream.", nameof(stream));
        _stream = stream;
        _cacheBlocks = Math.Max(2, cacheBlocks);
        Length = stream.Length;
    }

    public long Length { get; private set; }

    /// <summary>Bytes the cache holds at most (the memory bound).</summary>
    public long CacheLimit => (long)_cacheBlocks * BlockSize;

    /// <summary>Tail following: picks up a grown (or truncated) file; cached blocks at the old end are dropped.</summary>
    public void Refresh()
    {
        var length = _stream.Length;
        if (length == Length)
            return;
        var lastBlock = Math.Min(Length, length) / BlockSize;
        foreach (var index in _byIndex.Keys.Where(i => i >= lastBlock).ToList())
        {
            _cache.Remove(_byIndex[index]);
            _byIndex.Remove(index);
        }
        Length = length;
    }

    /// <summary>Copies bytes from <paramref name="offset"/>; returns how many were available.</summary>
    public int Read(long offset, Span<byte> destination)
    {
        var done = 0;
        while (done < destination.Length && offset + done < Length)
        {
            var position = offset + done;
            var block = Block(position / BlockSize);
            var inBlock = (int)(position % BlockSize);
            var n = Math.Min(destination.Length - done, block.Length - inBlock);
            if (n <= 0)
                break;
            block.Data.AsSpan(inBlock, n).CopyTo(destination[done..]);
            done += n;
        }
        return done;
    }

    public byte ReadByte(long offset)
    {
        Span<byte> one = stackalloc byte[1];
        return Read(offset, one) == 1 ? one[0] : (byte)0;
    }

    private (byte[] Data, int Length) Block(long index)
    {
        if (_byIndex.TryGetValue(index, out var node))
        {
            _cache.Remove(node);
            _cache.AddFirst(node);
            return (node.Value.Data, node.Value.Length);
        }
        byte[] data;
        if (_cache.Count >= _cacheBlocks)
        {
            var last = _cache.Last!;
            _cache.RemoveLast();
            _byIndex.Remove(last.Value.Index);
            data = last.Value.Data; // reuse the buffer: no growth while paging
        }
        else
        {
            data = new byte[BlockSize];
        }
        _stream.Position = index * BlockSize;
        var length = _stream.ReadAtLeast(data, BlockSize, throwOnEndOfStream: false);
        _byIndex[index] = _cache.AddFirst((index, data, length));
        return (data, length);
    }

    // ---- text ----

    /// <summary>Bytes of a line break in <paramref name="encoding"/> ("\n" as 1 or 2 bytes).</summary>
    private static byte[] Newline(Encoding encoding) => encoding.GetBytes("\n");

    private static int Unit(Encoding encoding) => Newline(encoding).Length;

    private bool IsNewlineAt(long offset, byte[] newline)
    {
        if (offset < 0 || offset + newline.Length > Length)
            return false;
        for (var i = 0; i < newline.Length; i++)
            if (ReadByte(offset + i) != newline[i])
                return false;
        return true;
    }

    /// <summary>Start of the line containing <paramref name="offset"/> (searching back at most <see cref="MaxLineBytes"/>).</summary>
    public long LineStart(long offset, Encoding encoding)
    {
        var newline = Newline(encoding);
        var unit = newline.Length;
        offset = Math.Clamp(offset, 0, Length);
        offset -= offset % unit;
        var limit = Math.Max(0, offset - MaxLineBytes);
        for (var p = offset - unit; p >= limit; p -= unit)
            if (IsNewlineAt(p, newline))
                return p + unit;
        return offset - limit >= MaxLineBytes ? AlignChar(offset, encoding) : limit;
    }

    /// <summary>Start of the line before the one starting at <paramref name="lineStart"/>.</summary>
    public long PreviousLineStart(long lineStart, Encoding encoding)
    {
        if (lineStart <= 0)
            return 0;
        var unit = Unit(encoding);
        var start = LineStart(lineStart - unit, encoding);
        // a long line was cut into pieces: step back one piece
        return lineStart - start > MaxLineBytes ? AlignChar(lineStart - MaxLineBytes, encoding) : start;
    }

    /// <summary>Moves a UTF-8 offset off continuation bytes (and keeps UTF-16 even), so decoding starts on a character.</summary>
    public long AlignChar(long offset, Encoding encoding)
    {
        if (encoding is UnicodeEncoding)
            return offset - offset % 2;
        if (encoding is UTF8Encoding)
            for (var k = 0; k < 3 && offset < Length && (ReadByte(offset) & 0xC0) == 0x80; k++)
                offset++;
        return offset;
    }

    /// <summary>Up to <paramref name="count"/> lines from a line start.</summary>
    public IReadOnlyList<TextLine> ReadLines(long offset, int count, Encoding encoding)
    {
        var newline = Newline(encoding);
        var unit = newline.Length;
        var lines = new List<TextLine>(count);
        var buffer = new byte[MaxLineBytes + unit];
        while (lines.Count < count && offset < Length)
        {
            var n = Read(offset, buffer);
            var end = -1;
            for (var i = 0; i + unit <= n && i < MaxLineBytes + unit; i += unit)
                if (buffer.AsSpan(i, unit).SequenceEqual(newline))
                {
                    end = i;
                    break;
                }
            var length = end >= 0 ? end : Math.Min(n, MaxLineBytes);
            if (end < 0 && length == MaxLineBytes && encoding is UTF8Encoding)
                while (length > 0 && length > MaxLineBytes - 3 && (buffer[length] & 0xC0) == 0x80)
                    length--; // do not cut a character in two
            var text = encoding.GetString(buffer, 0, length).TrimEnd('\r');
            lines.Add(new TextLine(offset, length, Printable(text), end >= 0));
            offset += length + (end >= 0 ? unit : 0);
        }
        return lines;
    }

    /// <summary>Control characters (other than tab) are shown as dots, as TC and MC do.</summary>
    private static string Printable(string text)
    {
        if (!text.Any(c => c < ' ' && c != '\t'))
            return text;
        return string.Create(text.Length, text, static (span, t) =>
        {
            for (var i = 0; i < t.Length; i++)
                span[i] = t[i] < ' ' && t[i] != '\t' ? '·' : t[i];
        });
    }

    /// <summary>Offset of a 1-based line number, counting from the start (or from a known line).</summary>
    public long? OffsetOfLine(int line, Encoding encoding, CancellationToken cancellationToken = default)
    {
        if (line <= 1)
            return 0;
        var newline = Newline(encoding);
        var unit = newline.Length;
        var current = 1;
        var buffer = new byte[BlockSize];
        for (long offset = 0; offset < Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var n = Read(offset, buffer);
            n -= n % unit;
            for (var i = 0; i < n; i += unit)
            {
                if (!buffer.AsSpan(i, unit).SequenceEqual(newline))
                    continue;
                if (++current == line)
                    return offset + i + unit;
            }
            if (n == 0)
                break;
            offset += n;
        }
        return null;
    }

    // ---- hex ----

    public IReadOnlyList<HexRow> ReadHex(long offset, int rows, int width = 16)
    {
        offset -= offset % width;
        var result = new List<HexRow>(rows);
        for (var r = 0; r < rows && offset < Length; r++, offset += width)
        {
            var bytes = new byte[(int)Math.Min(width, Length - offset)];
            Read(offset, bytes);
            result.Add(new HexRow(offset, bytes));
        }
        return result;
    }

    // ---- search ----

    /// <summary>
    /// Finds text (case-insensitive unless asked) from <paramref name="from"/> forward, or backward before it;
    /// returns the byte offset of the match. Decodes windows that overlap by the needle's length.
    /// </summary>
    public long? FindText(string needle, long from, Encoding encoding, bool caseSensitive, bool backward = false, CancellationToken cancellationToken = default)
    {
        if (needle.Length == 0)
            return null;
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.CurrentCultureIgnoreCase;
        var overlap = encoding.GetMaxByteCount(needle.Length);
        var buffer = new byte[BlockSize + overlap];
        if (!backward)
        {
            for (var start = AlignChar(Math.Max(0, from), encoding); start < Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var n = Read(start, buffer);
                var text = encoding.GetString(buffer, 0, n);
                var at = text.IndexOf(needle, comparison);
                if (at >= 0)
                    return start + encoding.GetByteCount(text.AsSpan(0, at));
                if (n < buffer.Length)
                    return null;
                start = AlignChar(start + BlockSize, encoding);
            }
            return null;
        }
        for (var end = Math.Min(from, Length); end > 0;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = AlignChar(Math.Max(0, end - BlockSize - overlap), encoding);
            var n = Read(start, buffer.AsSpan(0, (int)(end - start)));
            var text = encoding.GetString(buffer, 0, n);
            for (var at = text.LastIndexOf(needle, comparison); at >= 0; at = at > 0 ? text.LastIndexOf(needle, at - 1, comparison) : -1)
            {
                var offset = start + encoding.GetByteCount(text.AsSpan(0, at));
                if (offset < from)
                    return offset;
            }
            if (start == 0)
                return null;
            end = start + overlap;
        }
        return null;
    }

    /// <summary>Byte pattern search forward from <paramref name="from"/>.</summary>
    public long? FindBytes(byte[] pattern, long from, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[BlockSize + pattern.Length];
        for (var start = Math.Max(0, from); start < Length; start += BlockSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var n = Read(start, buffer);
            var at = buffer.AsSpan(0, n).IndexOf(pattern);
            if (at >= 0)
                return start + at;
            if (n < buffer.Length)
                return null;
        }
        return null;
    }

    public void Dispose() => _stream.Dispose();
}
