using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RavenCommander.Core.Text;

/// <summary>A ctags entry: the file (relative to the tags file) and the line, or the search pattern.</summary>
public sealed record TagLocation(string File, int? Line, string? Pattern);

/// <summary>V03 editing helpers on plain text (no UI), so they can be tested.</summary>
[Requirement("V03")]
public static partial class EditorText
{
    /// <summary>
    /// Re-wraps the paragraphs in [start, end) to <paramref name="width"/> columns, keeping each
    /// paragraph's indentation (and a "// " or "# " style prefix). Returns the new text of the range.
    /// </summary>
    public static string WrapParagraphs(string text, int width)
    {
        var lines = text.Split('\n');
        var output = new List<string>();
        var paragraph = new List<string>();
        var prefix = string.Empty;
        void Flush()
        {
            if (paragraph.Count == 0)
                return;
            var words = string.Join(' ', paragraph).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var line = new StringBuilder(prefix);
            foreach (var word in words)
            {
                if (line.Length > prefix.Length && line.Length + 1 + word.Length > width)
                {
                    output.Add(line.ToString());
                    line.Clear().Append(prefix);
                }
                if (line.Length > prefix.Length)
                    line.Append(' ');
                line.Append(word);
            }
            output.Add(line.ToString());
            paragraph.Clear();
        }
        foreach (var raw in lines)
        {
            var match = PrefixRegex().Match(raw);
            var linePrefix = match.Value;
            var body = raw[linePrefix.Length..].Trim();
            if (body.Length == 0)
            {
                Flush();
                output.Add(raw.TrimEnd());
                continue;
            }
            if (paragraph.Count > 0 && linePrefix != prefix)
                Flush();
            if (paragraph.Count == 0)
                prefix = linePrefix;
            paragraph.Add(body);
        }
        Flush();
        return string.Join('\n', output);
    }

    [GeneratedRegex(@"^\s*(?:(?://|#|--|;|\*|>)\s?)?")]
    private static partial Regex PrefixRegex();

    private const string Open = "([{<";
    private const string Close = ")]}>";

    /// <summary>The position of the bracket matching the one at <paramref name="index"/> (or just before it), or -1.</summary>
    public static int MatchingBracket(string text, int index)
    {
        foreach (var at in new[] { index, index - 1 })
        {
            if (at < 0 || at >= text.Length)
                continue;
            var c = text[at];
            var open = Open.IndexOf(c, StringComparison.Ordinal);
            var close = Close.IndexOf(c, StringComparison.Ordinal);
            if (open < 0 && close < 0)
                continue;
            var forward = open >= 0;
            var me = c;
            var other = forward ? Close[open] : Open[close];
            var depth = 0;
            for (var i = at; i >= 0 && i < text.Length; i += forward ? 1 : -1)
            {
                if (text[i] == me)
                    depth++;
                else if (text[i] == other && --depth == 0)
                    return i;
            }
            return -1;
        }
        return -1;
    }

    /// <summary>The word (letters, digits, '_') ending at <paramref name="caret"/>.</summary>
    public static string WordBefore(string text, int caret)
    {
        var start = caret;
        while (start > 0 && IsWordChar(text[start - 1]))
            start--;
        return text[start..caret];
    }

    public static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Words of the text that start with <paramref name="prefix"/> (more frequent first), for Ctrl+Space.</summary>
    public static IReadOnlyList<string> Completions(string text, string prefix, int max = 20)
    {
        if (prefix.Length == 0)
            return [];
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var i = 0;
        while (i < text.Length)
        {
            if (!IsWordChar(text[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && IsWordChar(text[i]))
                i++;
            var word = text[start..i];
            if (word.Length > prefix.Length && word.StartsWith(prefix, StringComparison.Ordinal))
                counts[word] = counts.GetValueOrDefault(word) + 1;
        }
        return [.. counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(max).Select(kv => kv.Key)];
    }

    /// <summary>Character index of the start of a 1-based line.</summary>
    public static int LineStartIndex(string text, int line)
    {
        var index = 0;
        for (var l = 1; l < line; l++)
        {
            var next = text.IndexOf('\n', index);
            if (next < 0)
                return text.Length;
            index = next + 1;
        }
        return index;
    }

    /// <summary>1-based line and column of a character index.</summary>
    public static (int Line, int Column) Position(string text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        var line = 1 + text.AsSpan(0, index).Count('\n');
        var lineStart = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        if (index == 0)
            lineStart = 0;
        return (line, index - lineStart + 1);
    }

    /// <summary>
    /// Looks <paramref name="symbol"/> up in a ctags file (exuberant/universal format:
    /// "name\tfile\taddress;\"\tfields"); the address is a line number or a /^pattern$/ search.
    /// </summary>
    public static IReadOnlyList<TagLocation> FindTag(IEnumerable<string> tagLines, string symbol)
    {
        var result = new List<TagLocation>();
        foreach (var line in tagLines)
        {
            if (line.StartsWith("!_TAG_", StringComparison.Ordinal))
                continue;
            var parts = line.Split('\t');
            if (parts.Length < 3 || parts[0] != symbol)
                continue;
            var address = parts[2];
            var end = address.IndexOf(";\"", StringComparison.Ordinal);
            if (end >= 0)
                address = address[..end];
            if (int.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                result.Add(new TagLocation(parts[1], number, null));
                continue;
            }
            var pattern = address.Trim('/', '?');
            if (pattern.StartsWith('^'))
                pattern = pattern[1..];
            if (pattern.EndsWith('$'))
                pattern = pattern[..^1];
            result.Add(new TagLocation(parts[1], null, pattern.Replace("\\/", "/", StringComparison.Ordinal)));
        }
        return result;
    }

    /// <summary>The 1-based line of a tag in the file's text (by line number or by its pattern).</summary>
    public static int? ResolveTag(TagLocation tag, string text)
    {
        if (tag.Line is { } l)
            return l;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].TrimEnd('\r') == tag.Pattern || tag.Pattern != null && lines[i].Contains(tag.Pattern, StringComparison.Ordinal))
                return i + 1;
        return null;
    }

    /// <summary>
    /// Search and replace (V03): plain or regex, case, whole word; returns the new text and the count.
    /// In regex mode the replacement may use $1, ${name}.
    /// </summary>
    public static (string Text, int Count) ReplaceAll(string text, string find, string replacement, bool regex, bool caseSensitive, bool wholeWord)
    {
        var pattern = regex ? find : Regex.Escape(find);
        if (wholeWord)
            pattern = @"(?<!\w)(?:" + pattern + @")(?!\w)";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        var r = new Regex(pattern, options);
        var count = 0;
        var result = r.Replace(text, m =>
        {
            count++;
            return regex ? m.Result(replacement) : replacement;
        });
        return (result, count);
    }

    /// <summary>The next match from <paramref name="from"/> (wrapping around), as (index, length), or null.</summary>
    public static (int Index, int Length)? FindNext(string text, string find, int from, bool regex, bool caseSensitive, bool wholeWord, bool backward = false)
    {
        if (find.Length == 0)
            return null;
        var pattern = regex ? find : Regex.Escape(find);
        if (wholeWord)
            pattern = @"(?<!\w)(?:" + pattern + @")(?!\w)";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        var matches = new Regex(pattern, options).Matches(text).Where(m => m.Length > 0).ToList();
        if (matches.Count == 0)
            return null;
        var m = backward
            ? matches.LastOrDefault(x => x.Index < from) ?? matches[^1]
            : matches.FirstOrDefault(x => x.Index >= from) ?? matches[0];
        return (m.Index, m.Length);
    }
}
