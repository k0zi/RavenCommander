using RavenCommander.Core.Localization;
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RavenCommander.Core.Text;

namespace RavenCommander.Core.Search;

/// <summary>Result of looking for content in one file.</summary>
public readonly record struct ContentMatch(bool Found, int? LineNumber = null, string? LineText = null, long? ByteOffset = null);

/// <summary>
/// S02: finds text (plain, whole word, regex) or a byte pattern in a stream, reading it in blocks so
/// large and binary files take constant memory. A text match may span blocks up to
/// <see cref="RegexOverlap"/> characters (regex) or the needle's length (plain text).
/// </summary>
[Requirement("S02")]
public sealed class ContentMatcher
{
    public const int BlockSize = 64 * 1024;
    public const int RegexOverlap = 4096;
    private const int MaxExcerpt = 200;

    private readonly ContentQuery _query;
    private readonly Regex? _regex;
    private readonly byte[]? _bytes;
    private readonly Encoding? _encoding;

    public ContentMatcher(ContentQuery query)
    {
        _query = query;
        switch (query.Mode)
        {
            case ContentMode.Hex:
                _bytes = ParseHex(query.Text);
                break;
            case ContentMode.Regex:
                _regex = new Regex(query.Text, Options(query));
                break;
            case ContentMode.WholeWord:
                _regex = new Regex(@"(?<!\w)" + Regex.Escape(query.Text) + @"(?!\w)", Options(query));
                break;
        }
        if (query.Mode != ContentMode.Hex)
            _encoding = TextEncodings.Get(query.Encoding);
    }

    private static RegexOptions Options(ContentQuery q) =>
        RegexOptions.Multiline | RegexOptions.CultureInvariant | (q.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);

    /// <summary>"4D 5A", "4d5a90", "0x4D 0x5A" → bytes; throws <see cref="ArgumentException"/> when malformed.</summary>
    public static byte[] ParseHex(string text)
    {
        var clean = text.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase);
        clean = new string([.. clean.Where(c => !char.IsWhiteSpace(c) && c != ',' && c != '-')]);
        if (clean.Length == 0 || clean.Length % 2 != 0)
            throw new ArgumentException(Loc.F("Invalid hex pattern: {0}", text));
        var result = new byte[clean.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            if (!byte.TryParse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result[i]))
                throw new ArgumentException(Loc.F("Invalid hex pattern: {0}", text));
        }
        return result;
    }

    /// <summary>Whether the stream matches (taking <see cref="ContentQuery.Invert"/> into account).</summary>
    public async Task<ContentMatch> MatchAsync(Stream stream, CancellationToken cancellationToken)
    {
        var match = _bytes != null
            ? await FindBytesAsync(stream, _bytes, cancellationToken).ConfigureAwait(false)
            : await FindTextAsync(stream, cancellationToken).ConfigureAwait(false);
        return _query.Invert ? new ContentMatch(!match.Found) : match;
    }

    private static async Task<ContentMatch> FindBytesAsync(Stream stream, byte[] needle, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BlockSize + needle.Length);
        try
        {
            var carry = 0;
            long consumed = 0; // bytes before buffer[0]
            int n;
            while ((n = await stream.ReadAsync(buffer.AsMemory(carry, BlockSize), ct).ConfigureAwait(false)) > 0)
            {
                var length = carry + n;
                var at = buffer.AsSpan(0, length).IndexOf(needle);
                if (at >= 0)
                    return new ContentMatch(true, ByteOffset: consumed + at);
                var keep = Math.Min(needle.Length - 1, length);
                buffer.AsSpan(length - keep, keep).CopyTo(buffer);
                consumed += length - keep;
                carry = keep;
            }
            return new ContentMatch(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task<ContentMatch> FindTextAsync(Stream stream, CancellationToken ct)
    {
        var decoder = _encoding!.GetDecoder();
        var bytes = ArrayPool<byte>.Shared.Rent(BlockSize);
        var chars = new char[_encoding.GetMaxCharCount(BlockSize)];
        var overlap = _regex != null ? RegexOverlap : Math.Max(0, _query.Text.Length - 1);
        var window = string.Empty;
        var lineBase = 1; // line number of window[0]
        try
        {
            while (true)
            {
                var n = await stream.ReadAsync(bytes.AsMemory(0, BlockSize), ct).ConfigureAwait(false);
                var count = decoder.GetChars(bytes, 0, n, chars, 0, flush: n == 0);
                if (count == 0 && n == 0)
                    return new ContentMatch(false);
                window = string.Concat(window, chars.AsSpan(0, count));
                var at = Find(window);
                if (at >= 0)
                    return new ContentMatch(true, lineBase + window.AsSpan(0, at).Count('\n'), Excerpt(window, at));
                if (n == 0)
                    return new ContentMatch(false);
                var drop = Math.Max(0, window.Length - overlap);
                lineBase += window.AsSpan(0, drop).Count('\n');
                window = window[drop..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private int Find(string window)
    {
        if (_regex != null)
            return _regex.Match(window) is { Success: true } m ? m.Index : -1;
        return window.IndexOf(_query.Text, _query.CaseSensitive ? StringComparison.Ordinal : StringComparison.CurrentCultureIgnoreCase);
    }

    private static string Excerpt(string text, int at)
    {
        var start = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        if (at == 0)
            start = 0;
        var end = text.IndexOf('\n', at);
        if (end < 0)
            end = text.Length;
        var line = text[start..end].TrimEnd('\r');
        if (line.Length > MaxExcerpt)
        {
            var from = Math.Clamp(at - start - MaxExcerpt / 2, 0, line.Length - MaxExcerpt);
            line = line.Substring(from, MaxExcerpt);
        }
        return line;
    }
}
